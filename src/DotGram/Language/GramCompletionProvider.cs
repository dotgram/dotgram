using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using DotGram.Grammar;

using Microsoft.CodeAnalysis.Text;

namespace DotGram.Language;

/// <summary>One completion item, as an editor lists it.</summary>
/// <param name="Label">What the list shows, and what the description is looked up by.</param>
/// <param name="Description">What the editor shows beside the selected item.</param>
/// <param name="InsertText">What is inserted; null for an item that is its label in every respect.</param>
/// <param name="Suffix">What the list shows after the label: a rule's parameters, Roslyn's inline description.</param>
/// <param name="SortText">What the list sorts by; the label where null.</param>
/// <param name="FilterText">What typing filters by; the label where null.</param>
/// <param name="FromCSharp">Whether Roslyn offered the item, for the C# around a grammar.</param>
/// <param name="IgnoreCase">Whether the item matches what is typed without regard to case: a DSL's <c>"…"i</c> literal.</param>
sealed record GramCompletionItem(
	string Label,
	string Description,
	string? InsertText = null,
	string Suffix = "",
	string? SortText = null,
	string? FilterText = null,
	bool FromCSharp = false,
	bool IgnoreCase = false)
{
	/// <summary>An item that is its label in every respect, which an editor makes with nothing but the label.</summary>
	public bool Plain => InsertText is null;
}

/// <summary>
/// What completion offers at a position of a grammar: its rules and words, the standard library after
/// <c>Std.</c>, the names a construction is handed and the captures in scope inside C#, and a DSL's
/// expected literals; the rest of the C# is Roslyn's, asked through the editor.
/// </summary>
/// <remarks>One per document kind: a standalone <c>.gram</c> file, and grammars embedded in a C# file.</remarks>
abstract class GramCompletionProvider
{
	/// <summary>Where completion at the position would replace text, or null where it offers nothing.</summary>
	public TextSpan? Start(string text, int position)
	{
		return Start(text.Length, index => text[index], position);
	}

	/// <summary>
	/// Where completion at the position would replace text, read character by character: asked on
	/// every keystroke, of every C# document too, where a copy of the whole text would be most of the cost.
	/// </summary>
	public TextSpan? Start(int length, Func<int, char> at, int position)
	{
		if (!IsApplicable(position))
			return null;

		// A comment, a literal or a #pragma line of the grammar names no rule: no list there, not even on asking.
		if (NamesNothing(length, at, position))
			return null;

		return WordSpan(length, at, position);
	}

	/// <summary>
	/// Whether completion at the position is this provider's to give: an editor asks it of an open
	/// list, to know whether what is typed there is for this provider to judge.
	/// </summary>
	public bool Participates(int position)
	{
		return IsApplicable(position);
	}

	/// <summary>Whether the position is in a comment, a literal or a <c>#pragma</c> line of the grammar it stands in.</summary>
	protected abstract bool NamesNothing(int length, Func<int, char> at, int position);

	/// <summary>
	/// The characters other than a name's whose typing opens completion: the dot after which
	/// <c>Std.</c> lists the standard library and C# lists members.
	/// </summary>
	public static IReadOnlyList<string> TriggerCharacters { get; } = ["."];

	/// <summary>
	/// Whether typing a character opens completion, before <see cref="Start(int, Func{int, char}, int)"/>
	/// is asked where: a trigger character does, and a name's character does where it begins or continues
	/// a name. Whitespace, a line break, a tab and any other punctuation do not, and neither does a digit
	/// that begins a number: completion that opened there would take the next Tab or Enter for itself.
	/// </summary>
	/// <param name="length">The document's length.</param>
	/// <param name="at">The document's character at an index.</param>
	/// <param name="position">The caret, just after the typed character.</param>
	/// <param name="typed">The character typed.</param>
	public static bool OpensOnTyping(int length, Func<int, char> at, int position, char typed)
	{
		foreach (var trigger in TriggerCharacters)
			if (trigger.Length == 1 && trigger[0] == typed)
				return true;

		return IsNameCharacter(typed) && InName(length, at, position);
	}

	/// <summary>
	/// Whether deleting a character opens completion: only where the caret is left inside a name, so
	/// that the list narrowed by what remains of it comes back; never at whitespace or punctuation.
	/// </summary>
	/// <param name="length">The document's length.</param>
	/// <param name="at">The document's character at an index.</param>
	/// <param name="position">The caret, after the deletion.</param>
	public static bool OpensOnDeletion(int length, Func<int, char> at, int position)
	{
		return InName(length, at, position);
	}

