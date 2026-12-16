using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Binding;

/// <summary>
/// Resolves names: which rule, parameter or C# symbol every reference means, and
/// which `trivia` each namespace sees.
/// </summary>
/// <remarks>
/// This is where §5 and §4.5 stop being prose. Scoping is lexical throughout: a rule
/// means the same thing wherever it is called, and `trivia` is taken from where a rule
/// is declared rather than from where it is used.
/// </remarks>
sealed partial class GrammarBinder
{
	public const string DuplicateRule                = "GRAM3001";
	public const string UndefinedName                = "GRAM3002";
	public const string UnknownNamespace             = "GRAM3003";
	public const string UnknownHostType              = "GRAM3004";
	public const string DuplicatePublication         = "GRAM3005";
	public const string UnknownRebindingTarget       = "GRAM3006";
	public const string UnknownRebindingReplacement  = "GRAM3007";
	public const string DuplicateRebinding           = "GRAM3008";
	public const string ParameterizedRebinding       = "GRAM3009";
	public const string NamespaceBoundNameRedeclared = "GRAM3010";
	public const string CircularRebinding            = "GRAM3011";
	public const string ConflictingHostAlias         = "GRAM3024";
	public const string HostAliasRefused             = "GRAM3025";
	public const string ShadowsEnclosingRule         = "GRAM3012";
	/// <summary>
	/// Retired. <c>GRAM3013</c> refused a <c>context</c> inside a namespace, on the
	/// reasoning that a context for part of a parse is not a thing.
	/// </summary>
	/// <remarks>
	/// It is a thing, and the reasoning confused two of them: one object is handed to the
	/// whole parse, and the *type it is seen through* belongs to the grammar that wrote the
	/// code — so a grammar included in another declares its own contract and its rules keep
	/// it (docs/internal/next.md, "Decided: `context` is a contract"). The number is left unused
	/// rather than given to something else: an id that changes meaning is worse than a gap,
	/// because a suppression written against the old one would silently apply to the new.
	/// </remarks>
	public const string DuplicateContext          = "GRAM3014";
	/// <summary>
	/// Retired. <c>GRAM3015</c> refused a <c>state</c> inside a namespace, for the reason
	/// <c>GRAM3013</c> refused a <c>context</c> there.
	/// </summary>
	/// <remarks>
	/// The reason was right about <c>state</c> and wrong about where to say so. There is one
	/// mark type for a whole parse, which is exactly what makes a grammar included in another
	/// able to declare it: what it declares is a claim to be the same type, not a second one.
	/// Refusing the place made an inherited grammar that uses <c>with state</c> impossible to
	/// include at all. The claim is checked instead, by <see cref="StateNotInvariant"/>, and
	/// the number is left unused for the reason <c>GRAM3013</c>'s is.
	/// </remarks>
	// GRAM3015

	public const string DuplicateState            = "GRAM3016";

	/// <summary>
	/// Retired. <c>GRAM3017</c> and <c>GRAM3018</c> allowed one <c>context</c> and one
	/// <c>state</c> per assembly, not merely per grammar.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Taken early and deliberately, as the constraint that would keep a grammar includable
	/// in another later. It was being kept compatible with a design that turned out to want
	/// the opposite: not one per assembly and not one per chain, but an effective type that
	/// satisfies every contract inherited along the way. A condition rather than a
	/// prohibition, which is <see cref="ContextNotRefined"/>, and two parsers in one assembly
	/// that never meet are no longer refused for a reason neither of them can see.
	/// </para>
	/// <para>
	/// The numbers are left unused rather than given to the check that replaced them, for the
	/// reason <c>GRAM3013</c> is: a suppression written against the old meaning would silently
	/// apply to the new one, and a gap is the cheaper of the two.
	/// </para>
	/// </remarks>
	// GRAM3017, GRAM3018

	/// <summary>
	/// The type handed to a parse does not satisfy a contract the grammar inherited.
	/// </summary>
	/// <remarks>
	/// The one condition composing contexts puts on a composed grammar. Raised in the model
	/// rather than here: it needs every namespace's declaration and the host's answer about
	/// assignability, and neither is in hand while names are being bound.
	/// </remarks>
	public const string ContextNotRefined         = "GRAM3019";

	/// <summary>
	/// Two grammars in one composition declare a different <c>state</c>.
	/// </summary>
	/// <remarks>
	/// The other half of <see cref="ContextNotRefined"/>, and the asymmetry between them is
	/// the design rather than an oversight: a context is one object seen through as many
	/// contracts as there are grammars, and a mark is one value in a stack read as one span,
	/// which admits exactly one type.
	/// </remarks>
	public const string StateNotInvariant         = "GRAM3020";

	/// <summary>
	/// <c>$q</c> or <c>#q</c> where the rule binds nothing called <c>q</c>.
	/// </summary>
	/// <remarks>
	/// A binding is read in the rule that bound it, so a name the rule does not bind is not
	/// looked for anywhere else — not among its captures, which are a namespace of their own,
	/// and not among the rules, which <c>$</c> never names (docs/syntax.md §3.5.1).
	/// </remarks>
	public const string UnknownBinding            = "GRAM3021";

	/// <summary>
	/// Two imports at one scope each declare a <c>trivia</c>, and nothing nearer declares one.
	/// </summary>
	/// <remarks>
	/// Which one a namespace reads with would be decided by the order of its <c>using</c>s,
	/// which §5 says never decides between two imports of one name. Settled by declaring the
	/// trivia meant in the namespace itself: <c>trivia = Spaces.trivia</c>.
	/// </remarks>
	public const string AmbiguousTrivia           = "GRAM3022";

	/// <summary>
	/// Temporary, while line blocks are being built: a grammar whose graph holds a block binding or a
	/// block line step, read with line blocks on, which the emitter does not compile yet.
	/// </summary>
	/// <remarks>
	/// Never reaches a user: the switch that lets a grammar get here is internal. Said by the compiler
	/// right before the parser would be written (GramCompiler), so that every stage before it reads the
	/// grammar; deleted, with its one call site, once the emitter compiles line blocks.
	/// </remarks>
	public const string LineBlocksNotCompiled     = "GRAM3026";

	/// <summary>
	/// The block width <c>indent</c> where it cannot stand: inside <c>as (P)</c> anywhere but alone or as
	/// the last alternative of P's choice, or where a rule or a parameter named <c>indent</c> is in view and
	/// could be meant as well.
	/// </summary>
	/// <remarks>Said only where line blocks are read; reported by the code until they are published.</remarks>
	public const string BlockWidthMisplaced       = "GRAM3027";

	/// <summary>
	/// A block binding in its short form with nothing after it to govern: last in its sequence, alone
	/// in a group, an alternative, an argument or a rule body.
	/// </summary>
	/// <remarks>Said only where line blocks are read; reported by the code until they are published.</remarks>
	public const string BindingGovernsNothing     = "GRAM3028";

	/// <summary>What <see cref="LineBlocksNotCompiled"/> says.</summary>
	public const string LineBlocksNotCompiledText =
		"Line blocks are not compiled yet: this grammar holds a block binding ('use X as …') or names " +
		"'blockline', which the stages after the parser do not read yet.";

