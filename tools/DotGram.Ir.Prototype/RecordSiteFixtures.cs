using System;

using DotGram;

namespace DotGram.Ir.Prototype;

/// <summary>
/// A grammar for each kind of place the generator's readers record a refusal at that no other fixture
/// reaches, each with inputs it refuses there (<see cref="Cases"/>): what equality with the C# parser
/// says is said of these places too.
/// </summary>
static class SiteGrammars
{
	/// <summary>A run of literals never come back to, refused as one where the last fails: the literals still agreeing at the deepest character.</summary>
	public const string Run = """
		Start : @V = w: Word & eof            => @(Twin.C(0, w))
		Word  : @V
			= '(' & w: Word & ')'            => @(Twin.C(1, w))
			| t: ("select" | "set" | "sum")  => @(Twin.C(2, t))

		parse Start
		""";

	/// <summary>A count whose bounds are lengths read when it is reached: where the fewest is above the most, one more turn was wanted.</summary>
	public const string Short = """
		Start : @V = $q: Word & ':' & $r: Word & ':' & d: Digit{#q,#r} & eof       => @(Twin.C(0, d))
		Other : @V = $q: Word & ':' & $r: Word & ':' & d: ['0'..'9']{#q,#r} & eof  => @(Twin.C(1, d))
		Word  = ['a'..'z']+
		Digit = ['0'..'9'] & '.'

		parse Start
		parse Other
		""";

	/// <summary>A dispatched choice with one group led by a guard, and a group of two whose first begins with one.</summary>
	public const string Guarded = """
		Start : @V = v: Value & eof => @(Twin.C(0, v))
		Value      = when @(Twin.G(1, false)) & 'a' & 'b' | 'c' | 'd'
		Other : @V = v: Pick & eof  => @(Twin.C(2, v))
		Pick       = when @(Twin.G(3, false)) & 'a' & 'b' | when @(Twin.G(4, false)) & 'a' & 'c' | 'd'

		parse Start
		parse Other
		""";

	/// <summary>
	/// An optional the item in hand cannot begin: read as a repetition of at most one turn behind its door, which
	/// says nothing where it shuts, and the reading goes on with nothing.
	/// </summary>
	public const string Optional = """
		Start : @V = 'a' & o: Pair? & 'd' & eof => @(Twin.C(0, o))
		Pair  : @V
			= t: ('b' & 'c')                    => @(Twin.C(1, t))
			| '(' & p: Pair & ')'               => @(Twin.C(2, p))

		parse Start
		""";

	/// <summary>A rule that says its own refusal, refused where it read nothing.</summary>
	public const string Message = """
		Start : @V = k: Word & '=' & v: Word & eof => @(Twin.C(0, k, v))
		Word : @V on fail "Expected a word."
			= t: ['a'..'z']+        => @(Twin.C(1, t))
			| '(' & w: Word & ')'   => @(Twin.C(2, w))

		parse Start
		""";

	/// <summary>The end of the input written in place, a look the reader says as the end.</summary>
	public const string End = """
		Start : @V
			= t: Word & ?!any         => @(Twin.C(0, t))
			| '(' & s: Start & ')'    => @(Twin.C(1, s))
		Word = ['a'..'z']+

		parse Start
		""";

	/// <summary>
	/// Two places that name the same items, refused at one position: one set, said once, as the C# parser keeps one
	/// array for them and tells sets apart by reference — a set said again where it is the first, or the last
	/// that tied, is not said twice.
	/// </summary>
	public const string Shared = """
		Start : @V = t: Pick & eof => @(Twin.C(0, t))
		Pick  : @V
			= 'x' & 'q'               => @(Twin.C(1))
			| 'x' & 'r'               => @(Twin.C(2))
			| 'x' & 'r' & 's'         => @(Twin.C(3))
			| 'x' & 'q' & 't'         => @(Twin.C(4))
			| '(' & p: Pick & ')'     => @(Twin.C(5, p))

		parse Start
		""";

	/// <summary>
	/// A choice whose widest group is read by a call of a rule that says its own refusal, and the same with one that
	/// does not: refused where nothing begins either, the choice's set is said over the call's — but where the rule's
	/// own words stand there, nothing the call said goes; and where nothing stood there before the call, all of it does.
	/// </summary>
	public const string OverWords = """
		Start : @V = v: Pick & eof  => @(Twin.C(0, v))
		Pick  : @V = w: Word => @(Twin.C(1, w)) | '!' => @(Twin.C(2))
		Word  : @V on fail "Expected a word."
			= t: ['g'..'z']+         => @(Twin.C(3, t))
			| '(' & w: Word & ')'    => @(Twin.C(4, w))
		Other : @V = v: Plain & eof => @(Twin.C(5, v))
		Plain : @V = w: Bare => @(Twin.C(6, w)) | '!' => @(Twin.C(7))
		Bare  : @V
			= t: ['g'..'z']+         => @(Twin.C(8, t))
			| '(' & w: Bare & ')'    => @(Twin.C(9, w))

		parse Start
		parse Other
		""";

