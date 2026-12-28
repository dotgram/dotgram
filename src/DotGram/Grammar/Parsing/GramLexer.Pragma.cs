using System;
using System.Collections.Generic;

namespace DotGram.Grammar.Parsing;

/// <summary>What a <c>#pragma warning</c> line of a grammar does to the identifiers it names.</summary>
/// <remarks>
/// C#'s two. Nothing reads the action but <see cref="GramSuppressions"/>, so another one — a
/// severity raised for a region, say — is a member here, a word <see cref="GramLexer"/> takes and a
/// case there.
/// </remarks>
enum PragmaAction
{
	/// <summary>From here on, the identifiers' warnings and information are not reported.</summary>
	Disable,

	/// <summary>From here on, they are reported again at the severity the project gives them.</summary>
	Restore,
}

/// <summary>One <c>#pragma warning</c> line of a grammar (docs/syntax.md §1.1).</summary>
/// <param name="Action">What it does to the identifiers it names.</param>
/// <param name="Once">
/// Whether <c>once</c> follows <c>disable</c>: the line covers the rule after it, and nothing past
/// that rule's end.
/// </param>
/// <param name="Ids">The identifiers it names, each where it is written; none for a line about every one.</param>
/// <param name="At">The line, from its <c>#</c> to its last identifier.</param>
/// <param name="Text">
/// The text of its own the line stands in — the author's, or a grammar joined after it: what it
/// covers ends where that text does, and nothing in another text is covered by it.
/// </param>
sealed record GramPragma(PragmaAction Action, bool Once, IReadOnlyList<GramPragma.Name> Ids, Location At, Location Text)
{
	/// <summary>An identifier a line names, and where.</summary>
	public readonly record struct Name(string Id, Location At);

	public override string ToString()
	{
		var ids = new List<string>(Ids.Count);

		foreach (var name in Ids)
			ids.Add(name.Id);

		return $"#pragma warning {(Action == PragmaAction.Disable ? "disable" : "restore")}{(Once ? " once" : "")}" +
			$"{(ids.Count == 0 ? "" : " " + string.Join(", ", ids))} at {At}";
	}
}

static partial class GramLexer
{
	public const string MalformedPragma = "GRAM2030";

	const string PragmaWord = "pragma";

	/// <summary>
	/// Whether the <c>#</c> at <paramref name="position"/> opens a <c>#pragma</c> line: the word right
	/// after it, and space or the end of the line after the word.
	/// </summary>
	/// <remarks>
	/// The word alone does not decide it: <c>#pragma</c> is also how a count names the length of a text
	/// bound to <c>$pragma</c> (<c>'a'{#pragma}</c>), and a count may stand at the start of a line. A
	/// line is a directive where a word follows <c>#pragma</c> on it, which no count has: at the start of
	/// the line any word, so that a misspelt directive is told so; elsewhere <c>warning</c> alone, and
	/// <see cref="ReadPragma"/> says the directive does not begin its line. An editor asks it too, of the
	/// line being typed, so that the line is told a directive as the lexer will tell it.
	/// </remarks>
	public static bool OpensPragma(string text, int position)
	{
		var after = position + 1 + PragmaWord.Length;

		if (string.CompareOrdinal(text, position + 1, PragmaWord, 0, PragmaWord.Length) != 0 ||
			after >= text.Length || text[after] is not (' ' or '\t'))
			return false;

		var word = WordAfter(text, SkipBlanks(text, after));

		return StartsLine(text, position) ? word.Length > 0 : word == "warning";
	}

	/// <summary>Whether nothing but blanks stands between the start of the line and <paramref name="position"/>.</summary>
	static bool StartsLine(string text, int position)
	{
		var at = position - 1;

		while (at >= 0 && text[at] is ' ' or '\t')
			at--;

		return at < 0 || text[at] is '\n' or '\r';
	}

