using System;

namespace DotGram.Grammar;

/// <summary>
/// How long the text of a refusal may grow, whatever the input: how many of the things wanted it
/// names, and how much of the input it quotes.
/// </summary>
/// <remarks>
/// <para>
/// A refusal's text grows with what it is built from, and both of its long parts are the input's
/// to choose. Where every keyword of a language could have stood, a refusal that names them all is
/// pages long (T-SQL ties well over a thousand); and a message that quotes what it refused quotes
/// as much as it was given, so that sixty-five thousand characters of junk come back as a message
/// of sixty-five thousand characters. Both are cut here, by one rule each, and only the text is:
/// what the refusal carries as data — the position, and in a trace build every set of things
/// wanted — stays whole.
/// </para>
/// <para>
/// The bounds sit above every message an ordinary input produces, so that none of those changes.
/// Of the lists the repository's tests, baselines and documents name, the longest short of a whole
/// vocabulary names 82 things, and the shortest vocabulary 241: a hundred lies between. The longest
/// quotation any of them makes is 48 characters, and eighty hold every name, number or date as it
/// stands.
/// </para>
/// <para>
/// One source for the generator, which writes <see cref="ListedExpectations"/> into every parser's
/// refusal and into what the editor says of an embedded language, and for every package whose own
/// messages quote its input, which compiles this file as its own (Directory.Build.targets,
/// <c>DotGramQuotesInput</c>), internal to each.
/// </para>
/// </remarks>
static class RefusalText
{
	/// <summary>
	/// How many of the things wanted a refusal names before it says how many more there were:
	/// <c>Expected '.', "::", …, … and 1114 more.</c>
	/// </summary>
	internal const int ListedExpectations = 100;

	/// <summary>
	/// How many characters of the input a refusal quotes at most, the ellipsis that ends a cut
	/// quotation included.
	/// </summary>
	internal const int QuotedCharacters = 80;

	/// <summary>
	/// <paramref name="text"/> as a refusal quotes it: as it stands where it is no longer than
	/// <see cref="QuotedCharacters"/>, and otherwise its beginning and an ellipsis, together that long.
	/// </summary>
	/// <remarks>
	/// The cut never parts a surrogate pair: a character that takes two is kept whole or left out.
	/// </remarks>
	internal static string Quoted(string text)
	{
		if (text.Length <= QuotedCharacters)
			return text;

		var kept = QuotedCharacters - 1;

		if (char.IsHighSurrogate(text[kept - 1]))
			kept--;

		return text.Substring(0, kept) + "\u2026";
	}
}