	/// <summary>
	/// A name two imports at one scope both supply, read where neither the scope nor one nearer
	/// declares it: which one it means is not decided by the order of the <c>using</c>s (§5).
	/// Settled by qualification, <c>A.W</c>.
	/// </summary>
	public const string AmbiguousImport           = "GRAM3023";

	/// <summary>
	/// The built-in rules: what every grammar has without declaring it (§3.1.1). They live
	/// in a namespace outside the global one, so a grammar can shadow any of them by
	/// declaring its own — which is exactly how whitespace handling works (§4.5). Not the
	/// standard library, which is a grammar and is asked for by name (§5.2).
	/// </summary>
	public static readonly string[] BuiltIn =

		["any", "none", "eol", "eof", "eos", "trivia", "word", "wordboundary"];

	/// <summary>
	/// The built-in rules line blocks add, there only where they are read (<see cref="GrammarOptions.LineBlocks"/>):
	/// <c>blockline</c>, the block line step. A list of its own rather than a part of <see cref="BuiltIn"/>, which is
	/// what every grammar has and what the editors offer; this one joins it once line blocks are published.
	/// </summary>
	static readonly string[] LineBlockBuiltIn = ["blockline"];

	const string TriviaRule = "trivia";

	readonly ITargetLanguage                                               _language;
	readonly Dictionary<Expr, Symbol>                                      _bindings = new(NodeIdentityComparer.Instance);
	readonly Dictionary<Expr, IReadOnlyDictionary<RuleSymbol, RuleSymbol>> _withBindings = new(NodeIdentityComparer.Instance);
	readonly Dictionary<Expr, IReadOnlyList<ResolvedRebinding>>            _withOwnRebindings = new(NodeIdentityComparer.Instance);
	readonly Dictionary<GrammarNamespace, RuleSymbol>                      _trivia   = [];

	/// <summary>Where each grammar import was written, by the namespace it was written in and the one it names.</summary>
	readonly Dictionary<(GrammarNamespace In, GrammarNamespace Imported), Location> _importedAt = [];

	/// <summary>The scopes already told their imports' trivia is ambiguous, so each is told once.</summary>
	readonly HashSet<GrammarNamespace> _ambiguousTrivia = [];
	readonly List<Publication>         _publications = [];
	readonly List<GramDiagnostic>      _diagnostics  = [];

	static readonly IReadOnlyDictionary<RuleSymbol, RuleSymbol> EmptyBindings = new Dictionary<RuleSymbol, RuleSymbol>();

	/// <summary>
	/// Set once, by <see cref="CreateBuiltIn"/> — the one namespace whose own rules
	/// a declaration may shadow in silence (§4.5). Anything else an enclosing namespace
	/// declares is a grammar rule, and <see cref="Declare"/> warns about shadowing one of
	/// those from inside a nested namespace.
	/// </summary>
	GrammarNamespace? _standard;

	/// <summary>
	/// Where the host's own grammar ends and what was spliced onto it begins, or
	/// <see cref="int.MaxValue"/> where nothing was.
	/// </summary>
	/// <remarks>
	/// Two things read it. A top-level namespace declared past it is a spliced grammar's
	/// wrapper and is declared as a root (<see cref="GrammarNamespace.IsRoot"/>), so that
	/// what it sees outward is its references and not the grammar around it. And a
	/// <c>parse</c> directive past it is an included grammar's own public API, already
	/// generated there, and is left where it was written; the rules are the point of
	/// including it and are declared like any others.
	/// </remarks>
	readonly int _own;

	/// <summary>
	/// Whether line blocks are read (<see cref="GrammarOptions.LineBlocks"/>). Nothing is bound
	/// differently for it yet.
	/// </summary>
	readonly bool _lineBlocks;

	/// <summary>The target language's name, for what is said of a name reached with <c>@</c>.</summary>
	string HostLanguage => _language.Wording.Name;

	GrammarBinder(ITargetLanguage language, int own, bool lineBlocks)
	{
		_language   = language;
		_own        = own;
		_lineBlocks = lineBlocks;
	}

	/// <param name="file">The grammar as it was parsed.</param>
	/// <param name="language">The language the parser is generated in, which also answers for the host.</param>
	/// <param name="own">Where the author's own text ends, where grammars were joined after it.</param>
	/// <param name="lineBlocks">
	/// Whether line blocks are read (<see cref="GrammarOptions.LineBlocks"/>); off for every caller but the
	/// compiler, which passes its option.
	/// </param>
	public static GrammarModel BindIn(GrammarFile file, ITargetLanguage language, int? own = null, bool lineBlocks = false)
	{
		if (file is null)
			throw new ArgumentNullException(nameof(file));

		if (language is null)
			throw new ArgumentNullException(nameof(language));

		// What every stage below asks the host about a type is asked of the type an alias names.
		var binder   = new GrammarBinder(language.WithAliases(HostAliases.Of(file)), own ?? int.MaxValue, lineBlocks);
		var standard = binder.CreateBuiltIn();
		var global   = new GrammarNamespace("", standard);

		standard.Add(global);

		// Declaring before resolving is what makes order irrelevant: a rule may refer to
		// one declared further down, which mutual recursion requires anyway (§4.3).
		binder.Declare(file.Decls, global);
		binder.ResolveImports(file.Usings, global);
		binder.Resolve(file.Decls, global);

		// After Resolve, which is where a namespace block's own `using`s are resolved: the trivia
		// a namespace imports is looked for there too, so all of them have to be in view first.
		binder.ResolveTrivia(global);

		return new GrammarModel(
			global, binder._bindings, binder._withBindings, binder._withOwnRebindings, binder._trivia,
			binder._publications, binder._diagnostics)
			{ Context = binder._context, State = binder._state };
	}

	/// <summary>What a parse works out and hands back, or null where none is (§7.7).</summary>
	TypeRef? _context;

	/// <summary>The type every <c>with state</c> mark is written in, or null (§7.8).</summary>
	TypeRef? _state;

	GrammarNamespace CreateBuiltIn()
	{
		var standard = new GrammarNamespace("<standard>", parent: null);

		foreach (var name in BuiltIn)
			standard.TryDeclare(new RuleSymbol(name, standard, Declaration: null));

		if (_lineBlocks)
			foreach (var name in LineBlockBuiltIn)
				standard.TryDeclare(new RuleSymbol(name, standard, Declaration: null));

		return _standard = standard;
	}

	/// <summary>
	/// <see cref="GrammarNamespace.LookupQualified"/>, where a name two imports supply is said to be
	/// ambiguous where it is read (GRAM3023), and read as the first so that nothing after it is told
	/// twice.
	/// </summary>
	RuleSymbol? Resolve(GrammarNamespace ns, string name, Location at)
	{
		if (name.IndexOf('.') < 0 && ns.Ambiguous(name) is { Count: > 1 } candidates)
			Report(
				AmbiguousImport,
				$"'{name}' is supplied by more than one import: {string.Join(" and ", candidates.Select(static one => "'" + Qualified(one) + "'"))}. " +
				"Which one is meant is not decided by the order of the 'using's; write the one meant in full (docs/syntax.md §5).",
				at);

		return ns.LookupQualified(name);

		static string Qualified(RuleSymbol rule)
		{
			var name = rule.Name;

			for (var ns = rule.Namespace; ns is { Name.Length: > 0, IsRoot: false }; ns = ns.Parent)
				name = ns.Name + "." + name;

			return name;
		}
	}

