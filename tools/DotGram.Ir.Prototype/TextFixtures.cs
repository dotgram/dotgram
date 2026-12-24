using DotGram;

namespace DotGram.Ir.Prototype;

/// <summary>
/// A grammar over text beyond ASCII that JSON does not read so: classes of letters of several scripts, <c>any</c>,
/// a negated class, literals that ignore case (one whose spellings differ in length in UTF-8: <c>ⱥ</c> is three
/// bytes, <c>Ⱥ</c> two), a run of literals, a look, a reference to a bound text and a count by its length.
/// </summary>
/// <remarks>
/// The classes are written as ranges, not as categories (<c>\p{L}</c>): the prototype's lowering takes no category.
/// What a reader does with a class beyond ASCII is the same either way, the decoding of the character it tests.
/// </remarks>
static class TextGrammars
{
	public const string Unicode = """
		Start : @V = k: Key & ':' & w: Word & ';' & r: Rest & eof => @(Twin.C(0, k, w, r))
		Key   : @V = t: ("ключ"i | "€uro" | "ⱥⱦ"i)               => @(Twin.C(1, t))
		Word  : @V = t: ['a'..'z' | 'A'..'Z' | '0'..'9' | 'À'..'ɏ' | 'Ͱ'..'Ͽ' | 'Ѐ'..'ӿ' | 'Ⱡ'..'Ɀ']+ => @(Twin.C(2, t))
		Rest  : @V = $q: ['A'..'Z' | 'Ä' | 'Α'..'Ω' | 'Ѐ'..'Я']+ & '=' & t: any{#q} & ?!['0'..'9'] & $q & o: Other => @(Twin.C(3, t, o))
		Other : @V = t: [^ ';' | '.']* & '.'                      => @(Twin.C(4, t))

		Exact  : @V = t: "ключ" & eof  => @(Twin.C(5, t))
		Folded : @V = t: "ключ"i & eof => @(Twin.C(6, t))
		Euro   : @V = t: "€" & eof     => @(Twin.C(7, t))
		Look   : @V = ?!('a' & any & 'z') & t: 'b' & eof => @(Twin.C(8, t))

		parse Start
		parse Exact
		parse Folded
		parse Euro
		parse Look
		""";

	/// <summary>
	/// A run of literals refused as one, the deepest agreeing where the last fails, read as the plan's readers record
	/// it: literals that share their first unit and go on in letters of two bytes. How far each agrees is in bytes.
	/// </summary>
	public const string Runs = """
		Start : @V = w: Word & eof            => @(Twin.C(0, w))
		Word  : @V
			= '(' & w: Word & ')'            => @(Twin.C(1, w))
			| t: ("выбор" | "вывод" | "вес")  => @(Twin.C(2, t))

		parse Start
		""";

	/// <summary>The same over literals that share a high half, one of them a half alone.</summary>
	public const string HalfRuns = """
		Start : @V = w: Word & eof            => @(Twin.C(0, w))
		Word  : @V
			= '(' & w: Word & ')'            => @(Twin.C(1, w))
			| t: ("😀a" | "😁b" | "\uD83Dx")  => @(Twin.C(2, t))

		parse Start
		""";

	/// <summary>
	/// A grammar over the halves of characters of four bytes, each a UTF-16 unit: a literal high half before a class of
	/// low ones, a low half alone after <c>any</c> (which takes the high one), a literal that ends in a high half, a run
	/// of emoji (😀 and 😁 share their high half), a pair in a literal that ignores case, a bound text that ends between
	/// halves read again, a count by the units of a text that holds a pair, and a slice that begins between halves.
	/// </summary>
	public const string Halves = """
		Half  : @V = h: '\uD83D' & l: ['\uDC00'..'\uDFFF'] & eof                      => @(Twin.C(0, h, l))
		Low   : @V = h: any & l: '\uDE00' & eof                                       => @(Twin.C(1, h, l))
		Ends  : @V = t: "a\uD83D" & l: any & eof                                      => @(Twin.C(2, t, l))
		Emoji : @V = t: ("😀" | "😁" | "😀x" | "a😀") & eof                            => @(Twin.C(3, t))
		Fold  : @V = t: "ж😀"i & eof                                                   => @(Twin.C(4, t))
		Same  : @V = $q: any & l: any & '=' & $q & r: any & eof                        => @(Twin.C(5, l, r))
		Count : @V = $q: ['a'..'z' | '\uD800'..'\uDFFF']+ & '=' & t: any{#q} & eof   => @(Twin.C(6, t))
		Tail  : @V = h: any & t: any* & eof                                            => @(Twin.C(7, h, t))

		parse Half
		parse Low
		parse Ends
		parse Emoji
		parse Fold
		parse Same
		parse Count
		parse Tail
		""";
}

[Gram(TextGrammars.Unicode, Carrier = GramCarrier.Immediate)] static partial class UnicodeParser;

[Gram(TextGrammars.Halves, Carrier = GramCarrier.Immediate)] static partial class HalvesParser;

[Gram(TextGrammars.Runs, Carrier = GramCarrier.Immediate)] static partial class RunsParser;

[Gram(TextGrammars.HalfRuns, Carrier = GramCarrier.Immediate)] static partial class HalfRunsParser;