	/// <summary>
	/// Reads the <c>#pragma</c> line at <paramref name="start"/> into <paramref name="pragmas"/>, or says
	/// what is wrong with it; the position after what it read.
	/// </summary>
	/// <remarks>
	/// A comment may follow the identifiers, and is left for the lexer to read as any comment is: the
	/// reason for a suppression is written there, as it is in C#. A block comment closes on the line,
	/// and only another comment follows it. Anything else on the line is not the directive's, and the
	/// whole line is refused rather than half of it obeyed.
	/// </remarks>
	static int ReadPragma(string text, int start, List<GramPragma> pragmas, List<GramDiagnostic> diagnostics)
	{
		var end = start;

		while (end < text.Length && text[end] is not ('\n' or '\r'))
			end++;

		if (!StartsLine(text, start))
			return Malformed("A #pragma stands at the start of its line, with nothing before it");

		var at   = SkipBlanks(text, start + 1 + PragmaWord.Length);
		var word = WordAfter(text, at);

		if (word != "warning")
			return Malformed($"'#pragma {word}' is not a directive of a grammar: it takes '#pragma warning'");

		at   = SkipBlanks(text, at + word.Length);
		word = WordAfter(text, at);

		var action = word switch
		{
			"disable" => PragmaAction.Disable,
			"restore" => PragmaAction.Restore,
			_         => (PragmaAction?)null,
		};

		if (action is null)
			return Malformed(word.Length == 0
				? "'#pragma warning' says nothing: 'disable' or 'restore' follows it"
				: $"'#pragma warning {word}' is not a directive of a grammar: 'disable' or 'restore' follows 'warning'");

		at   = SkipBlanks(text, at + word.Length);
		word = WordAfter(text, at);

		var once = false;

		if (word == "once")
		{
			if (action == PragmaAction.Restore)
				return Malformed("'once' goes with 'disable' alone: a 'restore' has no rule to end after");

			once = true;
			at   = SkipBlanks(text, at + word.Length);
		}

		// As in C#, a line that names no identifier is about every one it can be.
		var ids   = new List<GramPragma.Name>();
		var comma = false;

		while (!Ends(at))
		{
			word = WordAfter(text, at);

			if (!IsIdentifier(word))
				return Malformed(ids.Count == 0
					? $"'{text.Substring(at, Math.Min(end - at, 20)).TrimEnd()}' is not an identifier: a #pragma names them as 'GRAM4052' or 'GRAM4052, GRAM5022'"
					: "A ',' in a #pragma is followed by another identifier");

			ids.Add(new GramPragma.Name(word, new Location(at, word.Length)));

			at    = SkipBlanks(text, at + word.Length);
			comma = at < end && text[at] == ',';

			if (comma)
				at = SkipBlanks(text, at + 1);
			else if (!Ends(at))
				return Malformed($"'{text.Substring(at, Math.Min(end - at, 20)).TrimEnd()}' stands after the identifiers of a #pragma, where only a comment may");
		}

		if (comma)
			return Malformed("A ',' in a #pragma is followed by another identifier");

		var tail = at;

		while (tail + 1 < end && text[tail] == '/' && text[tail + 1] == '*')
		{
			var close = text.IndexOf("*/", tail + 2, end - tail - 2, StringComparison.Ordinal);

			// The comment is still one, and is left to the lexer, so that what it holds on the lines
			// after is not read as grammar.
			if (close < 0)
			{
				Malformed("A block comment after a #pragma closes on its line");

				return tail;
			}

			tail = SkipBlanks(text, close + 2);
		}

		if (tail < end && !(tail + 1 < end && text[tail] == '/' && text[tail + 1] == '/'))
			return Malformed($"'{text.Substring(tail, Math.Min(end - tail, 20)).TrimEnd()}' stands after the comment of a #pragma, where only another comment may");

		pragmas.Add(new GramPragma(
			action.Value, once, ids, new Location(start, SkipBack(at) + 1 - start), new Location(0, text.Length)));

		return at;

		// Whether the directive's words end here: the end of the line, or a comment.
		bool Ends(int position)
		{
			return position >= end || text[position] == '/' && position + 1 < end && text[position + 1] is '/' or '*';
		}

		// The last character of the directive's words before a position.
		int SkipBack(int position)
		{
			position--;

			while (position > start && text[position] is ' ' or '\t')
				position--;

			return position;
		}

		int Malformed(string what)
		{
			var length = end - start;

			while (length > 1 && text[start + length - 1] is ' ' or '\t')
				length--;

			diagnostics.Add(new GramDiagnostic(
				MalformedPragma,
				what + ". A grammar's #pragma is '#pragma warning disable GRAMnnnn' or '#pragma warning restore GRAMnnnn', " +
				"with more identifiers after commas, and 'disable once' for the rule after it alone (docs/syntax.md §1.1).",
				start,
				length,
				GramSeverity.Error));

			return end;
		}
	}

	static int SkipBlanks(string text, int position)
	{
		while (position < text.Length && text[position] is ' ' or '\t')
			position++;

		return position;
	}

	/// <summary>The run of letters, digits and underscores at <paramref name="position"/>, empty where there is none.</summary>
	static string WordAfter(string text, int position)
	{
		var end = position;

		while (end < text.Length && (text[end] == '_' || char.IsLetterOrDigit(text[end])))
			end++;

		return text.Substring(position, end - position);
	}

	/// <summary>Whether a word is an identifier a diagnostic could have: a letter or an underscore first.</summary>
	static bool IsIdentifier(string word)
	{
		return word.Length > 0 && (word[0] == '_' || char.IsLetter(word[0]));
	}
}
