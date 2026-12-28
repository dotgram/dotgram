using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotGram.Language;

/// <summary>Editor-neutral syntax categories produced for a <c>.gram</c> document.</summary>
enum GramSyntaxKind
{
	Invalid,
	Comment,
	Keyword,
	Identifier,
	Number,
	Character,
	String,
	CaseInsensitiveCharacter,
	CaseInsensitiveString,
	CharacterClass,
	EmbeddedCode,
	Transition,
	SpecialSymbol,
	Operator,
	Punctuation,

	/// <summary>A binding: <c>$q</c>, the <c>$q</c> of <c>$q:</c>, or the <c>#q</c> of a count.</summary>
	Binding,
}

/// <summary>One classified source span in a <c>.gram</c> document.</summary>
readonly struct GramClassifiedSpan(
	int position,
	int length,
	GramSyntaxKind kind,
	string? quickInfo = null,
	int? definitionPosition = null,
	string? ruleSignature = null,
	int ruleParameterCount = 0,
	GramSymbolKind? symbolKind = null)
{
	public int Position { get; } = position;
	public int Length { get; } = length;
	public GramSyntaxKind Kind { get; } = kind;
	public string? QuickInfo { get; } = quickInfo;
	public int? DefinitionPosition { get; } = definitionPosition;
	public string? RuleSignature { get; } = ruleSignature;
	public int RuleParameterCount { get; } = ruleParameterCount;
	public GramSymbolKind? SymbolKind { get; } = symbolKind;
}

enum GramSymbolKind
{
	Rule,
	Parameter,
	Capture,
}

/// <summary>One declaration or reference to a grammar rule.</summary>
readonly struct GramSymbolOccurrence(
	string name,
	int position,
	int length,
	int definitionPosition,
	bool isDefinition,
	GramSymbolKind kind = GramSymbolKind.Rule,
	int scopeStart = 0,
	int scopeEnd = int.MaxValue)
{
	public string Name { get; } = name;
	public int Position { get; } = position;
	public int Length { get; } = length;
	public int DefinitionPosition { get; } = definitionPosition;
	public bool IsDefinition { get; } = isDefinition;
	public GramSymbolKind Kind { get; } = kind;
	public int ScopeStart { get; } = scopeStart;
	public int ScopeEnd { get; } = scopeEnd;
}

readonly record struct GramBracePair(int OpenPosition, int OpenLength, int ClosePosition, int CloseLength);

readonly record struct GramFoldingRange(int Position, int Length, string CollapsedText);

/// <summary>An explicitly named generated C# method declared by a publication.</summary>
readonly record struct GramPublishedApi(string MethodName, int Position, int Length);

enum GramDocumentSymbolKind
{
	Namespace,
	Rule,
	Publication,
}

sealed class GramDocumentSymbol(
	string name,
	GramDocumentSymbolKind kind,
	int position,
	int length,
	int selectionPosition,
	int selectionLength,
	IReadOnlyList<GramDocumentSymbol> children)
{
	public string Name { get; } = name;
	public GramDocumentSymbolKind Kind { get; } = kind;
	public int Position { get; } = position;
	public int Length { get; } = length;
	public int SelectionPosition { get; } = selectionPosition;
	public int SelectionLength { get; } = selectionLength;
	public IReadOnlyList<GramDocumentSymbol> Children { get; } = children;
}

/// <summary>The editor-neutral analysis of one immutable <c>.gram</c> document.</summary>
sealed class GramDocument(
	IReadOnlyList<GramClassifiedSpan> classifications,
	IReadOnlyList<GramDiagnostic> diagnostics,
	IReadOnlyList<GramSymbolOccurrence> symbols,
	IReadOnlyList<GramBracePair> braces,
	IReadOnlyList<GramFoldingRange> foldingRanges,
	IReadOnlyList<GramDocumentSymbol> documentSymbols,
	IReadOnlyList<GramPublishedApi> publishedApis)
{
	public IReadOnlyList<GramClassifiedSpan> Classifications { get; } = classifications;
	public IReadOnlyList<GramDiagnostic> Diagnostics { get; } = diagnostics;
	public IReadOnlyList<GramSymbolOccurrence> Symbols { get; } = symbols;
	public IReadOnlyList<GramBracePair> Braces { get; } = braces;
	public IReadOnlyList<GramFoldingRange> FoldingRanges { get; } = foldingRanges;
	public IReadOnlyList<GramDocumentSymbol> DocumentSymbols { get; } = documentSymbols;
	public IReadOnlyList<GramPublishedApi> PublishedApis { get; } = publishedApis;
}

/// <summary>What a grammar's host says about compiling it, which the editor reads the same way.</summary>
sealed class GramAnalysisOptions
{
	/// <summary>
	/// How much of the text is the document's own, where the rest was spliced on from what
	/// its host includes. Null when all of it is. A <c>parse</c> past this point belongs to
	/// the included grammar, which publishes it itself, as the generator has it.
	/// </summary>
	public int? Own { get; set; }

	/// <summary>Where each included grammar's wrapper ends in the text; see <see cref="GrammarSplice.Cuts"/>.</summary>
	public IReadOnlyList<int>? Cuts { get; set; }

	/// <summary>Whether the host asks for the grammar to be read as tokens: <c>[Gram(Lexical = true)]</c>.</summary>
	public bool Lexical { get; set; }

	/// <summary>
	/// What the host's reading says beside <see cref="Lexical"/>, and which class it is, or null
	/// where there is no host.
	/// </summary>
	/// <remarks>
	/// The carrier, the buffered and byte forms and the rest decide diagnostics of their own: a
	/// carrier named in the attribute silences what the generator says about the one it would
	/// choose, and a buffered form is refused for what it cannot read. Analysed without them, a
	/// grammar is shown what the build does not report.
	/// </remarks>
	internal GramHostReading? Host { get; set; }

	/// <summary>
	/// The options of the project that compiles a grammar which is a file of its own, or null.
	/// </summary>
	/// <remarks>
	/// What the build makes of the diagnostics of a <c>.gram</c> file: <c>NoWarn</c>,
	/// <c>WarningsAsErrors</c>, <c>TreatWarningsAsErrors</c> and a global analyzer configuration
	/// apply to them as to any (<see cref="GramBuildSeverity"/>); a <c>#pragma</c> and an
	/// <c>.editorconfig</c> section are a C# file's and do not. A grammar in a <c>[Gram]</c> is
	/// given its file's by <see cref="EmbeddedGrammarService"/> instead, and leaves this null.
	/// </remarks>
	internal Microsoft.CodeAnalysis.CompilationOptions? Build { get; set; }

	/// <summary>What reads the C# inside <c>@(...)</c>; Roslyn's tokenizer when null.</summary>
	public ICSharpScanner? CSharpScanner { get; set; }

	/// <summary>What a host's reading says, for a grammar with nothing spliced on.</summary>
	internal static GramAnalysisOptions Of(GramHostReading host)
	{
		return new GramAnalysisOptions
		{
			Lexical = host.Options.Lexical,
			Host    = host,
		};
	}
}

/// <summary>A reading of a grammar's host: its options, and the class the parser goes into.</summary>
/// <param name="ClassName">The class as the generator names it: the enclosing classes and type parameters with it.</param>
/// <param name="Namespace">Its namespace, or null for the global one.</param>
sealed record GramHostReading(GramHostOptions Options, string ClassName, string? Namespace)
{
	/// <summary>A reading of this class.</summary>
	public static GramHostReading Of(GramHostOptions options, Microsoft.CodeAnalysis.INamedTypeSymbol type)
	{
		var names = new List<string>();

		for (var at = type; at is not null; at = at.ContainingType)
			names.Insert(0, at.TypeParameters.Length == 0
				? at.Name
				: at.Name + "<" + string.Join(", ", at.TypeParameters.Select(static parameter => parameter.Name)) + ">");

		return new GramHostReading(
			options,
			string.Join(".", names),
			type.ContainingNamespace is { IsGlobalNamespace: false } space ? space.ToDisplayString() : null);
	}
}

