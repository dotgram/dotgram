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

		parse Start
		parse Exact
		parse Folded
		parse Euro
		""";
}

[Gram(TextGrammars.Unicode, Carrier = GramCarrier.Immediate)] static partial class UnicodeParser;