	void Report(string id, string message, Location at)
	{
		_diagnostics.Add(new GramDiagnostic(id, message, at.Position, at.Length, GramSeverity.Error));
	}

	/// <summary>
	/// One message for <see cref="ShadowsEnclosingRule"/> regardless of which of its two
	/// check sites found the shadow — an enclosing namespace's own rule (<see cref="Declare"/>)
	/// or one of this namespace's own imports (<see cref="Resolve"/>): the fix is the same
	/// either way, and a reader should not have to care which pass caught it.
	/// </summary>
	static string ShadowsMessage(string name)
	{
		return $"'{name}' already resolves to a rule from an enclosing namespace or an import. If " +
			$"this means to replace it rather than declare a new rule under the same name, say " +
			$"so with a rebinding instead: 'namespace Name with ({name} = ...) {{ ... }}' (§5.1).";
	}

	// ── Pass one: declare ────────────────────────────────────────────────────────

	void Declare(IReadOnlyList<Decl> declarations, GrammarNamespace ns)
	{
		foreach (var node in declarations)
		{
			switch (node)
			{
				case Decl.Rule rule:

					if (!ns.TryDeclare(new RuleSymbol(rule.Name, ns, rule)))
					{
						// A rule made for an expression on the right of a rebinding has a name the
						// author never wrote: the message is about the expression, said where it is.
						var made = rule.Replaces is not null
							? rule
							: ns.Rules.TryGetValue(rule.Name, out var first) && first.Declaration?.Replaces is not null
								? first.Declaration
								: null;

						if (made is not null)
							Report(
								DuplicateRule,
								$"The expression that replaces '{made.Replaces}' here is made a rule named " +
								$"'{made.Name}', and a rule of that name is already declared in this namespace. " +
								$"Rename that rule.",
								made.At);
						else
							Report(
								DuplicateRule,
								$"'{rule.Name}' is already defined in this namespace; put one of them in a nested namespace to shadow the other.",
								node.At);
					}

					// A nested namespace is one `with (...)` away from a header that would have
					// meant this as a replacement rather than a new declaration (§5.1) — a
					// declaration always means a new rule, and a rebinding is the only way to
					// replace one, so silently landing on an enclosing namespace's own rule is
					// an error here, not the built-in rules' own always-silent shadowing
					// (§4.5), silent at any depth and any number of times over (an
					// already-shadowed `trivia` re-shadowed again is still `trivia`, by name,
					// whichever rule currently answers to it), and not anything at the top
					// level, where no header syntax sits nearby to have meant instead.
					// Shadowing one of this namespace's own `using` imports the same way is
					// caught separately, in Resolve below — an import is not in view yet
					// during this pass (§9).
					// A built-in that line blocks add is shadowed in silence as the others are: what the
					// lookup finds in the built-in namespace is one of them.
					else if (!BuiltIn.Contains(rule.Name) &&
						ns.Parent != _standard && !ns.IsRoot &&
						ns.Parent?.Lookup(rule.Name) is { } shadowed && shadowed.Namespace != _standard)
					{
						Report(
							ShadowsEnclosingRule,
							ShadowsMessage(rule.Name),
							node.At);
					}

					break;

				case Decl.Namespace nested:

					// A namespace at the top and past the host's own text is a spliced
					// grammar's wrapper: one grammar's whole file, which sees outward what a
					// compilation sees of its references and nothing of the grammar around it.
					var child = new GrammarNamespace(
						nested.Name, ns, isRoot: ns.Parent == _standard && nested.At.Position >= _own);

					ns.Add(child);
					Declare(nested.Decls, child);
					break;
			}
		}
	}

	// ── Pass two: imports, trivia, references ────────────────────────────────────

	void ResolveImports(IReadOnlyList<Using> usings, GrammarNamespace ns)
	{
		foreach (var import in usings)
		{
			if (import is { IsHost: true, Alias: { } alias })
			{
				ImportAlias(alias, import, ns);
				continue;
			}

			if (import.IsHost)
			{
				ns.ImportHost(import.Name);
				continue;
			}

			var target = FindNamespace(ns, import.Name);

			if (target is null)
			{
				Report(UnknownNamespace, $"No namespace named '{import.Name}' is in view here.", import.At);
			}
			else
			{
				ns.Import(target);

				_importedAt[(ns, target)] = import.At;
			}
		}
	}

	/// <summary>
	/// A C# alias is the generated file's, which writes every one of the grammar's at its head, so a name is
	/// one alias wherever it is declared: the same name for the same type again is the same alias, and for
	/// another is two types under one name.
	/// </summary>
	void ImportAlias(string alias, Using import, GrammarNamespace ns)
	{
		if (_aliases.TryGetValue(alias, out var known))
		{
			if (known != import.Name)
				Report(
					ConflictingHostAlias,
					$"'{alias}' is already an alias of '{known}' in this grammar, and is not also '{import.Name}': " +
					"the generated file writes every alias of the grammar at its head, where a name stands for one type.",
					import.At);

			return;
		}

		_aliases.Add(alias, import.Name);

		// What the host has of the name is the host's to say, where the generated file's head is written (the
		// compiler's CS0576 and CS1537 are about a file the author did not write).
		if (_language.HostRefusesAlias(new HostAlias(alias, import.Name).Directive))
			Report(
				HostAliasRefused,
				$"The alias '{alias}' cannot stand: the host already has a type, a namespace or a 'global using' alias of that name, " +
				"which the generated file's head, where every alias of the grammar is written, would clash with. Rename the alias.",
				import.At);

		ns.ImportHostAlias(new HostAlias(alias, import.Name));
	}