/// <summary>
/// Adapts the existing compiler front-end to editor operations without reproducing
/// grammar recognition in an editor integration.
/// </summary>
static class GramLanguageService
{
	/// <summary>The words a grammar document colours as keywords wherever they stand, and the built-in rules with them.</summary>
	/// <remarks>
	/// The built-in rules come from the binder that resolves them, and the words from
	/// <see cref="GramVocabulary"/>, which the generator's tests hold to what the parser takes.
	/// The contextual ones are coloured only where the parser reads them as keywords.
	/// </remarks>
	static readonly HashSet<string> Keywords = new(
		GrammarBinder.BuiltIn.Concat(GramVocabulary.Keywords.Keys.Except(GramVocabulary.ContextualKeywords)),
		StringComparer.Ordinal);

	/// <summary>Analyzes a complete snapshot of a standalone <c>.gram</c> document.</summary>
	public static GramDocument Analyze(string text)
	{
		return Analyze(text, null);
	}

	/// <summary>
	/// Analyzes a complete snapshot of a <c>.gram</c> document compiled the way its host
	/// compiles it.
	/// </summary>
	/// <param name="text">The document, with whatever its host includes already spliced on after it.</param>
	/// <param name="options">What the host's attribute says, or null for a grammar with no host.</param>
	/// <remarks>
	/// The analysis runs on a stack of its own (<see cref="DeepStack.Entry{T}"/>), so that how deep a
	/// grammar's rules call one another is not the editor's thread's to bound.
	/// </remarks>
	public static GramDocument Analyze(string text, GramAnalysisOptions? options)
	{
		return Analyze(text, options, null, CancellationToken.None);
	}

	/// <summary>
	/// As <see cref="Analyze(string, GramAnalysisOptions?)"/>, telling the clock where the compiler's part ends,
	/// and ended by the token while the grammar is compiled.
	/// </summary>
	internal static GramDocument Analyze(
		string text, GramAnalysisOptions? options, GramAnalysisClock? clock, CancellationToken cancellationToken)
	{
		if (text is null)
			throw new ArgumentNullException(nameof(text));

		return DeepStack.Entry(() => AnalyzeHere(text, options, clock, cancellationToken));
	}

	/// <summary><see cref="Analyze(string, GramAnalysisOptions?)"/> on whichever thread it is called on.</summary>
	static GramDocument AnalyzeHere(
		string text, GramAnalysisOptions? options, GramAnalysisClock? clock, CancellationToken cancellationToken)
	{
		// Compiled first, because where a name resolves is the binder's to say: a rule named
		// in an included grammar, through a `using` or a qualified name, is found by the same
		// lookup the generator makes, and not by the first rule anywhere that has its name.
		GrammarModel? model = null;
		var scanner     = options?.CSharpScanner ?? RoslynCSharpScanner.Instance;
		var compiling   = CompilerOptions(options, bound => model = bound);

		compiling.CancellationToken = cancellationToken;

		var compilation = GramCompiler.Compile(text, compiling);

		clock?.StartPostProcessing();

		var tokens = GramLexer.Tokenize(
			text, scanner, GramCompiler.CutsOf(options?.Own, options?.Cuts), text.Length, null);
		var parsed = GramParser.Parse(tokens);
		var classifications = new List<GramClassifiedSpan>(tokens.Count);
		var (rules, rulesByPosition) = RuleDefinitions(text, parsed.File.Decls, tokens.Tokens);
		var resolved = Resolution.Of(model, text.Length, options?.Own);
		var symbols = SymbolOccurrences(parsed.File.Decls, tokens.Tokens, rules, resolved);
		var symbolsByPosition = symbols.ToDictionary(static symbol => symbol.Position);
		var givesBackMarkers = GivesBackMarkers(parsed.File.Decls, tokens.Tokens);
		var contextualKeywords = ConditionKeywordPositions(parsed.File.Decls, tokens.Tokens);
		contextualKeywords.UnionWith(OnFailKeywordPositions(parsed.File.Decls, tokens.Tokens));
		contextualKeywords.UnionWith(PublicationAccessKeywordPositions(parsed.File.Decls, tokens.Tokens));

		foreach (var token in tokens.Tokens)
			if (TryClassify(token, contextualKeywords, out var kind))
			{
				// A word of the notation used as a name — a rule called `state`, declared or
				// referred to — is a name there: the parser read it as one, and so did the binder.
				if (kind == GramSyntaxKind.Keyword && token.Kind == TokenKind.Identifier &&
					GramVocabulary.Keywords.ContainsKey(token.Value!) &&
					!GramVocabulary.ReservedWords.Contains(token.Value!) &&
					!contextualKeywords.Contains(token.Position) &&
					symbolsByPosition.ContainsKey(token.Position))
					kind = GramSyntaxKind.Identifier;

				if (symbolsByPosition.TryGetValue(token.Position, out var symbol) &&
					symbol.Kind != GramSymbolKind.Rule)
					classifications.Add(new GramClassifiedSpan(
						token.Position,
						token.Length,
						kind,
						symbol.Kind == GramSymbolKind.Parameter
							? $"{symbol.Name}: DotGram rule parameter"
							: $"{symbol.Name}: DotGram capture",
						symbol.DefinitionPosition,
						symbol.Name,
						symbolKind: symbol.Kind));
				else if (symbolsByPosition.TryGetValue(token.Position, out symbol) &&
					rulesByPosition.TryGetValue(symbol.DefinitionPosition, out var rule) ||
					token.Kind is not (TokenKind.BindingName or TokenKind.LengthName) &&
					token.Value is not null && rules.TryGetValue(token.Value, out rule) &&
					resolved.SameGrammar(token.Position, rule.Position))
					classifications.Add(new GramClassifiedSpan(
						token.Position,
						token.Length,
						kind,
						rule.ExpandedDefinition,
						rule.Position,
						rule.Signature,
						rule.ParameterCount,
						GramSymbolKind.Rule));
				else
					classifications.Add(new GramClassifiedSpan(
						token.Position,
						token.Length,
						kind,
						givesBackMarkers.Contains(token.Position)
							? "DotGram rule backtracking marker: this rule may give back within its body"
							: null));
			}

		ClassifyComments(text, tokens.Tokens, classifications);
		ClassifyPragmas(text, tokens.Pragmas, classifications);

		Overlay(classifications, GramCSharpClassifier.Classify(text, parsed.File));

		classifications.Sort(static (left, right) => left.Position.CompareTo(right.Position));

		var (braces, foldingRanges) = Structure(text, tokens.Tokens, rules, classifications);
		var documentSymbols = DocumentSymbols(parsed.File.Decls, tokens.Tokens);
		var publishedApis = PublishedApis(parsed.File.Decls, tokens.Tokens);

		return new GramDocument(
			classifications,
			Built(NormalizeDiagnostics(compilation.Diagnostics, tokens.Tokens), options?.Build),
			symbols,
			braces,
			foldingRanges,
			documentSymbols,
			publishedApis);
	}