	/// <summary>
	/// Whether a character typed while completion is open keeps it open: a name's character, which
	/// narrows the list. Anything else ends the name being completed, and closes the list without
	/// committing its item: a list kept open past a space would take the next Tab for its item and
	/// replace all that was typed since it opened.
	/// </summary>
	/// <param name="typed">The character typed.</param>
	public static bool KeepsOpenOnTyping(char typed)
	{
		return IsNameCharacter(typed);
	}

	/// <summary>Whether the position touches a name: a run of a name's characters that a digit does not begin.</summary>
	static bool InName(int length, Func<int, char> at, int position)
	{
		var word = WordSpan(length, at, position);

		return word.Length > 0 && !char.IsDigit(at(word.Start));
	}

	/// <summary>The items at a position.</summary>
	/// <param name="text">The document.</param>
	/// <param name="position">Where completion was asked for.</param>
	/// <param name="applicable">What <see cref="Start"/> answered.</param>
	/// <param name="csharp">Roslyn's items for a C# expression prefix; null where there is no Roslyn to ask.</param>
	/// <param name="cancellationToken">Cancels the request.</param>
	public async Task<IReadOnlyList<GramCompletionItem>> ItemsAsync(
		string text,
		int position,
		TextSpan applicable,
		Func<string, CancellationToken, Task<IReadOnlyList<GramCompletionItem>>>? csharp,
		CancellationToken cancellationToken)
	{
		var dslItems = DslCompletions(position);
		if (dslItems.Count > 0)
			return dslItems.Select(DslCompletion).ToArray();

		var grammar = GrammarAt(text, position);

		// C# where the grammar's own lexer says so; the text before the caret only says what to ask Roslyn.
		if (GramCSharpCompletionContext.TryGetPrefix(text, position, out var prefix) &&
			(grammar is not { } lexed || GramVocabulary.InCSharp(lexed.Text, lexed.Position)))
		{
			// Roslyn may offer one name more than once, an overload or a member and a type of it; the
			// list shows it once, as Roslyn first offered it.
			IReadOnlyList<GramCompletionItem> csharpItems = csharp is null
				? []
				: (await csharp(prefix, cancellationToken).ConfigureAwait(false))
					.GroupBy(static item => item.Label, StringComparer.Ordinal)
					.Select(static group => group.First())
					.ToArray();
			var csharpNames = new HashSet<string>(csharpItems.Select(static item => item.Label), StringComparer.Ordinal);

			// What the parser supplies, and the captures and parameters in scope, are no part of
			// the C# Roslyn is asked about, so it never offers them. Which of them the C# here is
			// handed depends on whether it is a construction's or a recovery's.
			if (grammar is not { } at || !GramVocabulary.SuppliedNamesApply(text, position, prefix))
				return csharpItems;

			var action = GramVocabulary.ActionAt(at.Text, at.Position, out _);
			var local  = action is GramAction.Construction or GramAction.Guard
				? Definitions(text, position, captures: true)
					.Where(static pair => pair.Value.IsLocal)
					.Select(static pair => (pair.Key, pair.Value.Description))
				: [];
			var extra = GramVocabulary.SuppliedAt(at.Text, at.Position)
				.Select(static name => (Key: name, Description: GramVocabulary.Supplied(name)!))
				.Concat(local)
				.Where(pair => !csharpNames.Contains(pair.Key))
				.GroupBy(static pair => pair.Key, StringComparer.Ordinal)
				.Select(static group => group.Last())
				.ToArray();

			return [.. csharpItems, .. extra.Select(static pair => new GramCompletionItem(pair.Key, pair.Description))];
		}

		// `Std.` in the grammar itself; in C# above, `Std` is whatever C# says it is.
		if (grammar is { } qualified && GrammarPosition.InGrammarText(grammar) && GramVocabulary.IsStandardQualifier(
			qualified.Text, qualified.Position - (position - applicable.Start)))
			return StandardCompletions();

		// A capture is a value and is offered where one goes, after a `=>` or a `when` written without `@`.
		// Where a recognizer goes its name is the rule's, as the binder reads it, and a capture of that
		// name does not hide the rule's entry.
		var values = grammar is { } place && (
			GramVocabulary.ActionAt(place.Text, place.Position, out _) is GramAction.Construction or GramAction.Guard ||
			AfterValueWord(place.Text, place.Position - (position - applicable.Start)));
		var definitions = Definitions(text, position, captures: values);
		var words = grammar is { } arguments && GramVocabulary.InCallArguments(arguments.Text, arguments.Position)
			? GramVocabulary.CompletionWords.Concat(GramVocabulary.SuppliedAt(arguments.Text, arguments.Position))
			: GramVocabulary.CompletionWords;
		var names = definitions.Keys.Concat(words).Distinct(StringComparer.Ordinal).OrderBy(static name => name);
		var items = new List<GramCompletionItem>();

		foreach (var name in names)
		{
			var definition  = definitions.TryGetValue(name, out var found) ? found : default;
			var description = definition.Description is not null
				? definition.Description
				: GramVocabulary.DescribeWord(name);

			items.Add(definition.Signature is null
				? new GramCompletionItem(name, description)
				: new GramCompletionItem(
					name,
					description,
					definition.ParameterCount > 0 ? name + "(" : name,
					definition.Signature.Substring(name.Length),
					name,
					name));
		}

		return items;
	}

