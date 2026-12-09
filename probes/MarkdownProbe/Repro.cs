using DotGram;

namespace MdProbe;

// Repro: a repetition whose element is a choice between a whole run and one item.
[Gram("""
	T = { ['a'..'z']+ } | any
	B = T+ & '!'

	parse B
	""")]
public static partial class ReproPlain;

// The same through a parameterized rule, as in the emphasis bodies.
[Gram("""
	T    = { ['a'..'z']+ } | any
	P(c) = (?!c & T)+ & c

	parse P('!') as ParseB
	""")]
public static partial class ReproParam;
