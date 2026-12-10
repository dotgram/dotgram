using DotGram;

namespace Bench;

// ── Brackets, one kind ──────────────────────────────────────────────────────

[Gram("""
	trivia = none
	E = '(' & E & ')' | 'x'
	parse E as ParseE
	""")]
static partial class Br
{
	public static int Hops;

	static partial void OnHandingOff(ref object? state)
	{
		Hops++;
	}

	static partial void OnTakingOver(ref object? state)
	{
	}
}

[Gram("""
	trivia = none
	E : @int = '(' & e: E & ')' => @(e + 1) | 'x' => @(0)
	parse E as ParseE
	""")]
static partial class BrV
{
	public static int Hops;

	static partial void OnHandingOff(ref object? state)
	{
		Hops++;
	}

	static partial void OnTakingOver(ref object? state)
	{
	}
}

// The bracket rule as an island: the same language read by a counter (Island.Balanced).
[Gram("""
	trivia = none
	E = @Island.Balanced
	parse E as ParseE
	""")]
static partial class BrIsland
{
}

// Std.Nested as a whole publication: over characters the reader reads the library's body, recursively.
[Gram("""
	trivia = none
	S = Std.Nested("(", ")")
	parse S as ParseS
	""")]
static partial class Nest
{
	public static int Hops;

	static partial void OnHandingOff(ref object? state)
	{
		Hops++;
	}

	static partial void OnTakingOver(ref object? state)
	{
	}
}

[Gram("""
	trivia = none
	S = @Island.Nested
	parse S as ParseS
	""")]
static partial class NestIsland
{
}

// ── Brackets, three kinds, regular content (an unobserved JSON skeleton) ───

[Gram("""
	trivia = none
	V = '[' & (V & (',' & V)*)? & ']' | '{' & (V & (',' & V)*)? & '}' | 'x'
	parse V as ParseV
	""")]
static partial class Kinds
{
	public static int Hops;

	static partial void OnHandingOff(ref object? state)
	{
		Hops++;
	}

	static partial void OnTakingOver(ref object? state)
	{
	}
}

[Gram("""
	trivia = none
	V = @Island.Kinds
	parse V as ParseV
	""")]
static partial class KindsIsland
{
}

// The same skeleton, observed: every value counts the leaves under it.
[Gram("""
	trivia = none
	V : @int
		= '[' & (first: V & rest: Next*)? & ']' => @(Bench.Island.Sum(first, rest))
		| '{' & (first: V & rest: Next*)? & '}' => @(Bench.Island.Sum(first, rest))
		| 'x' => @(1)
	Next : @int = ',' & v: V => @(v)
	parse V as ParseV
	""")]
static partial class KindsV
{
	public static int Hops;

	static partial void OnHandingOff(ref object? state)
	{
		Hops++;
	}

	static partial void OnTakingOver(ref object? state)
	{
	}
}

// ── Door #9 over characters: a shared prefix holding the recursion ──────────

[Gram("""
	trivia = none
	P = '(' & P & ')' & 'x' | '(' & P & ')' | 'y'
	parse P as ParseP
	""")]
static partial class Door9
{
}

[Gram("""
	trivia = none
	P = @Island.Door9
	parse P as ParseP
	""")]
static partial class Door9Island
{
}

// ── Right recursion against the loop ────────────────────────────────────────

[Gram("""
	trivia = none
	L = 'x' & (',' & L)?
	parse L as ParseL
	""")]
static partial class RightRec
{
	public static int Hops;

	static partial void OnHandingOff(ref object? state)
	{
		Hops++;
	}

	static partial void OnTakingOver(ref object? state)
	{
	}
}

[Gram("""
	trivia = none
	L = 'x' & (',' & 'x')*
	parse L as ParseL
	""")]
static partial class RightLoop
{
}

[Gram("""
	trivia = none
	L : @int = 'x' & (',' & r: L)? => @((r ?? 0) + 1)
	parse L as ParseL
	""")]
static partial class RightRecV
{
	public static int Hops;

	static partial void OnHandingOff(ref object? state)
	{
		Hops++;
	}

	static partial void OnTakingOver(ref object? state)
	{
	}
}

[Gram("""
	trivia = none
	L : @int = 'x' & r: Tail* => @(r.Length + 1)
	Tail : @int = ',' & 'x' => @(1)
	parse L as ParseL
	""")]
static partial class RightLoopV
{
}

// A prefix chain: `- - - x`, the value folded from the right.
[Gram("""
	trivia = none
	U : @int = '-' & u: U => @(-u) | 'x' => @(1)
	parse U as ParseU
	""")]
static partial class PrefixRecV
{
	public static int Hops;

	static partial void OnHandingOff(ref object? state)
	{
		Hops++;
	}

	static partial void OnTakingOver(ref object? state)
	{
	}
}

[Gram("""
	trivia = none
	U : @int = m: Minus* & 'x' => @(m.Length % 2 == 0 ? 1 : -1)
	Minus : @int = '-' => @(1)
	parse U as ParseU
	""")]
static partial class PrefixLoopV
{
}