	static IReadOnlyList<GramCompletionItem> StandardCompletions()
	{
		var items = new List<GramCompletionItem>();

		foreach (var rule in GramVocabulary.StandardRules.Values.OrderBy(static rule => rule.Name, StringComparer.Ordinal))
		{
			var signature = rule.Signature.Substring(GramLibraryPrefix.Length + rule.Name.Length);

			items.Add(new GramCompletionItem(
				rule.Name,
				rule.Description,
				rule.ParameterCount > 0 ? rule.Name + "(" : rule.Name,
				signature,
				rule.Name,
				rule.Name));
		}

		return items;
	}

	static string GramLibraryPrefix { get; } = StandardLibrary.Name + ".";

	/// <summary>The grammar the position stands in, and the position's place in it; null outside a grammar.</summary>
	protected abstract (string Text, int Position)? GrammarAt(string text, int position);

	protected abstract bool IsApplicable(int position);

	/// <summary>The rules, and the parameters and captures in scope, by name.</summary>
	/// <param name="captures">Whether the rule's captures are among them: only where a value goes.</param>
	protected abstract IReadOnlyDictionary<string, RuleCompletion> Definitions(string text, int position, bool captures);

	/// <summary>
	/// Whether what stands before <paramref name="start"/> is a <c>=&gt;</c> or a <c>when</c>: a value
	/// begun there, which the grammar cannot be read as yet while nothing of it is typed.
	/// </summary>
	static bool AfterValueWord(string grammar, int start)
	{
		var end = Math.Min(start, grammar.Length);

		while (end > 0 && char.IsWhiteSpace(grammar[end - 1]))
			end--;

		if (end >= 2 && grammar[end - 2] == '=' && grammar[end - 1] == '>')
			return true;

		return end >= 4 && string.CompareOrdinal(grammar, end - 4, "when", 0, 4) == 0 &&
			(end == 4 || !IsNameCharacter(grammar[end - 5]));
	}

	protected virtual IReadOnlyList<DslLiteralCompletion> DslCompletions(int position)
	{
		return [];
	}

	static GramCompletionItem DslCompletion(DslLiteralCompletion suggestion)
	{
		return new GramCompletionItem(
			suggestion.Insertion,
			$"DotGram expected literal: {suggestion.Display}",
			suggestion.Insertion,
			"",
			suggestion.Insertion,
			suggestion.Insertion,
			IgnoreCase: suggestion.IgnoreCase);
	}

	protected readonly struct RuleCompletion(string description, string signature, int parameterCount, bool isLocal = false)
	{
		public string Description { get; } = description;
		public string Signature { get; } = signature;
		public int ParameterCount { get; } = parameterCount;

		/// <summary>A capture or a parameter, which C# inside the rule may name, rather than a rule.</summary>
		public bool IsLocal { get; } = isLocal;
	}

	protected static RuleCompletion LocalCompletion(string name, GramSymbolKind kind)
	{
		return new(
			kind == GramSymbolKind.Parameter
				? $"{name}: DotGram rule parameter"
				: $"{name}: DotGram capture",
			name,
			0,
			isLocal: true);
	}

	static TextSpan WordSpan(int length, Func<int, char> at, int position)
	{
		var start = position;
		var end   = position;

		while (start > 0 && IsNameCharacter(at(start - 1))) start--;
		while (end < length && IsNameCharacter(at(end))) end++;

		return new TextSpan(start, end - start);
	}

	static bool IsNameCharacter(char character)
	{
		return char.IsLetterOrDigit(character) || character == '_';
	}
}

/// <summary>Completion in a standalone <c>.gram</c> document.</summary>
sealed class StandaloneGramCompletionProvider(GramDocument document) : GramCompletionProvider
{
	protected override bool IsApplicable(int position)
	{
		return true;
	}