	/// <summary>
	/// What the generator's compiler is handed for a grammar the editor analyses: the host's
	/// options as the generator passes them (<see cref="GramHostOptions.ApplyTo"/>), less what
	/// needs the host's C# or its build to mean anything.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The editor resolves no C# type a grammar names, so its resolver's noes are not known to be
	/// true, and what only they would report is left to the build (<see cref="UnseenHostSymbolResolver"/>).
	/// </para>
	/// <para>
	/// Left out: the location type, which locates the rules whose types implement it; what only
	/// shapes the emitted text (the support shared between readings, the static imports, a
	/// suffix class the host declares, the language descriptor); and the switches a build sets
	/// for a whole project — <c>DotGramTrace</c>, <c>DotGramPositionalFollow</c> and the
	/// repository's own <c>DOTGRAM_*</c> symbols — which the editor's analysis, handed a semantic
	/// model, has no project to read from. A trace build changes only which names the generated
	/// class reserves.
	/// </para>
	/// </remarks>
	internal static GramCompilerOptions CompilerOptions(GramAnalysisOptions? options, Action<GrammarModel>? bound = null)
	{
		var result = new GramCompilerOptions
		{
			CSharpScanner  = options?.CSharpScanner ?? RoslynCSharpScanner.Instance,
			SymbolResolver = UnseenHostSymbolResolver.Instance,
			Own            = options?.Own,
			Cuts           = options?.Cuts,
			Bound          = bound,
		};

		if (options?.Host is { } host)
		{
			host.Options.ApplyTo(result);
			result.ClassName = host.ClassName;
			result.Namespace = host.Namespace;
		}

		result.Lexical = options?.Lexical ?? false;

		// A second on every analysis of a large document, for a hint the build says: left to the build.
		result.AnalyseSharedRecursion = false;

		// The settled copies change only how the parser is printed, and where a machine is not a reader they
		// cost a second compilation for nothing: left to the build, which says that they are dropped
		// (GRAM5022, GRAM5023); the editor, never settling, has no copy to say it of.
		result.SettleRunTails = false;

		return result;
	}

	/// <summary>
	/// What the build shows of a grammar file's diagnostics, under its project's options, or with none: never
	/// what a <c>#pragma warning</c> of the grammar covers.
	/// </summary>
	static IReadOnlyList<GramDiagnostic> Built(
		IReadOnlyList<GramDiagnostic> diagnostics, Microsoft.CodeAnalysis.CompilationOptions? options)
	{
		var build  = new GramBuildSeverity(null, options);
		var result = new List<GramDiagnostic>(diagnostics.Count);

		foreach (var diagnostic in diagnostics)
			if (build.Of(diagnostic, diagnostic.Position) is { } severity)
				result.Add(severity == diagnostic.Severity ? diagnostic : diagnostic with { Severity = severity });

		return result;
	}

	static HashSet<int> ConditionKeywordPositions(
		IReadOnlyList<Decl> declarations,
		IReadOnlyList<Token> tokens)
	{
		var result = new HashSet<int>();
		Collect(declarations);
		return result;

		void Collect(IReadOnlyList<Decl> items)
		{
			foreach (var declaration in items)
				switch (declaration)
				{
					case Decl.Rule rule:
						Visit(rule.Body);
						break;
					case Decl.Namespace @namespace:
						Collect(@namespace.Decls);
						break;
				}
		}

		void Visit(Expr expression)
		{
			if (expression is Expr.Condition(var test))
			{
				var operands = Test.Operands(test).Concat(Test.Guards(test)).ToArray();

				for (var index = FirstTokenAtOrAfter(tokens, expression.At.Position);
					index < tokens.Count && tokens[index].Position < expression.At.End;
					index++)
				{
					var token = tokens[index];

					if (token.Kind == TokenKind.Identifier &&
						token.Value is "is" or "not" or "and" or "or" &&
						!operands.Any(operand =>
							token.Position >= operand.At.Position && token.Position < operand.At.End))
						result.Add(token.Position);
				}

				foreach (var operand in operands)
					Visit(operand);

				return;
			}

			foreach (var child in Dump.Children(expression))
				Visit(child);
		}
	}

	static int FirstTokenAtOrAfter(IReadOnlyList<Token> tokens, int position)
	{
		var low = 0;
		var high = tokens.Count;

		while (low < high)
		{
			var middle = low + (high - low) / 2;
			if (tokens[middle].Position < position)
				low = middle + 1;
			else
				high = middle;
		}

		return low;
	}

	/// <summary>The furthest end of the tokens that start within <paramref name="at"/>, or null when none does.</summary>
	/// <remarks>
	/// Only those tokens are visited, found by where they start, and not every token of the
	/// text once per declaration: a grammar of thousands of rules made that a second.
	/// </remarks>
	static int? EndOfTokens(IReadOnlyList<Token> tokens, Location at)
	{
		int? result = null;

		for (var index = FirstTokenAtOrAfter(tokens, at.Position);
			index < tokens.Count && tokens[index].Position < at.End;
			index++)
			result = Math.Max(result ?? int.MinValue, tokens[index].Position + tokens[index].Length);

		return result;
	}

	static HashSet<int> OnFailKeywordPositions(
		IReadOnlyList<Decl> declarations,
		IReadOnlyList<Token> tokens)
	{
		var result = new HashSet<int>();
		Collect(declarations);
		return result;

		void Collect(IReadOnlyList<Decl> items)
		{
			foreach (var declaration in items)
				switch (declaration)
				{
					case Decl.Rule rule:
						Guards(rule.Body);

						if (rule.OnFail is null)
							break;

						for (var index = 0; index + 2 < tokens.Count; index++)
							if (tokens[index].Position >= rule.At.Position &&
								tokens[index + 2].Position < rule.Body.At.Position &&
								tokens[index].Kind == TokenKind.Identifier &&
								tokens[index].Value == "on" &&
								tokens[index + 1].Kind == TokenKind.Identifier &&
								tokens[index + 1].Value == "fail" &&
								tokens[index + 2].Kind == TokenKind.String)
							{
								result.Add(tokens[index].Position);
								result.Add(tokens[index + 1].Position);
								break;
							}
						break;
					case Decl.Namespace @namespace:
						Collect(@namespace.Decls);
						break;
				}
		}

		// A guard's own `on fail "…"` (§7.5): the two words where the parser took them, after its C#.
		void Guards(Expr expression)
		{
			if (expression is Expr.Guard { OnFail: not null, OnFailAt: >= 0 and var at })
				for (var index = 0; index + 1 < tokens.Count; index++)
					if (tokens[index].Position == at)
					{
						result.Add(at);
						result.Add(tokens[index + 1].Position);

						break;
					}

			foreach (var child in Dump.Children(expression))
				Guards(child);
		}
	}

	static HashSet<int> PublicationAccessKeywordPositions(
		IReadOnlyList<Decl> declarations,
		IReadOnlyList<Token> tokens)
	{
		var result = new HashSet<int>();
		Collect(declarations);
		return result;

		void Collect(IReadOnlyList<Decl> items)
		{
			foreach (var declaration in items)
				switch (declaration)
				{
					// Every word the parser took before the verb: the access and `positional`, each
					// where it stands, so that `positional` after `internal` is coloured too.
					case Decl.Publish publication:
						result.UnionWith(publication.ModifierPositions);
						break;
					case Decl.Namespace @namespace:
						Collect(@namespace.Decls);
						break;
				}
		}
	}

	static HashSet<int> GivesBackMarkers(
		IReadOnlyList<Decl> declarations,
		IReadOnlyList<Token> tokens)
	{
		var result = new HashSet<int>();
		Collect(declarations);
		return result;

		void Collect(IReadOnlyList<Decl> items)
		{
			foreach (var declaration in items)
				switch (declaration)
				{
					case Decl.Rule { GivesBack: true } rule:
						for (var index = 0; index + 1 < tokens.Count; index++)
							if (tokens[index].Kind == TokenKind.Identifier &&
								tokens[index].Value == rule.Name &&
								tokens[index].Position >= rule.At.Position &&
								tokens[index].Position < rule.At.End &&
								tokens[index + 1].Kind == TokenKind.Question)
							{
								result.Add(tokens[index + 1].Position);
								break;
							}
						break;
					case Decl.Namespace @namespace:
						Collect(@namespace.Decls);
						break;
				}
		}
	}

