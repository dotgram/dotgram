using System;

namespace DotGram.Grammar.Emit;

/// <summary>
/// A probe of the message rules, not for shipping: which words a call of a rule with words of its own says where words
/// were said inside it (Rule1: 0 the innermost, 1 the outermost, 2 the inner only where they cover what the call
/// recorded), and whether words said beside other items are said alone (List: false) or mark the place for a list.
/// Set by the generator from the symbols DOTGRAM_PROBE_OUTER, DOTGRAM_PROBE_COVER and a symbol ending in _LIST; Tie marks a place with more than one rule's words (_TIE).
/// </summary>
internal static class MessageProbe
{
	public static int Rule1;

	public static bool List;

	public static bool Tie;
}