	/// <summary>
	/// Read from the current text, from a place found in it; where the text cannot tell, from where the
	/// last analysis says a line starts outside every comment and literal.
	/// </summary>
	protected override bool NamesNothing(int length, Func<int, char> at, int position)
	{
		return GramVocabulary.InCommentOrLiteral(
			length,
			at,
			position,
			GramVocabulary.ReadFrom(length, at, position, (lineStart, opener) => Classified(length, at, lineStart, opener))) ||
			GramVocabulary.OnPragmaLine(length, at, position);
	}

	/// <summary>
	/// Where the analysis says reading may start for a line: the last token it classified before the
	/// line, at its start where it runs on into the line (a block comment whose <c>/*</c> is still
	/// there, a C# string over lines) and after its end where it does not; the start of the text where
	/// there is none, or the comment's <c>/*</c> is gone. The classifications are in the order of the
	/// text, so the token is found by a binary search.
	/// </summary>
	/// <remarks>
	/// A <c>/*</c> before that place which no classified span covers — no comment, literal or C# string
	/// — is one the analysis has not seen, typed since: it is read from, as opening a comment, so that
	/// what the analysis does not know keeps the list closed rather than open.
	/// </remarks>
	int Classified(int length, Func<int, char> at, int lineStart, int opener)
	{
		var classifications = document.Classifications;
		var last            = LastBefore(lineStart);

		if (last < 0)
			return 0;

		var place = Anchor(length, at, classifications[last], lineStart);

		if (opener >= 0 && opener < place)
		{
			var covering = LastBefore(opener + 1);

			if (covering < 0 || opener >= classifications[covering].Position + classifications[covering].Length)
				return opener;
		}

		return place;
	}

	/// <summary>The index of the last classified span that starts before the position; -1 where none does.</summary>
	int LastBefore(int position)
	{
		var classifications = document.Classifications;
		var low             = 0;
		var high            = classifications.Count - 1;
		var last            = -1;

		while (low <= high)
		{
			var middle = low + (high - low) / 2;

			if (classifications[middle].Position < position)
			{
				last = middle;
				low  = middle + 1;
			}
			else
			{
				high = middle - 1;
			}
		}

		return last;
	}

	/// <summary>Where reading may start for a line, given the last span classified before it.</summary>
	static int Anchor(int length, Func<int, char> at, GramClassifiedSpan token, int lineStart)
	{
		var end = token.Position + token.Length;

		if (end <= lineStart)
			return end;

		if (token.Kind != GramSyntaxKind.Comment)
			return token.Position;

		return token.Position + 1 < length && at(token.Position) == '/' && at(token.Position + 1) == '*'
			? token.Position
			: 0;
	}

	protected override (string Text, int Position)? GrammarAt(string text, int position)
	{
		return GrammarPosition.Standalone(text, position);
	}

	protected override IReadOnlyDictionary<string, RuleCompletion> Definitions(string text, int position, bool captures)
	{
		var definitions = document.Classifications
			.Where(static item => item.SymbolKind == GramSymbolKind.Rule &&
				item.DefinitionPosition == item.Position && item.QuickInfo is not null)
			.GroupBy(item => text.Substring(item.Position, item.Length), StringComparer.Ordinal)
			.ToDictionary(
				group => group.Key,
				group => new RuleCompletion(
					group.First().QuickInfo!,
					group.First().RuleSignature!,
					group.First().RuleParameterCount),
				StringComparer.Ordinal);

		foreach (var symbol in document.Symbols
			.Where(symbol => symbol.Kind != GramSymbolKind.Rule &&
				(captures || symbol.Kind != GramSymbolKind.Capture) &&
				symbol.IsDefinition &&
				// The end too: the caret just after a rule's last name, as it types its construction.
				symbol.ScopeStart <= position && position <= symbol.ScopeEnd)
			.GroupBy(symbol => symbol.Name, StringComparer.Ordinal))
		{
			var local = symbol.OrderBy(static item => item.Kind).First();
			definitions[local.Name] = LocalCompletion(local.Name, local.Kind);
		}

		return definitions;
	}
}

/// <summary>Completion in the grammars and DSL literals of a C# document.</summary>
sealed class EmbeddedGramCompletionProvider(EmbeddedGrammarView view) : GramCompletionProvider
{
	protected override bool IsApplicable(int position)
	{
		return view.Current && view.Classifications.Any(item => item.GrammarSpan.Contains(position)) ||
			view.TryGetDslCompletions(position, out var expected) &&
			LiteralCompletions(expected).Count > 0;
	}