	/// <summary>The C# aliases met so far, by name, with the type each stands for.</summary>
	readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);

	static GrammarNamespace? FindNamespace(GrammarNamespace from, string name)
	{
		return from.Find(name);
	}

	/// <summary>
	/// §5's "the first hit wins" cuts the other way here: a rule this namespace declares
	/// itself always beats one of its own same-level imports at that same lookup, so
	/// declaring a name an import already brought in silently shadows the import the same
	/// way an enclosing namespace's own rule can (<see cref="Declare"/>) — checked here,
	/// once <paramref name="ns"/>'s imports are actually in view, rather than there, where
	/// they are not yet (§9). Never called for the global namespace, which has no header
	/// syntax to suggest instead — the same exclusion <see cref="Declare"/> makes.
	/// </summary>
	void CheckImportShadowing(GrammarNamespace ns)
	{
		foreach (var rule in ns.Rules.Values)
			if (!BuiltIn.Contains(rule.Name) &&
				ns.Imports.Any(imported => imported.Rules.ContainsKey(rule.Name)) &&
				!ns.Rebindings.Keys.Any(bound => bound.Name == rule.Name))
				Report(ShadowsEnclosingRule, ShadowsMessage(rule.Name), rule.Declaration!.At);
	}

	/// <summary>
	/// Which `trivia` a namespace sees (§4.5): the one its own chain declares — itself, then
	/// outwards — and only where none of those does, the one its chain imports, the nearest
	/// scope's imports first. The built-in `none` is what is left.
	/// </summary>
	/// <remarks>
	/// Not ordinary lookup, which asks a namespace's imports before the namespace around it.
	/// A syntax namespace imports a lexical one to call its tokens, and the lexical one says
	/// `trivia = none`; asked in that order, the syntax would read no whitespace although the
	/// grammar around it declares some. And the same order wherever the `using` is written:
	/// at the top of the file or at the top of a block, an import brings in `trivia` alike.
	/// </remarks>
	void ResolveTrivia(GrammarNamespace ns)
	{
		if ((DeclaredTrivia(ns) ?? ImportedTrivia(ns) ?? ns.Lookup(TriviaRule)) is { } trivia)
			_trivia[ns] = trivia;

		foreach (var nested in ns.Nested)
			ResolveTrivia(nested);
	}

	/// <summary>A `trivia` the namespace or one around it declares; the built-in rules are not asked.</summary>
	static RuleSymbol? DeclaredTrivia(GrammarNamespace ns)
	{
		for (var scope = ns; scope is { Parent: not null }; scope = scope.Outward)
			if (scope.Rules.TryGetValue(TriviaRule, out var trivia))
				return trivia;

		return null;
	}

	/// <summary>
	/// A `trivia` declared by a namespace the chain imports, the nearest scope's imports first.
	/// Two at one scope are ambiguous, and told so once, at the second `using`.
	/// </summary>
	RuleSymbol? ImportedTrivia(GrammarNamespace ns)
	{
		for (var scope = ns; scope is not null; scope = scope.Outward)
		{
			RuleSymbol? found = null;

			foreach (var imported in scope.Imports)
			{
				if (!imported.Rules.TryGetValue(TriviaRule, out var trivia) || ReferenceEquals(trivia, found))
					continue;

				if (found is null)
					found = trivia;

				else if (_ambiguousTrivia.Add(scope))
					Report(
						AmbiguousTrivia,
						$"Both '{found.Namespace.Name}' and '{imported.Name}' declare 'trivia', and this scope " +
						"declares none: which one it reads with would depend on the order of the imports. " +
						$"Declare the one meant here, 'trivia = {imported.Name}.trivia' (docs/syntax.md §4.5).",
						_importedAt.TryGetValue((scope, imported), out var at) ? at : default);
			}

			if (found is not null)
				return found;
		}

		return null;
	}

	void Resolve(IReadOnlyList<Decl> declarations, GrammarNamespace ns)
	{
		var nestedIndex = 0;

		foreach (var node in declarations)
		{
			switch (node)
			{
				// The contract the rules around it were written against. One object is handed
				// to the whole parse — that has not changed — but *which type that object is
				// seen through* belongs to the grammar that wrote the code, so a grammar
				// included in another declares its own and its rules keep it (docs/internal/next.md,
				// "Decided: `context` is a contract"). At the root it is also the effective
				// type, which is what a publication takes and what a caller supplies.
				case Decl.Context context:

					// The type goes into the generated file as it is written, beside the grammar's
					// imports, so it is looked up there as a rule's result type is: a name only the
					// host's file imports was a C# error inside generated code.
					ResolveType(context.Type, ns, []);

					if (ns.Context is not null)
						Report(
							DuplicateContext,
							"This grammar already declares a 'context'. One contract for the rules " +
							"written here; a grammar including this one may strengthen it for its own.",
							context.At);

					else
					{
						ns.Context = context.Type;

						// The root's is the effective one. An inner namespace's is a contract
						// its own rules are bound to and says nothing about what the caller
						// hands over.
						if (ns.Parent?.Parent is null)
							_context = context.Type;
					}

					break;

				// The same three rules, for the same reason: the marks a parse places are
				// read by one walk over one arena, and a type for part of that would be a
				// type for part of an answer.
				case Decl.State state:

					// Looked up as a context's is, for the same reason.
					ResolveType(state.Type, ns, []);

					if (ns.State is not null)
						Report(
							DuplicateState,
							"This grammar already declares a 'state'. Two concerns are told apart by " +
							"their values, read by the hook that cares — not by declaring a second type.",
							state.At);

					else
					{
						ns.State = state.Type;

						// The root's is the one a parse writes its marks in. An included
						// grammar's is a claim that it is the same type, checked once every
						// grammar in the composition has been read.
						if (ns.Parent?.Parent is null)
							_state = state.Type;
					}

					break;

				case Decl.Rule rule:
					ResolveRule(rule, ns);
					break;

				case Decl.Namespace nested:

					var child = ns.Nested[nestedIndex++];

					ResolveNamespaceRebindings(nested, child, ns);
					ResolveImports(nested.Usings, child);
					CheckImportShadowing(child);
					Resolve(nested.Decls, child);
					break;

				case Decl.Publish publish:

					// A directive in a grammar this one inherited (§5.1): the class that
					// wrote it published it already, and publishing it again here would name
					// a method on a derived class after a rule the dialect did not rebind.
					if (publish.At.Position >= _own)
						break;

					if (Resolve(ns, publish.RuleName, publish.At) is not { } published)
					{
						Report(UndefinedName, $"No rule named '{publish.RuleName}'.", publish.At);
						break;
					}

					// §4.2: a parameterized rule is a rule only once a call gives it its arguments, and a
					// directive names a rule without any. Left alone it was published as the template,
					// which has no body, and the generator failed with an exception.
					if (published.Declaration is { Params.Count: > 0 and var count })
					{
						Report(
							Model.GrammarNormalizer.UnbuiltCall,
							$"'{published.Name}' takes {count} {(count == 1 ? "parameter" : "parameters")} and a " +
							$"publication passes none. Publish a rule that calls it with them, " +
							$"'R = {published.Name}(...)' and 'parse R' (docs/syntax.md §4.2).",
							publish.At);

						break;
					}

					if (publish.ResultType is { } resultType)
						ResolveType(resultType, ns, []);

					var method = publish.Alias ?? Publication.DefaultMethodName(publish.Kind, published.Name);

					// Two directives producing one name would generate two methods with the
					// same signature — a C# error in the consumer's build, pointing at code
					// they never wrote. Better to say it here.
					if (_publications.Find(other => other.MethodName == method) is { } clash)
					{
						Report(
							DuplicatePublication,
							$"'{method}' is already published by '{clash.Kind} {clash.Rule.Name}'; use 'as' to give one of them another name.",
							publish.At);

						break;
					}

					// §5.1's substitution, written directly on the directive rather than on a
					// `namespace (...)` block around it — the same per-entry validation, sharing
					// the same diagnostics.
					var ownPublicationBindings = new List<ResolvedRebinding>();

					foreach (var rebinding in publish.Rebindings)
						if (ValidateRebinding(rebinding, ns) is { } resolved)
						{
							if (ownPublicationBindings.Exists(existing => existing.Left == resolved.Left))
								Report(
									DuplicateRebinding,
									$"'{rebinding.Left}' is bound more than once in this 'with'.",
									rebinding.At);
							else
								ownPublicationBindings.Add(resolved);
						}

					_publications.Add(new Publication(
						publish.Kind, published, method, publish.At, ns,
						ChainResolve(EmptyBindings, ownPublicationBindings), ownPublicationBindings)
					{
						Access = publish.Access,
						Positional = publish.Positional,
						PositionalAt = publish.PositionalAt,
						BufferedInput = publish.BufferedInput,
						BufferedBytes = publish.BufferedBytes,
						Yield = publish.Yield,
						ResultType = publish.ResultType,
					});

					break;
			}
		}
	}

	// ── Rebindings — §5, §7, §12 ─────────────────────────────────────────────────

	/// <summary>
	/// Resolves a `namespace (...)` header's rebindings against <paramref name="ns"/>,
	/// the enclosing lexical environment — never against <paramref name="child"/> itself,
	/// which is what keeps a header from naming something declared in the very body it
	/// introduces. Runs for every nested namespace, header or not, since the §12
	/// redeclaration check has to see every level's layered environment regardless of
	/// whether this level added a binding of its own.
	/// </summary>
	void ResolveNamespaceRebindings(Decl.Namespace nested, GrammarNamespace child, GrammarNamespace ns)
	{
		foreach (var rebinding in nested.Rebindings)
			if (ValidateRebinding(rebinding, ns) is { } resolved && !child.TryBind(resolved))
				Report(
					DuplicateRebinding,
					$"'{rebinding.Left}' is bound more than once in this namespace.",
					rebinding.At);

		child.Rebindings = ChainResolve(ns.Rebindings, child.OwnRebindings);

		// One number for a name the header binds and the block declares again, wherever the name came from:
		// an enclosing namespace's rule was told as shadowing it (GRAM3012) by the declaring pass, which
		// said to write the rebinding that is already written. That word is taken back here.
		foreach (var rule in child.Rules.Values)
			if (child.Rebindings.Keys.Any(bound => bound.Name == rule.Name))
			{
				var at = rule.Declaration!.At;

				_diagnostics.RemoveAll(one => one.Id == ShadowsEnclosingRule && one.Position == at.Position);

				Report(
					NamespaceBoundNameRedeclared,
					$"Rule '{rule.Name}' is bound by the active namespace's own header and cannot be redeclared. Use a nested namespace header to replace it.",
					at);
			}
	}

	/// <summary>
	/// One `A = B` entry, checked against <paramref name="ns"/> — the enclosing
	/// lexical environment, same as a `namespace (...)` header's own bindings — and shared
	/// by both extents §5.1 now has: a whole block, or one expression's `with (...)`.
	/// </summary>
	ResolvedRebinding? ValidateRebinding(Rebinding rebinding, GrammarNamespace ns)
	{
		var left = Resolve(ns, rebinding.Left, rebinding.At);

		if (left is null)
		{
			Report(
				UnknownRebindingTarget,
				$"'{rebinding.Left}' cannot be bound because no visible rule with that name exists.",
				rebinding.At);

			return null;
		}

		var right = Resolve(ns, rebinding.Right, rebinding.At);

		if (right is null)
		{
			Report(
				UnknownRebindingReplacement,
				$"'{rebinding.Right}' cannot replace '{rebinding.Left}' because no visible rule with that name exists.",
				rebinding.At);

			return null;
		}

		// A rebinding substitutes the rule and keeps every call's arguments, so the two
		// sides must take the same arguments: the same count, each parameter the same
		// kind — a value where a value was, a recognizer where a recognizer was. Names
		// need not match; a call passes positionally (§4.2).
		var leftParams  = left.Declaration?.Params ?? [];
		var rightParams = right.Declaration?.Params ?? [];

		if (leftParams.Count != rightParams.Count)
		{
			Report(
				ParameterizedRebinding,
				$"'{rebinding.Right}' cannot replace '{rebinding.Left}': it takes " +
				$"{rightParams.Count} {(rightParams.Count == 1 ? "parameter" : "parameters")} " +
				$"where '{rebinding.Left}' takes {leftParams.Count} — a rebinding substitutes " +
				"the rule and keeps every call's arguments.",
				rebinding.At);

			return null;
		}

		for (var i = 0; i < leftParams.Count; i++)
			if (IsValueParam(leftParams[i]) != IsValueParam(rightParams[i]))
			{
				Report(
					ParameterizedRebinding,
					$"'{rebinding.Right}' cannot replace '{rebinding.Left}': parameter " +
					$"'{rightParams[i].Name}' is a " +
					$"{(IsValueParam(rightParams[i]) ? "value" : "recognizer")} where " +
					$"'{leftParams[i].Name}' is a " +
					$"{(IsValueParam(leftParams[i]) ? "value" : "recognizer")} (§4.2).",
					rebinding.At);

				return null;
			}

		return new ResolvedRebinding(left, right, rebinding.At);
	}

	/// <summary>
	/// §4.2's kind line: a parameter declared with a C# type is a value, anything else a
	/// recognizer. The same reading <c>GrammarNormalizer</c> makes when a call passes one.
	/// </summary>
	bool IsValueParam(Param parameter)
	{
		return parameter.Type is { } kind && (kind.IsHost || _language.IsGrammarKeyword(kind.Name));
	}

	/// <summary>
	/// Layers <paramref name="ownRebindings"/> over <paramref name="inherited"/>, chain-
	/// following each of this level's own bindings so that a header like
	/// <c>namespace (A = B, B = D)</c> resolves <c>A</c> straight to <c>D</c> — §8's "a
	/// chain of rebindings composes" done once here, rather than by repeated lookup
	/// wherever a binding is used. An inherited entry is already fully resolved by the
	/// level that produced it, so it needs no re-following of its own.
	/// </summary>
	IReadOnlyDictionary<RuleSymbol, RuleSymbol> ChainResolve(
		IReadOnlyDictionary<RuleSymbol, RuleSymbol> inherited, IReadOnlyList<ResolvedRebinding> ownRebindings)
	{
		if (ownRebindings.Count == 0)
			return inherited;

		var raw      = new Dictionary<RuleSymbol, RuleSymbol>();
		var resolved = new Dictionary<RuleSymbol, RuleSymbol>();

		foreach (var pair in inherited)
		{
			raw[pair.Key]      = pair.Value;
			resolved[pair.Key] = pair.Value;
		}

		foreach (var binding in ownRebindings)
			raw[binding.Left] = binding.Right;

		foreach (var binding in ownRebindings)
			resolved[binding.Left] = Follow(binding, raw);

		// An inherited binding resolves through this level's too: `B = D` above `D = C` sends a
		// call to `B` on to `C`, as one header `with (B = D, D = C)` would. One of the same name
		// was replaced above (§5.1: a nested header may replace any of them).
		foreach (var pair in inherited)
			if (!ownRebindings.Any(binding => ReferenceEquals(binding.Left, pair.Key)) && raw.ContainsKey(pair.Value))
				resolved[pair.Key] = Follow(new ResolvedRebinding(pair.Key, pair.Value, ownRebindings[0].At), raw);

		return resolved;
	}

	RuleSymbol Follow(ResolvedRebinding binding, Dictionary<RuleSymbol, RuleSymbol> raw)
	{
		var visited = new HashSet<RuleSymbol> { binding.Left };
		var current = binding.Right;

		while (raw.TryGetValue(current, out var next))
		{
			if (!visited.Add(current))
			{
				Report(
					CircularRebinding,
					$"'{binding.Left}' is bound in a cycle through '{current}'.",
					binding.At);

				return current;
			}

			current = next;
		}

		return current;
	}

	void ResolveRule(Decl.Rule rule, GrammarNamespace ns)
	{
		var owner      = ns.Rules[rule.Name];
		var parameters = new Dictionary<string, ParameterSymbol>();

		foreach (var parameter in rule.Params)
		{
			parameters[parameter.Name] = new ParameterSymbol(parameter.Name, owner);

			if (parameter.Type is not null)
				ResolveType(parameter.Type, ns, parameters);
		}

		if (rule.Type is not null)
			ResolveType(rule.Type, ns, parameters);

		// `when` and `=>` see the rule's captures as values, so they have to be in view
		// before its body is resolved — and the whole body's, since a `=>` at the end
		// names what the front of it captured.
		_captures.Clear();

		// Every one of them, not just `parserText`. §2 makes a bare name in an argument
		// list a grammar name looked up among rules and captures, and these are among the
		// names a rule has — so `=> @Hold(parserSpan, parserInput)` has to resolve exactly
		// as `=> @int.Parse(parserText)` always did. Only the first was registered, which
		// made one supplied name work in that form and the other seven undefined.
		foreach (var supplied in SuppliedNames.All)
			_captures.Add(supplied);

		Captures(rule.Body);

		_bound.Clear();
		Bound(rule.Body);

		ResolveExpression(rule.Body, ns, parameters);
	}

	readonly HashSet<string> _captures = new(StringComparer.Ordinal);

	/// <summary>The names the rule being resolved binds with <c>$q:</c>: apart from its captures.</summary>
	readonly HashSet<string> _bound = new(StringComparer.Ordinal);

	void Bound(Expr expression)
	{
		if (expression is Expr.Bind(var name, _))
			_bound.Add(name);

		foreach (var child in Dump.Children(expression))
			Bound(child);
	}

	/// <summary>A <c>$q</c> or a <c>#q</c>, held to the bindings of its rule.</summary>
	void ResolveBound(string name, char sigil, Location at, GrammarNamespace ns)
	{
		if (_bound.Contains(name))
			return;

		// The two things the name could have been meant as, each with the way to say it.
		var hint = _captures.Contains(name) && !SuppliedNames.All.Contains(name)
			? $" '{name}' is a capture here, and a capture is not a binding: bind its text as well with '{name}: (${name}: …)'."
			: ns.LookupQualified(name) is not null
				? $" '{name}' is a rule, and '$' names only a binding: to match the rule, write '{name}'."
				: "";

		Report(
			UnknownBinding,
			$"No binding '${name}' in this rule: '{sigil}{name}' reads text bound with '${name}: …' earlier in " +
			$"the same rule (docs/syntax.md §3.5.1).{hint}",
			at);
	}

	void Captures(Expr expression)
	{
		if (expression is Expr.Capture(var name, _))
			_captures.Add(name);

		foreach (var child in Dump.Children(expression))
			Captures(child);
	}

	/// <summary>
	/// A type names a C# type, a rule, or a parameter — the last being how `: item[]`
	/// works in place of type parameters (§4.2).
	/// </summary>
	void ResolveType(TypeRef type, GrammarNamespace ns, Dictionary<string, ParameterSymbol> parameters)
	{
		if (type.IsHost || IsBuiltInType(type.Name))
		{
			// The one type the notation names itself (§4.1 case 4). It is not in the
			// consumer's compilation to be found, because it is emitted into the host class
			// this grammar is about to become — looking for it would be looking for the
			// answer inside the question.
			if (_language.Classify(type.Name, out _) == KnownType.SourceSpan)
				return;

			// A generic type is its definition and its arguments, each of which has to exist:
			// `List<Row>` is asked as `List`1` and as `Row`, never as the spelling.
			if (!TypeInView(type.Definition, ns))
				Report(UnknownHostType, $"No {HostLanguage} type named '{type.Name}' is in view here.", type.At);

			foreach (var argument in type.TypeArguments)
				ResolveType(argument, ns, parameters);

			return;
		}

		if (parameters.ContainsKey(type.Name) || Resolve(ns, type.Name, type.At) is not null)
			return;

		Report(UndefinedName, $"No rule, parameter or {HostLanguage} type named '{type.Name}'.", type.At);
	}

	/// <summary>
	/// A C# type as C# itself would find it: by the name written, then under each
	/// <c>@using</c> in view, outwards.
	/// </summary>
	/// <remarks>
	/// The search is here rather than in the resolver because what is imported is the
	/// grammar's business — the host is asked only whether one whole name exists, which
	/// is all <see cref="ITargetLanguage.TypeExists"/> knows how to answer. A name that resolves
	/// through an import is emitted as it was written, and the generated file carries the
	/// same <c>using</c> directives, so it stands there too.
	/// </remarks>
	bool TypeInView(string name, GrammarNamespace ns)
	{
		if (_language.TypeExists(name))
			return true;

		for (var at = ns; at is not null; at = at.Parent)
			foreach (var import in at.HostImports)
				if (_language.TypeExists(import + "." + name))
					return true;

		return false;
	}

	/// <summary>A keyword of the language's that names a type, <c>void</c> among them.</summary>
	bool IsBuiltInType(string name)
	{
		return _language.IsGrammarKeyword(name) ||
			_language.Classify(name, out var form) == KnownType.Void && form == TypeSpellingForm.Syntax;
	}

	/// <param name="csharpValue">
	/// Whether the expression is C# the consumer owns: a <c>=&gt;</c>'s, a <c>when</c>'s or a
	/// <c>switch</c>'s value, where a <c>@</c> name is not looked at.
	/// </param>
	/// <param name="inValue">
	/// Whether the expression is a value at all: those, where a capture is read, and a <c>with state</c>'s
	/// mark and a recovery's factory, where a name is still looked for among the captures and the supplied
	/// names so that what they may name is told later in their own terms (a mark names no capture,
	/// GRAM4030; a factory is handed the supplied names). Anywhere else a name stands for a recognizer,
	/// and a capture spelled like a rule is no shadow over it: <c>hour: hour</c> reads the rule
	/// <c>hour</c> (docs/syntax.md §3.5).
	/// </param>
	void ResolveExpression(
		Expr expression,
		GrammarNamespace ns,
		Dictionary<string, ParameterSymbol> parameters,
		bool csharpValue = false,
		bool inValue     = false)
	{
		switch (expression)
		{
			case Expr.Reference reference:
				ResolveReference(reference, reference, ns, parameters, csharpValue, inValue);
				return;

			// A block binding: its opener and its body are resolved as anything else is; its role pattern
			// too, but there the bare word `indent` is the block's width and names no rule.
			case Expr.Use(var opener, _, var pattern, var body) use:
				if (body is null && !_governing.Contains(use))
					Report(
						BindingGovernsNothing,
						"This block binding governs nothing: in its short form it reaches the rest of its " +
							"sequence, and nothing follows it here. Write 'use … in Body' to bind exactly Body, put " +
							"the binding in the sequence it governs ('use QuoteMark as prefix & Blocks'), or name " +
							"the construct with a rule that takes the body as a grammar parameter: " +
							"'Quoted(body) = use QuoteMark as prefix in body'.",
						use.At);

				ResolveExpression(opener, ns, parameters);

				if (pattern is not null)
					ResolveRolePattern(pattern, ns, parameters);

				if (body is not null)
					ResolveExpression(body, ns, parameters);

				return;

			// A short binding governs the elements after it, so it is told it governs nothing only where
			// none follows.
			case Expr.Sequence(var operands):
				for (var i = 0; i < operands.Count - 1; i++)
					if (operands[i] is Expr.Use { Body: null } governing)
						_governing.Add(governing);

				break;

			case Expr.Construct(var pattern, var value):
				ResolveExpression(pattern, ns, parameters);
				ResolveExpression(value, ns, parameters, csharpValue: true, inValue: true);
				return;

			case Expr.Switch(var selected, var cases):
				ResolveExpression(selected, ns, parameters, csharpValue: true, inValue: true);
				foreach (var branch in cases) ResolveExpression(branch.Body, ns, parameters);
				return;

			case Expr.Guard(var guarded):
				ResolveExpression(guarded, ns, parameters, csharpValue: true, inValue: true);
				return;

			// Values the grammar still reads as its own, as it always did: a name in them is looked
			// for among the captures and the supplied names, and a `@` call's arguments are looked at.
			case Expr.Marked(var operand, var mark):
				ResolveExpression(operand, ns, parameters);
				ResolveExpression(mark, ns, parameters, inValue: true);
				return;

			case Expr.Recovering(var body, var sync, var factory):
				ResolveExpression(body, ns, parameters);
				ResolveExpression(sync, ns, parameters);

				if (factory is not null)
					ResolveExpression(factory, ns, parameters, inValue: true);

				return;

			// Every operand of a condition is a recognizer and none is C#: the question is
			// which strings they have in common, so a name here is a rule and not a symbol.
			case Expr.Condition(var test):
				foreach (var operand in Parsing.Test.Operands(test))
					ResolveExpression(operand, ns, parameters, csharpValue: false);

				// And the C# among them, which resolves the way a `when @(…)` on its own does.
				foreach (var guard in Parsing.Test.Guards(test))
					ResolveExpression(guard, ns, parameters, csharpValue: true, inValue: true);

				return;

			case Expr.Call(var target, var arguments):
				ResolveReference(target, expression, ns, parameters, csharpValue, inValue);

				// Under an `@` in a `=>` or a `when`, nothing is looked at again. The two
				// ways of writing the same construction — `=> @Hold(x)` and
				// `=> @(Hold(x))` — are one thing said twice, and they were not: the
				// parenthesized form went across as text while the call form had its
				// arguments resolved as grammar names. So a C# name needed its own `@`
				// inside one and not the other, and seven of the eight names the parser
				// supplies were undefined in the first.
				//
				// What is given up with it is the grammar compiler catching a mistyped
				// capture in that position; the consumer's C# compiler catches it instead,
				// which is the same bargain every other `@` in the language already makes.
				if (csharpValue && target.IsHost)
					return;

				var declared = inValue || !_bindings.TryGetValue(expression, out var called)
					? null
					: (called as RuleSymbol)?.Declaration?.Params;

				for (var i = 0; i < arguments.Count; i++)
				{
					// A parameter typed with a C# type takes a value, and a capture handed to one is told
					// where the call is specialized, in the words of §4.2 (GRAM4013): the argument is no
					// recognizer, and saying so here as well would be a second message about one mistake.
					if (declared is not null && i < declared.Count && declared[i].Type is { } kind &&
						(kind.IsHost || IsBuiltInType(kind.Name)) && arguments[i] is Expr.Reference reference)
					{
						ResolveReference(reference, reference, ns, parameters, reportCapture: false);
						continue;
					}

					ResolveExpression(arguments[i], ns, parameters, csharpValue, inValue);
				}

				return;

			case Expr.ElementSet(_, var items):

				// Bound to the reference itself, not dropped: normalization has to merge
				// what it names into the set, and for that it needs to know what it is. A
				// capture named there is told by it (GRAM4005), once.
				foreach (var item in items)
					if (item is Elem.Ref(var reference))
						ResolveReference(reference, bind: reference, ns, parameters, reportCapture: false);

				return;

			// The text inside @(...) is C#, checked by the C# compiler where the
			// generator puts it. Nothing here can say anything useful about it.
			case Expr.HostFragment:
				return;

			case Expr.Same(var name):
				ResolveBound(name, '$', expression.At, ns);
				return;

			case Expr.Quantified quantified when quantified.MinLength is not null || quantified.MaxLength is not null:
				if (quantified.MinLength is { } low)
					ResolveBound(low.Name, '#', low.At, ns);

				if (quantified.MaxLength is { } high && high != quantified.MinLength)
					ResolveBound(high.Name, '#', high.At, ns);

				ResolveExpression(quantified.Operand, ns, parameters, csharpValue, inValue);
				return;

			case Expr.With(var operand, var rebindings):

				var own = new List<ResolvedRebinding>();

				foreach (var rebinding in rebindings)
					if (ValidateRebinding(rebinding, ns) is { } resolved)
					{
						if (own.Exists(existing => existing.Left == resolved.Left))
							Report(
								DuplicateRebinding,
								$"'{rebinding.Left}' is bound more than once in this 'with'.",
								rebinding.At);
						else
							own.Add(resolved);
					}

				_withBindings[expression]     = ChainResolve(EmptyBindings, own);
				_withOwnRebindings[expression] = own;

				ResolveExpression(operand, ns, parameters, csharpValue, inValue);
				return;
		}

		foreach (var child in Dump.Children(expression))
			ResolveExpression(child, ns, parameters, csharpValue, inValue);
	}

	/// <summary>The short block bindings that have elements after them in their sequence to govern.</summary>
	readonly HashSet<Expr> _governing = new(NodeIdentityComparer.Instance);

	/// <summary>The references inside role patterns that are the block width, not a rule.</summary>
	readonly HashSet<Expr> _widths = new(NodeIdentityComparer.Instance);

	/// <summary>
	/// <c>P</c> of <c>as (P)</c>: resolved as any operand is, but for the block width, which is told where it
	/// cannot stand.
	/// </summary>
	void ResolveRolePattern(Expr pattern, GrammarNamespace ns, Dictionary<string, ParameterSymbol> parameters)
	{
		// A binding nests in a role pattern as deep as the grammar writes it (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				ResolveRolePattern(pattern, ns, parameters);

				return true;
			});

			return;
		}

		// A rule or a parameter of the name in view here could be meant as well as the width: never read as either.
		var place  = WidthPlace(pattern);
		var hidden = parameters.ContainsKey(BlockWidthWord) || ns.Lookup(BlockWidthWord) is { IsBuiltIn: false };

		foreach (var width in Widths(pattern))
		{
			_widths.Add(width);

			if (hidden)
				Report(
					BlockWidthMisplaced,
					$"A rule or a parameter named '{BlockWidthWord}' is in view here, and inside 'as (…)' the bare word " +
						$"'{BlockWidthWord}' is the block width: the two cannot be told apart. Rename the rule or the " +
						"parameter.",
					width.At);
			else if (!ReferenceEquals(width, place))
				Report(
					BlockWidthMisplaced,
					$"The block width '{BlockWidthWord}' is misplaced: inside 'as (…)' it stands alone or as the " +
						"last alternative of the pattern's choice, as in 'as (BlankRest | indent)'.",
					width.At);
		}

		ResolveExpression(pattern, ns, parameters);
	}

	/// <summary>The word that is the block width inside <c>as (P)</c>.</summary>
	internal const string BlockWidthWord = "indent";

	/// <summary>
	/// Whether a reference in a role pattern is the block width: the bare word <c>indent</c>, unqualified,
	/// with no type arguments. Called, <c>indent(…)</c>, it is a rule's name.
	/// </summary>
	internal static bool IsBlockWidth(Expr.Reference reference)
	{
		return !reference.IsHost && reference.TypeArguments.Count == 0 &&
			string.Equals(reference.Name, BlockWidthWord, StringComparison.Ordinal);
	}

	/// <summary>Every block width in a role pattern, in the order written; a call's target is a name, not one.</summary>
	internal static IEnumerable<Expr.Reference> Widths(Expr pattern)
	{
		var pending = new Stack<Expr>();

		pending.Push(pattern);

		while (pending.Count > 0)
		{
			var expression = pending.Pop();

			if (expression is Expr.Reference reference && IsBlockWidth(reference))
				yield return reference;

			// A binding written inside the pattern has its own role pattern, whose widths are its own.
			IReadOnlyList<Expr> children = expression switch
			{
				Expr.Call(_, var arguments)                => arguments,
				Expr.Use(var opener, _, _, var body)       => body is null ? [opener] : [opener, body],
				_                                          => Dump.Children(expression),
			};

			for (var i = children.Count - 1; i >= 0; i--)
				pending.Push(children[i]);
		}
	}

	/// <summary>
	/// The one place in a role pattern where the block width may stand: the whole pattern, or the last
	/// alternative of its choice, groups seen through; null where neither is a width.
	/// </summary>
	static Expr.Reference? WidthPlace(Expr pattern)
	{
		var whole = Ungrouped(pattern);

		if (whole is Expr.Choice(var alternatives) && alternatives.Count > 0)
			whole = Ungrouped(alternatives[alternatives.Count - 1]);

		return whole is Expr.Reference reference && IsBlockWidth(reference) ? reference : null;

		static Expr Ungrouped(Expr expression)
		{
			while (expression is Expr.Group(var inner))
				expression = inner;

			return expression;
		}
	}

	void ResolveReference(
		Expr.Reference                      reference,
		Expr?                               bind,
		GrammarNamespace                    ns,
		Dictionary<string, ParameterSymbol> parameters,
		bool                                csharpValue   = false,
		bool                                inValue       = false,
		bool                                reportCapture = true)
	{
		var at = reference.At;

		if (!csharpValue || !reference.IsHost)
			foreach (var typeArgument in reference.TypeArguments)
				ResolveType(typeArgument, ns, parameters);

		void Bind(Symbol symbol)
		{
			if (bind is not null)
				_bindings[bind] = symbol;
		}

		if (reference.IsHost)
		{
			// A `when` or `=>` value is C# owned by the consumer. Preserve it and let
			// their compiler resolve names, overloads, generic arguments and types.
			if (csharpValue)
				return;

			Bind(new HostSymbol(reference.Name));

			return;
		}

		if (parameters.TryGetValue(reference.Name, out var parameter))
		{
			Bind(parameter);
			return;
		}

		// A capture of the rule being resolved, or one of the names §7.3 supplies. What
		// they are is settled at emission, where they become the parameters of the method
		// a `=>` becomes; here it is enough that they are not undefined. Only in a value:
		// where a recognizer goes a capture means nothing, and a rule of its name is the
		// rule. It used to shadow the rule there too, so `hour: hour` called nothing.
		if (inValue && _captures.Contains(reference.Name))
			return;

		// A capture where a recognizer goes names nothing. Where what it stands in tells that in a
		// message of its own — a value parameter's argument (GRAM4013), an element set (GRAM4005) —
		// it is left to that message.
		var captured = _captures.Contains(reference.Name) && !SuppliedNames.All.Contains(reference.Name);

		// The block width inside a role pattern names no rule (ResolveRolePattern).
		if (_widths.Contains(reference))
			return;

		if (Resolve(ns, reference.Name, at) is { } rule)
		{
			Bind(rule);
		}
		else if (reportCapture || !captured)
		{
			// A dotted name is a C# one nine times in ten — `CultureInfo.InvariantCulture`
			// written where the grammar expects one of its own. The fix is the one character
			// that switches vocabulary, and saying which character is the difference between
			// a message and a message worth reading. Inside an `@` call this no longer
			// arises: everything under the `@` is the consumer's C# and is not looked up.
			// A grammar a referenced assembly's grammar includes is reached inside that grammar:
			// `Pairs.L.Number`, not `L.Number`. Where the name stands at the end of exactly one
			// longer path, that path is what was meant.
			var through = reference.Name.Contains(".") ? Through(ns, reference.Name) : null;

			Report(
				UndefinedName,
				$"No rule, parameter or capture named '{reference.Name}'." +
				(through is not null
					? $" '{through}' is one: a grammar included by an included grammar is reached through it (docs/syntax.md §6.7)."
					: reference.Name.Contains(".")
					? $" A {HostLanguage} name is reached with '@' — '@{reference.Name}' (docs/syntax.md §2)."
					: captured
						? $" '{reference.Name}' is a capture here, and a capture is a value: an operand, a side of " +
							"'is' and a call's argument outside a value take a recognizer, where a name is a rule's " +
							"(docs/syntax.md §3.5). To match the text it captured again, bind it as well with " +
							$"'{reference.Name}: (${reference.Name}: …)' and write '${reference.Name}' (§3.5.1)."
						: ""),
				at);
		}
	}

	/// <summary>
	/// The one rule whose qualified name ends in <paramref name="name"/> on a namespace boundary, by its
	/// whole path; null where none or several do.
	/// </summary>
	string? Through(GrammarNamespace ns, string name)
	{
		var global = ns;

		while (global.Parent is { } parent && parent != _standard)
			global = parent;

		var dot    = name.LastIndexOf('.');
		var suffix = "." + name.Substring(0, dot);
		var rule   = name.Substring(dot + 1);
		var found  = new List<string>();
		var stack  = new Stack<(GrammarNamespace Namespace, string Path)>();

		foreach (var nested in global.Nested)
			stack.Push((nested, nested.Name));

		while (stack.Count > 0)
		{
			var (current, path) = stack.Pop();

			if (path.EndsWith(suffix, StringComparison.Ordinal) && current.Rules.ContainsKey(rule))
				found.Add(path + "." + rule);

			foreach (var nested in current.Nested)
				stack.Push((nested, path + "." + nested.Name));
		}

		return found.Count == 1 ? found[0] : null;
	}
}