	static IReadOnlyList<GramPublishedApi> PublishedApis(
		IReadOnlyList<Decl> declarations,
		IReadOnlyList<Token> tokens)
	{
		var result = new List<GramPublishedApi>();

		foreach (var declaration in declarations)
			switch (declaration)
			{
				case Decl.Namespace @namespace:
					result.AddRange(PublishedApis(@namespace.Decls, tokens));
					break;

				case Decl.Publish { Alias: not null } publish:
					var alias = tokens.LastOrDefault(token =>
						token.Kind == TokenKind.Identifier &&
						token.Value == publish.Alias &&
						token.Position >= publish.At.Position &&
						token.Position < publish.At.End);
					if (alias.Length > 0)
						result.Add(new GramPublishedApi(publish.Alias, alias.Position, alias.Length));
					break;
			}

		return result;
	}

	static IReadOnlyList<GramDocumentSymbol> DocumentSymbols(
		IReadOnlyList<Decl> declarations,
		IReadOnlyList<Token> tokens)
	{
		var result = new List<GramDocumentSymbol>(declarations.Count);

		foreach (var declaration in declarations)
		{
			var end = EndOfTokens(tokens, declaration.At) ?? declaration.At.End;

			switch (declaration)
			{
				case Decl.Rule rule:
					result.Add(new GramDocumentSymbol(
						rule.Name,
						GramDocumentSymbolKind.Rule,
						declaration.At.Position,
						end - declaration.At.Position,
						declaration.At.Position,
						rule.Name.Length,
						[]));
					break;

				case Decl.Namespace @namespace:
					var namespaceToken = tokens.FirstOrDefault(token =>
						token.Kind == TokenKind.Identifier &&
						token.Value == @namespace.Name &&
						token.Position >= declaration.At.Position &&
						token.Position < declaration.At.End);
					result.Add(new GramDocumentSymbol(
						@namespace.Name,
						GramDocumentSymbolKind.Namespace,
						declaration.At.Position,
						end - declaration.At.Position,
						namespaceToken.Position,
						namespaceToken.Length,
						DocumentSymbols(@namespace.Decls, tokens)));
					break;

				case Decl.Publish publish:
					// A rule published by a qualified name, `parse Dialect.Select`, is several tokens:
					// the name is selected from its first to its last.
					var selected = QualifiedName(tokens, publish.RuleName, declaration.At) ?? (declaration.At.Position, 0);
					result.Add(new GramDocumentSymbol(
						$"{publish.Kind.ToString().ToLowerInvariant()} {publish.RuleName}",
						GramDocumentSymbolKind.Publication,
						declaration.At.Position,
						end - declaration.At.Position,
						selected.Position,
						selected.Length,
						[]));
					break;
			}
		}

		return result;
	}

	/// <summary>
	/// Where a name, qualified or not, is written in a declaration: its segments as identifier tokens
	/// in sequence, each but the last followed by a dot. The first such run, or null where there is none.
	/// </summary>
	static (int Position, int Length)? QualifiedName(IReadOnlyList<Token> tokens, string name, Location at)
	{
		var segments = name.Split('.');

		for (var start = 0; start < tokens.Count; start++)
		{
			if (tokens[start].Position < at.Position || tokens[start].Position >= at.End)
				continue;

			var index = start;
			var found = true;

			for (var segment = 0; segment < segments.Length && found; segment++)
			{
				if (segment > 0)
					found = index < tokens.Count && tokens[index++].Kind == TokenKind.Dot;

				found = found &&
					index < tokens.Count &&
					tokens[index].Kind == TokenKind.Identifier &&
					tokens[index].Value == segments[segment] &&
					tokens[index].Position < at.End;

				index++;
			}

			if (found)
			{
				var last = tokens[index - 1];

				return (tokens[start].Position, last.Position + last.Length - tokens[start].Position);
			}
		}

		return null;
	}

	static (IReadOnlyList<GramBracePair> Braces, IReadOnlyList<GramFoldingRange> FoldingRanges) Structure(
		string text,
		IReadOnlyList<Token> tokens,
		IReadOnlyDictionary<string, RuleInfo> rules,
		IReadOnlyList<GramClassifiedSpan> classifications)
	{
		var braces = new List<GramBracePair>();
		var parentheses = new Stack<Token>();
		var brackets    = new Stack<Token>();
		var blocks      = new Stack<Token>();

		foreach (var token in tokens)
			switch (token.Kind)
			{
				case TokenKind.OpenParen:   parentheses.Push(token); break;
				case TokenKind.OpenBracket: brackets.Push(token);    break;
				case TokenKind.OpenBrace:   blocks.Push(token);       break;
				case TokenKind.CloseParen:   Close(parentheses, token); break;
				case TokenKind.CloseBracket: Close(brackets, token);    break;
				case TokenKind.CloseBrace:   Close(blocks, token);       break;
			}

		var pairedPositions = new HashSet<int>(braces.SelectMany(static pair =>
			new[] { pair.OpenPosition, pair.ClosePosition }));
		var classifiedParentheses = new Stack<GramClassifiedSpan>();
		var classifiedBrackets    = new Stack<GramClassifiedSpan>();
		var classifiedBlocks      = new Stack<GramClassifiedSpan>();

		foreach (var span in classifications)
		{
			if (span.Kind != GramSyntaxKind.Punctuation ||
				span.Length != 1 ||
				pairedPositions.Contains(span.Position))
				continue;

			switch (text[span.Position])
			{
				case '(': classifiedParentheses.Push(span); break;
				case '[': classifiedBrackets.Push(span);    break;
				case '{': classifiedBlocks.Push(span);      break;
				case ')': CloseClassified(classifiedParentheses, span); break;
				case ']': CloseClassified(classifiedBrackets, span);    break;
				case '}': CloseClassified(classifiedBlocks, span);       break;
			}
		}

		braces.Sort(static (left, right) => left.OpenPosition.CompareTo(right.OpenPosition));

		var folding = new List<GramFoldingRange>();
		var starts = new HashSet<int>();

		foreach (var rule in rules.Values)
			AddFold(rule.Position, rule.Definition.Length, rule.Signature + " …");

		foreach (var pair in braces)
			AddFold(
				pair.OpenPosition,
				pair.ClosePosition + pair.CloseLength - pair.OpenPosition,
				text.Substring(pair.OpenPosition, pair.OpenLength) + "…" +
				text.Substring(pair.ClosePosition, pair.CloseLength));

		foreach (var comment in classifications)
			if (comment.Kind == GramSyntaxKind.Comment &&
				comment.Length >= 4 &&
				text.AsSpan(comment.Position, 2).SequenceEqual("/*".AsSpan()))
				AddFold(comment.Position, comment.Length, "/*…*/");

		folding.Sort(static (left, right) => left.Position.CompareTo(right.Position));
		return (braces, folding);

		void Close(Stack<Token> stack, Token close)
		{
			if (stack.Count == 0)
				return;

			var open = stack.Pop();
			braces.Add(new GramBracePair(open.Position, open.Length, close.Position, close.Length));
		}

		void CloseClassified(Stack<GramClassifiedSpan> stack, GramClassifiedSpan close)
		{
			if (stack.Count == 0)
				return;

			var open = stack.Pop();
			braces.Add(new GramBracePair(open.Position, open.Length, close.Position, close.Length));
		}

		void AddFold(int position, int length, string collapsedText)
		{
			if (length <= 0 || !starts.Add(position))
				return;

			var end = position + length;
			if (end > text.Length || text.IndexOf('\n', position, length) < 0)
				return;

			folding.Add(new GramFoldingRange(position, length, collapsedText));
		}
	}