	protected override (string Text, int Position)? GrammarAt(string text, int position)
	{
		return view.Current
			? GrammarPosition.Embedded(text, position, view.Classifications)
			: null;
	}

	/// <summary>
	/// Read in the grammar's own text, the C# string it stands in decoded, from its start: a block
	/// comment over lines is seen whatever the analysis knows. Only that string is copied.
	/// </summary>
	protected override bool NamesNothing(int length, Func<int, char> at, int position)
	{
		return view.Current &&
			GrammarPosition.Embedded(at, position, view.Classifications) is { } grammar &&
			(GramVocabulary.InCommentOrLiteral(grammar.Text.Length, index => grammar.Text[index], grammar.Position) ||
				GramVocabulary.OnPragmaLine(grammar.Text.Length, index => grammar.Text[index], grammar.Position));
	}

	protected override IReadOnlyList<DslLiteralCompletion> DslCompletions(int position)
	{
		return view.TryGetDslCompletions(position, out var expected)
			? LiteralCompletions(expected)
			: [];
	}

	static IReadOnlyList<DslLiteralCompletion> LiteralCompletions(IReadOnlyList<string> expected)
	{
		return expected
		.SelectMany(DslLiteralCompletionParser.ParseAll)
		.Distinct()
		.ToArray();
	}

	protected override IReadOnlyDictionary<string, RuleCompletion> Definitions(string text, int position, bool captures)
	{
		if (!view.Current)
			return new Dictionary<string, RuleCompletion>();

		var definitions = view.Classifications
			.Where(item =>
				item.GrammarSpan.Contains(position) &&
				item.SymbolKind == GramSymbolKind.Rule &&
				item.DefinitionSpan == item.Span &&
				item.QuickInfo is not null)
			.GroupBy(item => text.Substring(item.Span.Start, item.Span.Length), StringComparer.Ordinal)
			.ToDictionary(
				group => group.Key,
				group => new RuleCompletion(
					group.First().QuickInfo!,
					group.First().RuleSignature!,
					group.First().RuleParameterCount),
				StringComparer.Ordinal);

		foreach (var symbol in view.Symbols
			.Where(symbol => symbol.Kind != GramSymbolKind.Rule &&
				(captures || symbol.Kind != GramSymbolKind.Capture) &&
				symbol.IsDefinition &&
				symbol.GrammarSpan.Contains(position) &&
				symbol.ScopeSpan.Start <= position && position <= symbol.ScopeSpan.End)
			.GroupBy(symbol => symbol.Name, StringComparer.Ordinal))
		{
			var local = symbol.OrderBy(static item => item.Kind).First();
			definitions[local.Name] = LocalCompletion(local.Name, local.Kind);
		}

		return definitions;
	}
}

internal readonly record struct DslLiteralCompletion(string Display, string Insertion, bool IgnoreCase = false);

internal static class DslLiteralCompletionParser
{
	public static IReadOnlyList<DslLiteralCompletion> ParseAll(string expected)
	{
		if (Parse(expected) is { } literal)
			return [literal];
		if (expected.Length < 2 || expected[0] != '[' || expected[expected.Length - 1] != ']')
			return [];

		var parts = expected.Substring(1, expected.Length - 2).Split(
			new[] { " | " },
			StringSplitOptions.None);
		var result = parts.Select(Parse).ToArray();
		return result.All(static item => item is not null)
			? result.Select(static item => item!.Value).ToArray()
			: [];
	}

	public static DslLiteralCompletion? Parse(string expected)
	{
		var ignoreCase = expected.EndsWith("i", StringComparison.Ordinal);
		var literal    = ignoreCase
			? expected.Substring(0, expected.Length - 1)
			: expected;
		if (literal.Length >= 2 && literal[0] == '"' && literal[literal.Length - 1] == '"')
			return new DslLiteralCompletion(expected, literal.Substring(1, literal.Length - 2), ignoreCase);
		if (literal.Length < 3 || literal[0] != '\'' || literal[literal.Length - 1] != '\'')
			return null;

		var body = literal.Substring(1, literal.Length - 2);
		var insertion = body switch
		{
			"\\n"  => "\n",
			"\\r"  => "\r",
			"\\t"  => "\t",
			"\\'"  => "'",
			"\\\\" => "\\",
			_ when body.Length == 1 => body,
			_ => null,
		};
		return insertion is null ? null : new DslLiteralCompletion(expected, insertion, ignoreCase);
	}
}