	/// <summary>
	/// One guard asked twice where the reading stands, with another set said between: a guard's set is said once
	/// however often it is asked.
	/// </summary>
	public const string GuardOnce = """
		Start : @V = v: S & eof => @(Twin.C(0, v))
		S  = Z1 & 'e' | Z2 & Gd & 'a' | Z3 & 'b' | Z4 & Gd & 'c' | '(' & S & ')'
		Z1 = 'a'*
		Z2 = 'a'*
		Z3 = 'a'*
		Z4 = 'a'*
		Gd = when @(Twin.G(1, false))

		parse Start
		""";

	/// <summary>
	/// Texts that ignore case: a letter of ASCII reads its two cases and no other character one of them is a
	/// case of (the long s, the Kelvin sign, the dotless i), a letter beyond ASCII its own partners (not the
	/// micro sign for a mu), and what is no letter itself alone; and a choice of such texts, refused as one.
	/// </summary>
	public const string Folded = """
		Start : @V = w: Word & u: Unit & eof     => @(Twin.C(0, w, u))
		Word       = "sk-1"i & 'i'i & 'μ'i
		Unit  : @V = t: ("kb"i | "kib"i | "km"i) => @(Twin.C(1, t))

		parse Start
		""";

	/// <summary>Repetitions with doors, below their fewest turns and past them.</summary>
	public const string Door = """
		Start : @V = p: Pair+ & ';' & l: Letter{2,} & '!' & x: ('x' & 'y'){2,3} & eof => @(Twin.C(0, p, l, x))
		Pair   : @V = t: ('a' & 'b') => @(Twin.C(1, t))
		Letter : @W = t: ['a'..'z']  => @(Twin.D(2, t))

		parse Start
		""";
}

/// <summary>
/// Grammars whose refusal ties more sets at one place than the C# parser keeps, so that it cuts the list
/// (<c>TieCap_DotGram</c>, 16,384, and the mark <c>Truncated_DotGram</c>): eight runs that give back, so that
/// every way of splitting the input reaches its end, and after them sets that take turns there.
/// </summary>
static class CapGrammars
{
	const string Runs = "X = 'b'* & 'b'* & 'b'* & 'b'* & 'b'* & 'b'* & 'b'* & 'b'*\n";

	/// <summary>Two optional calls and a terminal take turns, which a check against the last tie does not drop.</summary>
	public const string TakingTurns = "T = X & C? & E? & 'd'\nC = 'c' & 'x'\nE = 'e' & 'y'\n" + Runs + "parse T\n";

	/// <summary>The same, ending in a choice whose widest group begins with a call: the choice's set said over the call's at every way.</summary>
	public const string CalledOver =
		"T = X & C? & E? & (W | '!')\nW : @int = t: ['g'..'z']+ => @(1)\nC = 'c' & 'x'\nE = 'e' & 'y'\n" + Runs + "parse T\n";

	/// <summary>
	/// The calls that take turns, then two guards that say no and a terminal: a guard's set is said once, below the cap,
	/// and at the cap gives its place up to one that names something.
	/// </summary>
	public const string Guarded = "T = X & C? & E? & (when @(false) | when @(1 == 2) | 'd')\nC = 'c' & 'x'\nE = 'e' & 'y'\n" + Runs + "parse T\n";
}

[Gram(CapGrammars.TakingTurns)] static partial class TakingTurnsParser;
[Gram(CapGrammars.CalledOver)]  static partial class CalledOverParser;
[Gram(CapGrammars.Guarded)]     static partial class GuardedCapParser;

[Gram(SiteGrammars.Run, Carrier = GramCarrier.Immediate)]      static partial class RunSiteParser;
[Gram(SiteGrammars.Short, Carrier = GramCarrier.Immediate)]    static partial class ShortSiteParser;
[Gram(SiteGrammars.Guarded, Carrier = GramCarrier.Immediate)]  static partial class GuardedSiteParser;
[Gram(SiteGrammars.Optional, Carrier = GramCarrier.Immediate)] static partial class OptionalSiteParser;
[Gram(SiteGrammars.Message, Carrier = GramCarrier.Immediate)]  static partial class MessageSiteParser;
[Gram(SiteGrammars.End, Carrier = GramCarrier.Immediate)]      static partial class EndSiteParser;
[Gram(SiteGrammars.Shared, Carrier = GramCarrier.Immediate)]   static partial class SharedSetsParser;
[Gram(SiteGrammars.OverWords, Carrier = GramCarrier.Immediate)] static partial class OverWordsParser;
[Gram(SiteGrammars.GuardOnce, Carrier = GramCarrier.Immediate)] static partial class GuardOnceParser;
[Gram(SiteGrammars.Door, Carrier = GramCarrier.Immediate)]     static partial class DoorSiteParser;
[Gram(SiteGrammars.Folded, Carrier = GramCarrier.Immediate)]   static partial class FoldedSiteParser;