	/// <summary>
	/// The compiler's diagnostics as the editor shows them: a GRAM3002 that covers a whole
	/// reference is narrowed to the name the reference starts with, which is what an underline
	/// is wanted under. Internal for the parity tests, which hold the compiler's diagnostics to
	/// the editor's through it.
	/// </summary>
	internal static IReadOnlyList<GramDiagnostic> NormalizeDiagnostics(
		IReadOnlyList<GramDiagnostic> diagnostics,
		IReadOnlyList<Token> tokens)
	{
		return diagnostics.Select(diagnostic =>
		{
			if (diagnostic.Id != "GRAM3002")
				return diagnostic;

			var token = tokens.FirstOrDefault(candidate =>
				candidate.Position == diagnostic.Position && candidate.Kind == TokenKind.Identifier);

			return token.Length > 0 && token.Length < diagnostic.Length
				? diagnostic with { Length = token.Length }
				: diagnostic;
		}).ToArray();
	}

	/// <summary>Where the binder sent each name, by the position the name is written at.</summary>
	/// <remarks>
	/// Only rules declared inside the text: the standard library is spliced on past its end,
	/// and a definition there is a place nobody can be taken to.
	/// </remarks>
	sealed class Resolution
	{
		/// <summary>A rule reference's position, to the position of the rule it names.</summary>
		public readonly Dictionary<int, int> References = [];

		/// <summary>A <c>parse</c>/<c>find</c> directive's position, to the rule it publishes.</summary>
		public readonly Dictionary<int, int> Publications = [];

		/// <summary>An <c>A = B</c> entry's position, to the rules its two sides name.</summary>
		public readonly Dictionary<int, (int? Left, int? Right)> Rebindings = [];

		/// <summary>How much of the text is the document's own, where the rest is included.</summary>
		public int? Own { get; private set; }

		public static Resolution Of(GrammarModel? model, int length, int? own)
		{
			var result = new Resolution { Own = own };

			if (model is null)
				return result;

			foreach (var binding in model.Bindings)
			{
				var reference = binding.Key switch
				{
					Expr.Reference direct => direct,
					Expr.Call call        => call.Target,
					_                     => null,
				};

				if (reference is not null && Declared(binding.Value as RuleSymbol, length) is int declared)
					result.References[reference.At.Position] = declared;
			}

			foreach (var publication in model.Publications)
				if (Declared(publication.Rule, length) is int declared)
					result.Publications[publication.At.Position] = declared;

			foreach (var rebindings in model.WithOwnRebindings.Values)
				result.Add(rebindings, length);

			foreach (var publication in model.Publications)
				result.Add(publication.OwnRebindings, length);

			result.AddNamespaces(model.Root, length);

			return result;
		}

		/// <summary>
		/// Whether a name looked up by its spelling may go to a rule declared at <paramref name="rule"/>:
		/// not across the seam between the document's own text and what was spliced on after it,
		/// which the binder never crosses either.
		/// </summary>
		public bool SameGrammar(int name, int rule)
		{
			return Own is not int own || (name < own) == (rule < own);
		}

		void Add(IReadOnlyList<ResolvedRebinding> rebindings, int length)
		{
			foreach (var rebinding in rebindings)
				Rebindings[rebinding.At.Position] = (Declared(rebinding.Left, length), Declared(rebinding.Right, length));
		}

		void AddNamespaces(GrammarNamespace scope, int length)
		{
			Add(scope.OwnRebindings, length);

			foreach (var nested in scope.Nested)
				AddNamespaces(nested, length);
		}

		static int? Declared(RuleSymbol? rule, int length)
		{
			return rule?.Declaration is { } declaration && declaration.At.Position < length
				? declaration.At.Position
				: null;
		}
	}

	static IReadOnlyList<GramSymbolOccurrence> SymbolOccurrences(
		IReadOnlyList<Decl> declarations,
		IReadOnlyList<Token> tokens,
		IReadOnlyDictionary<string, RuleInfo> rules,
		Resolution resolved)
	{
		var result = new List<GramSymbolOccurrence>();
		var positions = new HashSet<int>();
		Dictionary<string, int>? parameters = null;
		Dictionary<string, int>? captures   = null;
		Location? localScope = null;

		// Whether what is being visited is a value, where a name may be a capture; where a
		// recognizer goes it is a rule's or a parameter's, as the binder reads it.
		var inValue = false;

		VisitDeclarations(declarations);
		result.Sort(static (left, right) => left.Position.CompareTo(right.Position));

		return result;

		void AddOccurrence(
			string name,
			Location at,
			int definitionPosition,
			bool isDefinition,
			GramSymbolKind kind)
		{
			if (!positions.Add(at.Position))
				return;

			result.Add(new GramSymbolOccurrence(
				name,
				at.Position,
				name.Length,
				definitionPosition,
				isDefinition,
				kind,
				kind == GramSymbolKind.Rule ? 0 : localScope!.Value.Position,
				kind == GramSymbolKind.Rule ? int.MaxValue : localScope!.Value.End));
		}

		void AddRule(string name, Location at, bool isDefinition)
		{
			// A declaration is its own definition: two grammars spliced together may each
			// declare a rule of one name, and neither is the other's.
			if (isDefinition)
			{
				AddOccurrence(name, at, at.Position, true, GramSymbolKind.Rule);
				return;
			}

			// Where the binder sent it, and the name is the last part of what is written:
			// `Sql92.Lexical.Digits` is a use of `Digits`, and that word is what is underlined,
			// renamed and found.
			if (resolved.References.TryGetValue(at.Position, out var definition))
			{
				AddResolved(name, at.Position, at.End, definition);
				return;
			}

			AddByName(name, at);
		}

		/// <summary>
		/// A use the binder resolved, as the last part of what is written between
		/// <paramref name="start"/> and <paramref name="end"/>: `Sql92.Lexical.Digits` is a use
		/// of `Digits`, and that word is what is underlined, renamed and found.
		/// </summary>
		void AddResolved(string name, int start, int end, int definition)
		{
			var simple = name.Substring(name.LastIndexOf('.') + 1);
			var last   = (Token?)null;

			for (var index = FirstTokenAtOrAfter(tokens, start);
				index < tokens.Count && tokens[index].Position < end;
				index++)
				if (tokens[index].Kind == TokenKind.Identifier && tokens[index].Value == simple)
					last = tokens[index];

			if (last is { } token)
				AddOccurrence(simple, new Location(token.Position, token.Length), definition, false, GramSymbolKind.Rule);
		}

		/// <summary>
		/// A use the binder did not resolve, looked up by its spelling, on the same side of the
		/// seam between the document and what it includes.
		/// </summary>
		void AddByName(string name, Location at)
		{
			if (rules.TryGetValue(name, out var rule) && resolved.SameGrammar(at.Position, rule.Position))
				AddOccurrence(name, at, rule.Position, false, GramSymbolKind.Rule);
		}

		void VisitDeclarations(IReadOnlyList<Decl> items)
		{
			foreach (var declaration in items)
				switch (declaration)
				{
					case Decl.Rule rule:
						AddRule(rule.Name, rule.At, true);
						VisitRule(rule);
						break;
					case Decl.Namespace @namespace:
						VisitDeclarations(@namespace.Decls);
						break;
					case Decl.Publish publish:
						if (resolved.Publications.TryGetValue(publish.At.Position, out var published))
							AddResolved(publish.RuleName, publish.At.Position, publish.At.End, published);
						else
						{
							var token = tokens.FirstOrDefault(candidate =>
								candidate.Position >= publish.At.Position &&
								candidate.Position < publish.At.End &&
								candidate.Value == publish.RuleName);
							if (token.Length > 0)
								AddRule(publish.RuleName, new Location(token.Position, token.Length), false);
						}
						foreach (var rebinding in publish.Rebindings) AddRebinding(rebinding);
						break;
				}
		}

		void VisitRule(Decl.Rule rule)
		{
			parameters = new Dictionary<string, int>(StringComparer.Ordinal);
			captures   = new Dictionary<string, int>(StringComparer.Ordinal);
			localScope = rule.At;

			foreach (var parameter in rule.Params)
			{
				if (!parameters.TryGetValue(parameter.Name, out var definition))
					parameters.Add(parameter.Name, definition = parameter.At.Position);
				AddOccurrence(
					parameter.Name,
					new Location(parameter.At.Position, parameter.Name.Length),
					definition,
					true,
					GramSymbolKind.Parameter);
				if (parameter.Type is not null) VisitType(parameter.Type);
			}

			if (rule.Type is not null) VisitType(rule.Type);
			CollectCaptures(rule.Body);
			Visit(rule.Body);

			parameters = null;
			captures   = null;
			localScope = null;
		}

		/// <summary>Every capture of one scope: a rule's, or a constructing group's.</summary>
		void CollectCaptures(Expr expression)
		{
			// A constructing group owns its captures (syntax.md 3.7): its names do not escape,
			// and its factory cannot reach what stands outside. They are collected where the
			// group is visited; descending into one here would hoist them into the rule, and a
			// second group capturing the same name would then read as another use of the first --
			// one symbol where there are two, so Rename would rename inside both groups.
			if (expression is Expr.Group nested && Constructs(nested.Body))
				return;

			if (expression is Expr.Capture capture)
			{
				if (!captures!.TryGetValue(capture.Name, out var definition))
					captures.Add(capture.Name, definition = capture.At.Position);
				AddOccurrence(
					capture.Name,
					new Location(capture.At.Position, capture.Name.Length),
					definition,
					true,
					GramSymbolKind.Capture);
			}

			foreach (var child in Dump.Children(expression))
				CollectCaptures(child);
		}

		/// <summary>Whether a group constructs, which is what gives it a scope of its own.</summary>
		/// <remarks>
		/// Through its alternatives, because `( a => @(x) | b => @(y) )` is one group and each
		/// alternative constructs. A plain group keeps the capture scope it always had.
		/// </remarks>
		static bool Constructs(Expr body)
		{
			return body switch
			{
				Expr.Construct => true,
				Expr.Choice(var alternatives) => alternatives.Any(Constructs),
				_ => false,
			};
		}

		void VisitType(TypeRef type)
		{
			if (!type.IsHost)
				AddReference(type.Name, new Location(type.At.Position, type.Name.Length));
		}

		void AddReference(string name, Location at)
		{
			if (parameters is not null && parameters.TryGetValue(name, out var parameter))
				AddOccurrence(name, at, parameter, false, GramSymbolKind.Parameter);
			else if (inValue && captures is not null && captures.TryGetValue(name, out var capture))
				AddOccurrence(name, at, capture, false, GramSymbolKind.Capture);
			else
				AddRule(name, at, false);
		}

		void AddExpressionReference(Expr.Reference reference)
		{
			if (!reference.IsHost)
				AddReference(reference.Name, reference.At);
		}

		void AddCSharpReferences(Expr.HostFragment expression)
		{
			var syntax = SyntaxFactory.ParseExpression(expression.Text);
			var offset = expression.At.Position + 2;

			foreach (var identifier in syntax.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
			{
				if (identifier.Parent is MemberAccessExpressionSyntax member && member.Name == identifier)
					continue;

				var name = identifier.Identifier.ValueText;
				var at = new Location(offset + identifier.SpanStart, identifier.Span.Length);
				if (parameters is not null && parameters.TryGetValue(name, out var parameter))
					AddOccurrence(name, at, parameter, false, GramSymbolKind.Parameter);
				else if (captures is not null && captures.TryGetValue(name, out var capture))
					AddOccurrence(name, at, capture, false, GramSymbolKind.Capture);
			}
		}

		/// <summary>
		/// The two names of an <c>A = B</c> entry, each where the binder sent it. Each side is
		/// its own span — the `=` divides them — and a name is the last part of what is written
		/// there, so the <c>Word</c> of <c>Sql92.Word</c> is never taken for a rule <c>Word</c>.
		/// </summary>
		void AddRebinding(Rebinding rebinding)
		{
			var equals = rebinding.At.End;

			for (var index = FirstTokenAtOrAfter(tokens, rebinding.At.Position);
				index < tokens.Count && tokens[index].Position < rebinding.At.End;
				index++)
				if (tokens[index].Kind == TokenKind.Equals)
				{
					equals = tokens[index].Position;
					break;
				}

			resolved.Rebindings.TryGetValue(rebinding.At.Position, out var sides);

			AddSide(rebinding.Left, rebinding.At.Position, equals, sides.Left);
			AddSide(rebinding.Right, equals, rebinding.At.End, sides.Right);
		}

		/// <remarks>
		/// A side the binder could not resolve is left without a symbol: it is reported as
		/// unknown, and a guess by spelling is how the tail of a qualified name came to be
		/// renamed with a rule of the same name.
		/// </remarks>
		void AddSide(string name, int start, int end, int? definition)
		{
			if (definition is int resolvedTo)
				AddResolved(name, start, end, resolvedTo);
		}

		void Visit(Expr item)
		{
			switch (item)
			{
				case Expr.HostFragment csharp:
					AddCSharpReferences(csharp);
					break;
				case Expr.Switch selected:
					VisitValue(selected.Value);
					foreach (var branch in selected.Cases) Visit(branch.Body);
					break;
				case Expr.Choice choice:
					foreach (var alternative in choice.Alternatives) Visit(alternative);
					break;
				case Expr.Sequence sequence:
					foreach (var operand in sequence.Operands) Visit(operand);
					break;
				case Expr.Glued glued:
					foreach (var operand in glued.Operands) Visit(operand);
					break;
				case Expr.Construct construct:
					Visit(construct.Pattern);
					VisitValue(construct.Value);
					break;
				case Expr.Bound bound:
					Visit(bound.Body);
					break;
				case Expr.Recovering recovering:
					Visit(recovering.Body);
					Visit(recovering.Sync);
					if (recovering.Factory is not null) VisitValue(recovering.Factory);
					break;
				case Expr.Guard guard:
					VisitValue(guard.Value);
					break;
				case Expr.Condition condition:
					foreach (var operand in Test.Operands(condition.Test)) Visit(operand);
					foreach (var guard in Test.Guards(condition.Test)) VisitValue(guard);
					break;
				case Expr.Capture capture:
					Visit(capture.Operand);
					break;
				case Expr.Bind bind:
					// The name belongs to no symbol here: a binding is neither a rule nor a capture.
					Visit(bind.Operand);
					break;
				case Expr.Group group:
					if (Constructs(group.Body))
					{
						var outer = captures;

						captures = new Dictionary<string, int>(StringComparer.Ordinal);
						CollectCaptures(group.Body);
						Visit(group.Body);

						captures = outer;
					}
					else
						Visit(group.Body);
					break;
				case Expr.Atomic atomic:
					Visit(atomic.Body);
					break;
				case Expr.Lookahead lookahead:
					Visit(lookahead.Operand);
					break;
				case Expr.ElementSet set:
					foreach (var element in set.Items)
						if (element is Elem.Ref reference) AddExpressionReference(reference.Reference);
					break;
				case Expr.Reference reference:
					AddExpressionReference(reference);
					break;
				case Expr.Call call:
					AddExpressionReference(call.Target);
					foreach (var argument in call.Arguments) Visit(argument);
					break;
				case Expr.Quantified quantified:
					Visit(quantified.Operand);
					AddCount(quantified.MinName, quantified.At);
					AddCount(quantified.MaxName, quantified.At);
					break;
				case Expr.With with:
					Visit(with.Operand);
					foreach (var rebinding in with.Rebindings) AddRebinding(rebinding);
					break;
				case Expr.Marked marked:
					Visit(marked.Operand);
					VisitValue(marked.Value);
					break;
			}
		}

		void VisitValue(Expr value)
		{
			var outer = inValue;

			inValue = true;
			Visit(value);
			inValue = outer;
		}

		void AddCount(string? name, Location within)
		{
			if (name is null)
				return;

			var token = tokens.FirstOrDefault(candidate =>
				candidate.Kind == TokenKind.Identifier &&
				candidate.Value == name &&
				candidate.Position >= within.Position &&
				candidate.Position < within.End &&
				!positions.Contains(candidate.Position));

			if (token.Length > 0)
				AddReference(name, new Location(token.Position, token.Length));
		}
	}

	/// <summary>Every rule: by name, the first of each, and by where it is declared, all of them.</summary>
	/// <remarks>
	/// By position because a grammar and what it includes may each declare one name; a use
	/// the binder resolved is told about the rule it resolved to, and only a name the binder
	/// did not see falls back on the first.
	/// </remarks>
	static (Dictionary<string, RuleInfo> ByName, Dictionary<int, RuleInfo> ByPosition) RuleDefinitions(
		string text,
		IReadOnlyList<Decl> declarations,
		IReadOnlyList<Token> tokens)
	{
		var result     = new Dictionary<string, RuleInfo>(StringComparer.Ordinal);
		var byPosition = new Dictionary<int, RuleInfo>();

		Collect(declarations);

		foreach (var rule in byPosition.Values)
			rule.ExpandedDefinition = Expand(rule, result);

		return (result, byPosition);

		void Collect(IReadOnlyList<Decl> items)
		{
			foreach (var declaration in items)
				switch (declaration)
				{
					case Decl.Rule rule:
						var end = EndOfTokens(tokens, rule.At) ?? rule.At.Position;
						var length = Math.Min(end - rule.At.Position, text.Length - rule.At.Position);

						if (length > 0 && !byPosition.ContainsKey(rule.At.Position))
						{
							var info = new RuleInfo(
								rule.Name,
								text.Substring(rule.At.Position, length).TrimEnd(),
								rule.At.Position,
								References(rule.Body),
								rule.Params.Count);

							byPosition.Add(rule.At.Position, info);

							if (!result.ContainsKey(rule.Name))
								result.Add(rule.Name, info);
						}

						break;
					case Decl.Namespace @namespace:
						Collect(@namespace.Decls);
						break;
				}
		}
	}

	/// <summary>The most rules the quick info of one rule writes out beneath it.</summary>
	/// <remarks>
	/// Every rule's quick info is worked out with the document, so what it costs is paid for
	/// every rule at once: a rule that reaches a thousand others below it is a thousand
	/// definitions, and a grammar that is a chain of a thousand rules is half a million. Past
	/// this many the rest are left out, and a line says so.
	/// </remarks>
	const int ExpandedRules = 256;

	/// <summary>A rule's definition, and the definitions of the rules it reaches, depth first.</summary>
	/// <remarks>
	/// Depth first with a stack of its own, the frames being the rules on the path down and how
	/// far through each one's references the walk has got: a chain of references is as long as
	/// the grammar makes it, and a C# frame per rule of it put the limit on the thread.
	/// </remarks>
	static string Expand(RuleInfo start, IReadOnlyDictionary<string, RuleInfo> rules)
	{
		var text    = new StringBuilder(start.Definition);
		var emitted = new HashSet<string>(StringComparer.Ordinal) { start.Name };
		var stack   = new HashSet<string>(StringComparer.Ordinal) { start.Name };
		var path    = new Stack<(RuleInfo Rule, int Next)>();
		var written = 0;

		path.Push((start, 0));

		while (path.Count > 0)
		{
			var (rule, next) = path.Pop();

			if (next == rule.References.Count)
			{
				stack.Remove(rule.Name);

				continue;
			}

			path.Push((rule, next + 1));

			var reference = rule.References[next];

			if (!rules.TryGetValue(reference, out var dependency))
				continue;

			if (stack.Contains(reference))
			{
				text.Append("\n\nRecursive reference: ").Append(reference);
				continue;
			}

			if (!emitted.Add(reference))
				continue;

			if (++written > ExpandedRules)
			{
				text.Append("\n\nReferenced rules past these ").Append(ExpandedRules).Append(" are not shown.");
				break;
			}

			text.Append("\n\nReferenced rule:\n").Append(dependency.Definition);
			stack.Add(reference);
			path.Push((dependency, 0));
		}

		return text.ToString();
	}

	static IReadOnlyList<string> References(Expr expression)
	{
		var result = new List<string>();

		Visit(expression);

		return result;

		void Add(Expr.Reference reference)
		{
			if (!reference.IsHost && !result.Contains(reference.Name))
				result.Add(reference.Name);
		}

		void AddName(string name)
		{
			if (!result.Contains(name))
				result.Add(name);
		}

		void Visit(Expr item)
		{
			switch (item)
			{
				case Expr.Switch selected:
					Visit(selected.Value);
					foreach (var branch in selected.Cases) Visit(branch.Body);
					break;
				case Expr.Choice choice:
					foreach (var alternative in choice.Alternatives) Visit(alternative);
					break;
				case Expr.Sequence sequence:
					foreach (var operand in sequence.Operands) Visit(operand);
					break;
				case Expr.Glued glued:
					foreach (var operand in glued.Operands) Visit(operand);
					break;
				case Expr.Construct construct:
					Visit(construct.Pattern);
					Visit(construct.Value);
					break;
				case Expr.Bound bound:
					Visit(bound.Body);
					break;
				case Expr.Recovering recovering:
					Visit(recovering.Body);
					Visit(recovering.Sync);
					if (recovering.Factory is not null) Visit(recovering.Factory);
					break;
				case Expr.Guard guard:
					Visit(guard.Value);
					break;
				case Expr.Condition condition:
					foreach (var operand in Test.Operands(condition.Test)) Visit(operand);
					break;
				case Expr.Capture capture:
					Visit(capture.Operand);
					break;
				case Expr.Bind bind:
					Visit(bind.Operand);
					break;
				case Expr.Group group:
					Visit(group.Body);
					break;
				case Expr.Atomic atomic:
					Visit(atomic.Body);
					break;
				case Expr.Lookahead lookahead:
					Visit(lookahead.Operand);
					break;
				case Expr.ElementSet set:
					foreach (var element in set.Items)
						if (element is Elem.Ref reference) Add(reference.Reference);
					break;
				case Expr.Reference reference:
					Add(reference);
					break;
				case Expr.Call call:
					Add(call.Target);
					foreach (var argument in call.Arguments) Visit(argument);
					break;
				case Expr.Quantified quantified:
					Visit(quantified.Operand);
					break;
				case Expr.With with:
					Visit(with.Operand);
					foreach (var rebinding in with.Rebindings)
					{
						AddName(rebinding.Left);
						AddName(rebinding.Right);
					}
					break;
				case Expr.Marked marked:
					Visit(marked.Operand);
					Visit(marked.Value);
					break;
			}
		}
	}

	sealed class RuleInfo(
		string name,
		string definition,
		int position,
		IReadOnlyList<string> references,
		int parameterCount)
	{
		public string Name { get; } = name;
		public string Definition { get; } = definition;
		public int Position { get; } = position;
		public IReadOnlyList<string> References { get; } = references;
		public string ExpandedDefinition { get; set; } = definition;
		public string Signature { get; } = SignatureOf(definition);
		public int ParameterCount { get; } = parameterCount;

		static string SignatureOf(string text)
		{
			var equals = text.IndexOf('=');

			return equals < 0 ? text : text.Substring(0, equals).TrimEnd();
		}
	}

	/// <summary>
	/// Lays the spans the C# classifier made over the grammar's own: a span the C# overlaps is
	/// dropped, and so is a C# span that a later one overlaps, which is what removing every span
	/// a C# span overlaps before adding it leaves, in the same order.
	/// </summary>
	/// <remarks>
	/// Two spans overlap when each starts before the other ends. Not by removing what each C#
	/// span overlaps from the whole list in turn: a grammar with many actions has tens of
	/// thousands of both, and that pass alone took seconds on the T-SQL grammar. Here the C#
	/// spans are put in the order they start, and a span is overlapped when one of those that
	/// start before it ends reaches past its start. Internal for the test that holds it to that
	/// removal.
	/// </remarks>
	internal static void Overlay(List<GramClassifiedSpan> classifications, IReadOnlyList<GramClassifiedSpan> csharp)
	{
		if (csharp.Count == 0)
			return;

		var order  = new int[csharp.Count];
		var starts = new int[csharp.Count];

		for (var index = 0; index < order.Length; index++)
			order[index] = index;

		Array.Sort(order, (left, right) =>
		{
			var byPosition = csharp[left].Position.CompareTo(csharp[right].Position);
			return byPosition != 0 ? byPosition : left.CompareTo(right);
		});

		// The furthest end among the first so many C# spans in that order.
		var reach = new int[csharp.Count];
		var rank  = new int[csharp.Count];

		for (var index = 0; index < order.Length; index++)
		{
			var span = csharp[order[index]];

			starts[index]      = span.Position;
			reach[index]       = Math.Max(index > 0 ? reach[index - 1] : int.MinValue, span.Position + span.Length);
			rank[order[index]] = index;
		}

		classifications.RemoveAll(span =>
		{
			var before = StartingBefore(span.Position + span.Length);
			return before > 0 && reach[before - 1] > span.Position;
		});

		// A C# span is only overlapped by those after it, so they are walked from the last, and
		// the end of each is kept, by its place in the start order, in a tree of prefix maxima.
		var later    = new int[csharp.Count + 1];
		var survives = new bool[csharp.Count];

		for (var index = 0; index < later.Length; index++)
			later[index] = int.MinValue;

		for (var index = csharp.Count - 1; index >= 0; index--)
		{
			var span     = csharp[index];
			var furthest = int.MinValue;

			for (var node = StartingBefore(span.Position + span.Length); node > 0; node -= node & -node)
				furthest = Math.Max(furthest, later[node]);

			survives[index] = furthest <= span.Position;

			for (var node = rank[index] + 1; node < later.Length; node += node & -node)
				later[node] = Math.Max(later[node], span.Position + span.Length);
		}

		for (var index = 0; index < csharp.Count; index++)
			if (survives[index])
				classifications.Add(csharp[index]);

		// How many C# spans start before the position.
		int StartingBefore(int position)
		{
			var low  = 0;
			var high = starts.Length;

			while (low < high)
			{
				var middle = low + (high - low) / 2;
				if (starts[middle] < position)
					low = middle + 1;
				else
					high = middle;
			}

			return low;
		}
	}

	static void ClassifyComments(
		string text,
		IReadOnlyList<Token> tokens,
		List<GramClassifiedSpan> classifications)
	{
		var previous = 0;

		foreach (var token in tokens)
		{
			ClassifyComments(text, previous, token.Position, classifications);
			previous = token.Position + token.Length;
		}
	}

	static void ClassifyComments(
		string text,
		int start,
		int end,
		List<GramClassifiedSpan> classifications)
	{
		var position = start;

		while (position + 1 < end)
		{
			if (text[position] != '/')
			{
				position++;
				continue;
			}

			var comment = position;

			if (text[position + 1] == '/')
			{
				position += 2;

				while (position < end && text[position] is not ('\r' or '\n'))
					position++;
			}
			else if (text[position + 1] == '*')
			{
				position += 2;

				while (position + 1 < end && !(text[position] == '*' && text[position + 1] == '/'))
					position++;

				position = position + 1 < end ? position + 2 : end;
			}
			else
			{
				position++;
				continue;
			}

			classifications.Add(new GramClassifiedSpan(comment, position - comment, GramSyntaxKind.Comment));
		}
	}

	/// <summary>
	/// A <c>#pragma warning</c> line (docs/syntax.md §1.1): its words a keyword, and each identifier a name
	/// whose Quick Info is what the identifier is reported for, or that it is reported for nothing (the
	/// line's GRAM4076 says so too) rather than a rule's description of a name no rule has.
	/// </summary>
	static void ClassifyPragmas(string text, IReadOnlyList<GramPragma> pragmas, List<GramClassifiedSpan> classifications)
	{
		foreach (var pragma in pragmas)
		{
			var end = pragma.Ids.Count == 0 ? pragma.At.End : pragma.Ids[0].At.Position;

			while (end > pragma.At.Position && text[end - 1] is ' ' or '\t')
				end--;

			classifications.Add(new GramClassifiedSpan(pragma.At.Position, end - pragma.At.Position, GramSyntaxKind.Keyword));

			foreach (var name in pragma.Ids)
				classifications.Add(new GramClassifiedSpan(
					name.At.Position,
					name.At.Length,
					GramSyntaxKind.Identifier,
					DiagnosticCatalog.Entries.TryGetValue(name.Id, out var entry)
						? $"{name.Id}: {entry.Title}"
						: $"{name.Id}: not an identifier this generator reports"));
		}
	}

	static bool TryClassify(Token token, HashSet<int> conditionKeywords, out GramSyntaxKind kind)
	{
		kind = token.Kind switch
		{
			TokenKind.Unknown => GramSyntaxKind.Invalid,
			TokenKind.Identifier when conditionKeywords.Contains(token.Position) => GramSyntaxKind.Keyword,
			TokenKind.Identifier when Keywords.Contains(token.Value!) => GramSyntaxKind.Keyword,
			TokenKind.Identifier => GramSyntaxKind.Identifier,
			TokenKind.BindingName or TokenKind.LengthName => GramSyntaxKind.Binding,
			TokenKind.Integer => GramSyntaxKind.Number,
			TokenKind.Character => GramSyntaxKind.Character,
			TokenKind.String => GramSyntaxKind.String,
			TokenKind.CaseInsensitiveCharacter => GramSyntaxKind.CaseInsensitiveCharacter,
			TokenKind.CaseInsensitiveString => GramSyntaxKind.CaseInsensitiveString,
			TokenKind.UnicodeCategory => GramSyntaxKind.CharacterClass,
			TokenKind.HostExpression => GramSyntaxKind.EmbeddedCode,
			TokenKind.OpenParen or TokenKind.CloseParen => GramSyntaxKind.Punctuation,
			TokenKind.OpenBracket or TokenKind.CloseBracket => GramSyntaxKind.Punctuation,
			TokenKind.OpenBrace or TokenKind.CloseBrace => GramSyntaxKind.Punctuation,
			TokenKind.Comma or TokenKind.Semicolon => GramSyntaxKind.Punctuation,
			TokenKind.At => GramSyntaxKind.Transition,
			TokenKind.Ampersand or TokenKind.Tilde or TokenKind.Bar => GramSyntaxKind.SpecialSymbol,
			TokenKind.Question or TokenKind.Star or TokenKind.Plus or TokenKind.Caret => GramSyntaxKind.SpecialSymbol,
			TokenKind.DotDot or TokenKind.Less or TokenKind.Greater => GramSyntaxKind.SpecialSymbol,
			TokenKind.PositiveLookahead or TokenKind.NegativeLookahead => GramSyntaxKind.SpecialSymbol,
			TokenKind.Colon or TokenKind.Dot => GramSyntaxKind.Punctuation,
			TokenKind.EndOfFile => default,
			_ => GramSyntaxKind.Operator,
		};

		return token.Kind != TokenKind.EndOfFile;
	}
}
