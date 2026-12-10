using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

using DotGram.Grammar;

namespace DotGram.ExpressionLanguage;

// A small language that compiles to a .NET expression tree — parameters, a block with
// local variables, and `return`:
//
//     (int x, int y) => { int sum = x + y; return sum * sum; }
//
// **What it reads is C#'s expression syntax**, not a shape of its own: the same
// precedence ladder in the same order, the same operators at each level, and the same
// literal forms down to the digit separator and the verbatim string. A reader who knows
// C# — or C, or C++, or Java — should never have to ask how this one writes something,
// and every place where it does differ is written down at the end of this comment.
//
// **Every `=>` below is a call into `System.Linq.Expressions` by name.** There is no
// model of this project's own between the grammar and the API, and no dispatch on an
// operator's text either: one alternative per operator, each naming the factory that
// builds it. That is not tidiness — it is where the seam is tested. A factory that does
// not exist, or one handed the wrong type, is a C# error reported on the line of the
// grammar that asked for it (§7.6); the same choice made by a `switch` over `op` would
// be a run-time exception in a library instead, which is the C# compiler kept out of
// work it can do.
//
// **What one reading works out lives in `State`, which the grammar declares as its
// `context` (§7.7) and the scope hands over.** It used to be seven `[ThreadStatic]` fields
// and a `Begin` that cleared them — a discipline rather than a guarantee, and one that
// failed: the generated `TryParseLambda` never called it, so one parse's blocks were still
// standing when the next one asked. Nothing there can be forgotten now, because nothing
// survives the call.
//
// **What is left in this class is what belongs to this API rather than to the language.**
// The grammar says what an `if` is, what a block is, what a name is — in the words every
// language uses for them. The host says what those turn into *here*. That division is the
// point: a grammar carrying `System.Linq.Expressions`' own distinctions would be a grammar
// for one API, and the whole question this file exists to answer is whether the notation
// can be pointed at somebody else's. So the list below is worth reading as exactly that —
// what is specific to the target, kept where the target's name is already written:
//
//   * `Declare`/`Named`/`Scoped` — a `ParameterExpression` is an identity, and the one
//     made for `(int x)` has to be the very object each `x` reads. Nothing in the API
//     holds a mapping from a name to it, and nothing in it knows what a block is for.
//   * `Loops`/`Breaks`/`Exit`/`Again` — the same thing for a label: which loop a `break`
//     leaves is where it is written, and the label is an identity too.
//   * `Return`/`Returning` — a `return` is a jump to a label, and the label belongs to
//     the lambda rather than to any statement in it.
//   * `Branched` — `Expression.Condition` is one factory with two answers, the branches'
//     type or `void`, and which one an `if` meant is a question about this API alone.
//   * `Implicitly`, and what is written over it — which conversion C# makes unasked, the
//     one type an operator's operands are promoted to, the overload a call means.
//   * `TypeNamed`, `Member`, `Indexed`, `Called` and the rest of what a name in metadata
//     turns into — which type a name means in the namespaces the text's `using`s bring
//     in, which member a name is on a given type, which overload takes these arguments.
//     The grammar says where a name stands; the type it stands against is the host's,
//     and is not known until the operand is built.
//   * `Integer` — which of four types an integer is depends on its value as well as on
//     how it was written, and that is a question about the digits rather than the text.
//   * `Add`, `Negate`, `Cast` and the rest that have a checked form — the API has two
//     nodes for each, and which one a `checked` meant is again a question about the API.
//
// Everything else the grammar says itself.
//
// **Two facts about the notation decide the shape**, and the first was measured rather
// than assumed:
//
//   * `=>` runs after the whole match, children before parents and, among siblings, from
//     the end of the text backwards — so a use of `x` is built *before* the parameter
//     that declares it, and no `=>` can resolve a name.
//   * `when` runs *during* the match (§8.1), in reading order.
//
// So declarations and blocks are recorded by guards while reading, and uses are built
// afterwards against a picture that is by then complete. A guard **answers** rather than
// throws, because it also runs on readings the parse abandons — which is also why a
// scope is a pair of positions and not a stack that was pushed and popped. A position is
// the same fact however many times a reading writes it down.
//
// **A block is an expression**, because in this API it is one: `Expression.Block` yields
// the value of its last expression, so `int a = { int b = 2; b * b };` reads and means
// what it looks like — and nothing here decides that beyond passing the statements on.
// `return` is there too and does what C# does: leave the whole lambda, from however deep.
//
// An `if` with an `else` is worth what its branches are worth, for the same reason, so
// `int n = if (c) 1 else 2;` reads as well. `?:` is that same factory and does not stand
// in for it: a branch of `?:` is an expression, and a branch of `if` is a statement, which
// is where a block with declarations in it can go.
//
// Both stand where a value is *expected* — an initializer, a `return`, a branch, the last
// thing in a block — and not as an operand in the middle of one: `1 + { … }` is not
// written here. That is a measurement rather than a taste. A construct reachable both as a
// statement and as a `Primary` is read once as each, at every level of a nest of them, and
// a chain of three `else if`s took 1.6 seconds before each of them had one route.
//
// **And the grammar is shaped to the API in one place**, deliberately: a local says its
// type — `int sum = …`, not `var sum = …` — because `Expression.Variable` wants one where
// the declaration is read, and the initializer is not built until long after. That is the
// API's requirement showing through, which is what wiring one up actually looks like.
//
// **The conversions C# makes unasked are made here too**, and by the host rather than the
// grammar. `Expression.Add` over an `int` and a `double` refuses rather than widening, and
// `Expression.Call` wants an argument of its parameter's own type; `Expression.Convert`
// builds any conversion it is told to and decides none. Which one C# would have made is a
// question about types, so it is answered where the types are — `Implicitly`, and the
// operators and the overload resolution written over it — and the grammar goes on naming
// the factory each operator is.
//
// **Where it is not C#, and why.** None of these is a shape the notation could not
// carry; each is an API requirement showing through again, or something not written yet.
//
//   * `null` takes the type of what it is converted to — an argument, an assignment, the
//     other operand, the other branch — as C#'s does, but where nothing converts it, as
//     the whole body of a lambda `Parse` reads, it is an `object`.
//   * A call is resolved by C#'s rules, less what those rules need and this language
//     cannot write: no generic method is named with its type arguments, and no argument
//     is passed by `ref`, `out` or name.
//   * A `using` names a namespace and nothing else — no alias, no `using static` — and
//     reaches the public types of the assemblies already loaded, and the internal ones of
//     the assembly that called: there are no references to say which others, and a type
//     in none of them is not there to be named.
//   * A constant is a literal, or a literal with a minus before it: `byte b = 1 + 1` is
//     refused where C# folds the sum first and then converts it.
//   * An increment or a compound assignment writes to a name or to one member of a name —
//     not to an element, and not to a longer chain.
//   * An interpolated string is `$"…"`, or `$@"…"` and `@$"…"`, and lowers to `string.Format`,
//     which is what C# makes of one inside a tree. A raw string and its interpolated forms read
//     as C# 11 reads them, whatever their number of quotes and dollars. An interpolated string is
//     a `string`, and a `FormattableString` or an `IFormattable` where one of those is wanted,
//     made as C# makes one. What is made of it — `$"a" + "b"` — is a string and nothing else.
//   * A lambda may be written inside an expression, with the types of its parameters said or
//     not: `(int y) => y * 2` and `y => y * 2`. The second takes them from the delegate type it
//     is converted to, as C#'s does: the parameter of the overload it is handed to, a variable
//     it is declared with or assigned to (`Func<int, int> f = y => y * 2;`), an element of an
//     array it is assigned to, or the element type of an array it is written in
//     (`new Func<int, int>[] { y => y * 2 }`). Its body is read again once they are known. Put
//     where nothing names a delegate type — an `object`, a `Delegate` — it is refused, and so
//     it is in an `Expression<…>`, which no lambda here converts to.
//     A `return` inside a lambda leaves that lambda, as it does in C#.
//   * `?.` guards the whole chain after it, as C#'s does, and is worth the nullable of what
//     the chain is worth: `s?.Length` is an `int?`. Written as `?` and `.`, which is what
//     lets `x ? .5 : 1` keep its number.
//   * `default` is written with its type — `default(int)`. A bare one is typed by what it
//     stands against, which is the pass this language does not make, and `nameof` answers
//     with the name as written rather than looking it up.
//   * `var` takes its type from the initializer, which it can because the declaration is
//     made after that is read. It refuses what C# refuses — `null`, which has no type of
//     its own, and a statement, which is worth nothing — and it is contextual, so `var` is
//     still a name a text may use.
//   * A loop is void. The API would type one — a `Loop` whose break label carries a value
//     is worth it — but only a loop with no ordinary way out can, since the ordinary way
//     out would have to carry a value too, and C#'s `break` carries nothing.
//   * A block may shadow a name an enclosing one declared, which C# refuses outright
//     (CS0136). The nearer name wins here — more permissive than C#, so no valid C# is
//     turned into something else, and the check C# makes is one this has no reason to.

// The immediate carrier, named, with `ConstructionsMayThrow`. Left to the generator this grammar
// would be carried immediately too, with a warning (GRAM5016): its constructions read and write
// the context — the scopes a lambda or a block declares names into — and the `when` guards that
// decide between competing readings ask the same context. Carried immediately, a construction
// runs as its alternative is read, before the guards after it and for readings later given up,
// and 81 of the 84 rules it builds are read for derivations that may not stand; on the tape
// every construction runs after the parse has accepted, so a guard sees what the derivation
// that stands declared and nothing else. The immediate reading is the faster by enough to be
// the one a scope is given, and the two are held to each other on every text the corpus can be
// cut into (below).
//
// Where two readings compete over the same text the question is asked by a `when` and not by
// letting a construction throw — `Target` asks `Has(n, member, scope)`, which is exactly what
// its construction is about to do; `NamedType` asks `Resolves` for the same reason — and
// `CarrierAgreementTests` puts every corpus shape, every prefix of one and every one-character
// deletion from one — 10,722 texts — to both carriers and requires the same answer, refusals
// and throws included. A text this language refuses may still run a construction that throws
// on the way — `s.Trim)` builds `s.Trim` and is told there is no such property before the `)`
// is reached, where the tape refuses the `)` — which is what `ConstructionsMayThrow` is for:
// the carrier holds that exception and drops it with the reading the parse gives up
// (docs/syntax.md §7.5), so `TryParse` refuses where the tape refuses, throwers included. Over
// a context the agreement is a search over a corpus, not a proof, which is why the tape's
// reading stays compiled and held against this one.
//
// That second reading is not in the package. It is compiled only where DOTGRAM_EL_TAPE is
// defined, which is the fixture tests/DotGram.ExpressionLanguage.Tape: these same sources
// built again into an assembly of their own, which the tests and the stand read. The package
// carries the one reading a scope is given, and nothing that only measures it.
[Gram("""
	@using System;
	@using System.Globalization;
	@using System.Linq.Expressions;

	using Lexical;

	// What this reading works out, handed over by the scope and living exactly as long as
	// the call. Everything the host used to keep in a thread-static field is a field of
	// this, which is why nothing has to be cleared between one parse and the next.
	context : @State

	// What a piece of this text is being read under, as against what the reading works
	// out (§7.8). Overflow is the only thing here that needs it today, and the type is
	// the grammar's rather than that concern's: a second one would be more values, not a
	// second declaration.
	state : @Reading

	namespace Lexical
	{
		trivia = none

		// A token of this kind is one of the things that can stand where a name can, so what
		// `on fail` says here is what the list calls it (§7.5) rather than a whole message.
		Word on fail "a name" = [\p{L} | '_'] & [\p{L} | \p{Nd} | '_']*

		// What this language reserves. `Name` refuses these, which is the whole of what
		// makes a keyword one: C# says an identifier is a word that is not a keyword, and
		// leaving it to the order of alternatives only works where the keyword's own
		// reading is tried first. `checked(x + 1)` is where that broke — a keyword followed
		// by a parenthesized expression is indistinguishable from a call until something
		// says the word is not a name, and `Postfix` reads a call before `Primary` is
		// reached at all.
		//
		// The boundary is written here rather than left to §4.6, which weaves one beside a
		// word literal standing where a match is *taken* — this one stands inside a
		// lookahead that takes nothing, and `checkedTotal` was refused for beginning with
		// `checked` until the boundary was said out loud. Whether the weaving should reach
		// inside a lookahead is a question for the notation; saying it here is right either
		// way, because what this rule means is "one of these words, whole".
		// `for` standing before `foreach` costs nothing: the boundary below is what ends an
		// alternative, so `for` read against `foreach` meets an `e` and is refused there.
		Keyword
			= ("as"      | "bool"     | "break"    | "byte"     | "case"    | "catch"
			|  "char"    | "checked"  | "continue" | "decimal"  | "default" | "do"
			|  "double"  | "else"     | "false"    | "finally"  | "float"   | "for"
			|  "foreach" | "if"       | "in"       | "int"      | "is"      | "long"
			|  "nameof"  | "new"      | "null"     | "object"   | "return"  | "sbyte"
			|  "short"   | "static"   | "string"   | "switch"   | "throw"   | "true"
			|  "try"     | "typeof"   | "uint"     | "ulong"    | "unchecked"| "ushort"
			|  "using"
			|  "while")
			& ?![\p{L} | \p{Nd} | '_']

		// ── Numbers, written the way C# writes them ─────────────────────────────────

		Digit    = ['0'..'9']
		HexDigit = ['0'..'9' | 'a'..'f' | 'A'..'F']
		BinDigit = ['0' | '1']

		// A separator stands between digits and is no part of the value, so every rule
		// below hands back the digits with them taken out: `long.Parse` reads a number,
		// not a number and an underscore.
		DecRun = { Digit  & ('_'* & Digit)* }
		HexRun = HexDigit & ('_'* & HexDigit)*
		BinRun = BinDigit & ('_'* & BinDigit)*

		Exponent = ['e' | 'E'] & ['+' | '-']? & DecRun

		// The three ways C# writes a real: a point, a point with nothing before it, and
		// an exponent standing in for the point.
		RealRun = DecRun & '.' & DecRun & Exponent?
		        | '.' & DecRun & Exponent?
		        | DecRun & Exponent

		// A base is a prefix rather than a suffix, and the digits it admits are its own.
		Dec  : @string = t: DecRun                => @(t.Replace("_", ""))
		Real : @string = t: RealRun               => @(t.Replace("_", ""))
		Hex  : @string = "0x"i & '_'* & t: HexRun => @(t.Replace("_", ""))
		Bin  : @string = "0b"i & '_'* & t: BinRun => @(t.Replace("_", ""))

		Number : @string = r: Real => @(r) | d: Dec => @(d)

		// A suffix says which type the constant is. Lexical, because nothing may come
		// between the digits and the letter — and because §4.6 weaves a boundary round a
		// word literal, and a digit is a word character, so `"L"` after `1` would be
		// refused by the very guard that keeps `int` out of `internal`. A set is not a
		// literal and carries no boundary, which is the other half of why these are
		// written as sets.
		//
		// One rule per suffix, over the digits it suffixes (§4.2), so that `1UL`,
		// `0xFFUL` and `0b1UL` are one rule specialized three times and not three rules.
		Unsigned    (N) : @string = t: N & ['u' | 'U'] => @(t)
		SignedLong  (N) : @string = t: N & ['l' | 'L'] => @(t)
		UnsignedLong(N) : @string = t: N & (['u' | 'U'] & ['l' | 'L'] | ['l' | 'L'] & ['u' | 'U']) => @(t)

		Decimals : @string = t: Number & ['m' | 'M'] => @(t)
		Doubles  : @string = t: Number & ['d' | 'D'] => @(t)
		Floats   : @string = t: Number & ['f' | 'F'] => @(t)

		// ── Text, and the characters that stand for themselves ──────────────────────

		// An escape names the character it stands for, one alternative each, so the
		// decoding is the grammar's and every value in it is a C# constant the compiler
		// reads. A table in a helper would say the same thing where nothing checks it.
		Escape : @string
			= "\\a"                    => @("\a")
			| "\\b"                    => @("\b")
			| "\\f"                    => @("\f")
			| "\\n"                    => @("\n")
			| "\\r"                    => @("\r")
			| "\\t"                    => @("\t")
			| "\\v"                    => @("\v")
			| "\\0"                    => @("\0")
			| "\\\\"                   => @("\\")
			| "\\'"                    => @("'")
			| "\\\""                   => @("\"")
			| "\\u" & t: HexDigit{4}   => @(((char)Convert.ToInt32(t, 16)).ToString())
			| "\\U" & t: HexDigit{8}   => @(char.ConvertFromUtf32(Convert.ToInt32(t, 16)))
			| "\\x" & t: HexDigit{1,4} => @(((char)Convert.ToInt32(t, 16)).ToString())

		// The parts of a run: an escape, or the longest stretch that needs none.
		//
		// The run is `(A+)*` with the pieces around it, the shape that reads an unclosed string
		// every way it cuts. Where a string is a whole lexeme the lexer's automaton reads it, and an
		// automaton has no way back to take: a thousand characters after an unclosed `"` are refused
		// in under a millisecond. But a hole reads a string inside it with this rule rather than the
		// automaton (`HoleQuoted`), and there an unclosed `"` was cut every way: `$"{x"` and forty
		// characters took two seconds, each further four sixteen times as long. So the run is atomic,
		// which takes nothing away: it stops only at a quote or a backslash, and neither can be read
		// by another turn of it.
		TextPart : @string = e: Escape => @(e) | t: { [^ '"' | '\\']+ } => @(t)
		CharPart : @string = e: Escape => @(e) | t: [^ '\'' | '\\'] => @(t)

		Text : @string = '"' & parts: TextPart* & '"' => @(string.Concat(parts))
		Char : @string = '\'' & part: CharPart & '\'' => @(part)

		// A verbatim string takes every character as written, and doubling the quote is
		// how it says one — the whole of the difference, and the whole of the rule. Its run is
		// atomic for the reason the plain one's is: a hole reads it with this rule.
		VerbatimPart : @string = "\"\"" => @("\"") | t: { [^ '"']+ } => @(t)

		Verbatim : @string = "@\"" & parts: VerbatimPart* & '"' => @(string.Concat(parts))

		// ── Interpolation ───────────────────────────────────────────────────────────

		// What the lexer needs of a hole is where it ends, and C#'s own lexer answers that
		// without reading the expression: brackets and quotes balanced, and a colon standing
		// at the top of the hole the start of its format. The expression is read afterwards
		// by the syntactic half, over exactly that window of the text, so every name in it
		// keeps the position it has in the text.
		HoleQuoted = RawAny | "$\"" & InterpolatedBody | ("$@\"" | "@$\"") & VerbatimInterpolatedBody | Verbatim | Text | Char
		HoleNested = '(' & HoleInside & ')' | '[' & HoleInside & ']' | '{' & HoleInside & '}'
		HoleInside = ( HoleNested | HoleQuoted | ':' | '@' & ?!'"' | '$' & ?!'"'
		             | [^ '(' | ')' | '[' | ']' | '{' | '}' | '"' | '\'' | '@' | '$' | ':'])*
		HoleRun    = ( HoleNested | HoleQuoted | '@' & ?!'"' | '$' & ?!'"'
		             | [^ '(' | ')' | '[' | ']' | '{' | '}' | '"' | '\'' | '@' | '$' | ':'])*

		// These three repeat a single character, not a run of them, so there is nothing to cut
		// a text into pieces with: an unclosed hole, an unclosed bracket inside one and an
		// unclosed format were all refused in under a millisecond at two hundred characters,
		// where an unclosed `$"` took seconds before its run was made atomic (D57).
		HoleAt     : @Segment = HoleRun => @(Segment.Hole(parserSpan.Start, parserSpan.Length))
		HoleFormat : @string  = t: [^ '{' | '}' | '"' | '\\']* => @(t)
		Hole       : @Segment = s: HoleAt & (':' & f: HoleFormat)? => @(s.Formatted(f))

		// `{{` and `}}` are a brace each, and a hole is everything between one brace and its
		// match. An escape means what it means in any string.
		//
		// The run of plain text is atomic. It stops at the first character another alternative
		// or the closing quote reads, so the longest reading is the only right one — and without
		// the braces an unclosed string is read every way the run can be cut into pieces, which
		// is every composition of its length: twenty-four characters took twenty seconds.
		//
		// And a hole cannot begin with a brace, which is what `?!'{'` says. `{{a}}` is two
		// escaped braces around a run, and it was also a brace opening a hole that held `{a}`:
		// two readings of every such group, so a string of them that never closes was read
		// every way too — twenty-four groups took sixty-two seconds. C# has no expression that
		// begins with `{`, so the guard takes nothing away (D57).
		InterpolatedPiece : @Segment
			= "{{"                               => @(Segment.Of("{"))
			| "}}"                               => @(Segment.Of("}"))
			| e: Escape                          => @(Segment.Of(e))
			| t: { [^ '"' | '\\' | '{' | '}']+ } => @(Segment.Of(t))
			| '{' & ?!'{' & h: Hole & '}'        => @(h)

		InterpolatedBody : @Segment[] = parts: InterpolatedPiece* & '"' => @(parts)

		// One token: the automaton reads `$"`, and the rule reads the rest, which no automaton
		// can — a hole may hold brackets, strings, and another interpolated string. The value
		// keeps the input, which its holes are read over, so the syntax never has to ask for
		// it: a construction that did would take the whole syntactic half off its methods.
		Interpolated : @InterpolatedText = "$\"" & body: InterpolatedBody => @(new InterpolatedText(body, parserInput))

		// The verbatim one, with its two spellings: every character as written, a doubled quote
		// for a quote, and the holes and braces of the other. A rule of its own rather than an
		// alternative of `Interpolated`, because what the lexer begins and a rule ends is a
		// beginning and then that rule — one sequence, which a choice of two is not.
		// The run is atomic, and the hole cannot begin with a brace, both for the reasons the
		// other one is: the same two shapes were driven here and answered the same way.
		VerbatimInterpolatedPiece : @Segment
			= "{{"                        => @(Segment.Of("{"))
			| "}}"                        => @(Segment.Of("}"))
			| "\"\""                      => @(Segment.Of("\""))
			| t: { [^ '"' | '{' | '}']+ } => @(Segment.Of(t))
			| '{' & ?!'{' & h: Hole & '}' => @(h)

		VerbatimInterpolatedBody : @Segment[] = parts: VerbatimInterpolatedPiece* & '"' => @(parts)

		VerbatimInterpolated : @InterpolatedText
			= ("$@\"" | "@$\"") & body: VerbatimInterpolatedBody => @(new InterpolatedText(body, parserInput))

		// ── Raw strings ─────────────────────────────────────────────────────────────

		// A raw string ends with as many quotes as it began with, three or more, and an
		// interpolated one opens a hole with as many braces as it has dollars. Every quote at the
		// beginning belongs to the beginning, as C# reads it, so the text of a raw string never
		// begins with one: that is what the character after the quotes of a plain one says —
		// there is always one, a raw string being never empty — and what keeps a run of six quotes
		// from reading as three, nothing, and three more.
		//
		// A plain one, with no dollar, is one rule whatever the number of quotes: the run it opens
		// with is bound, and the closing run is as many again. The interpolated forms of three to
		// five quotes and one or two dollars are written out here, each a beginning and a rule handed
		// the closing quotes. Longer ones are `RawByHand`: C# allows any number of either, and the
		// notation writes a count only where it knows one. The value is the text between with the
		// closing line's indentation taken off every line, which is `ExpressionParser.Raw`, and where
		// C# refuses a raw string that is where it says so.
		//
		// The text of a plain one is written as what it may hold — any character but a quote, or a
		// run of quotes shorter than the closing one with something else after it — and not as
		// the text up to the closing quotes. The lexer's automaton and the rule that reads a token
		// again for its value have to agree on where it ends, and the two read "up to" differently:
		// the automaton takes the longest text holding no closing run, which a quote just before the
		// closing ones would have passed, and C# refuses that.
		//
		// A run of characters that are no quote, or a run of quotes shorter than the closing one and
		// then a character: the two cannot both read the same text, so an unclosed raw string has
		// one reading and is refused at once, quotes in it or not (D57). The first is atomic, as the
		// text of the other strings is, and for the same reason: it stops only at a quote, which
		// nothing else can read, and a turn per character cost the rule much of its speed.
		RawText : @string
			= $q: '"'{3,} & [^ '"'] & ({ [^ '"']+ } | ?!$q & '"'+ & [^ '"'])* & $q
			=> @(ExpressionParser.Raw(parserText))

		// A string, plain or raw, is one token: a plain string's `""` is the beginning of a raw one
		// (three quotes), and two tokens that begin alike would leave the lexer no way to tell which stands
		// here. As alternatives of one, the raw reading is tried first, as it is over characters.
		//
		// Three to five quotes that open no raw string are an empty string and what follows it. Six
		// or more are only ever a raw string, so a plain one is not read there: the text running out
		// inside them is a string not yet finished, and that is all they can be.
		Str : @string = { r: RawText | t: PlainText } => @(r ?? t!)

		PlainText : @string = '"' & ?!('"'{5}) & parts: TextPart* & '"' => @(string.Concat(parts))

		// With one dollar a brace always opens a hole, and a closing one outside a hole is refused.
		RawPiece(close) : @Segment
			= ?!close & '"'               => @(Segment.Of("\""))
			| t: { [^ '"' | '{' | '}']+ } => @(Segment.Of(t))
			| '{' & h: Hole & '}'         => @(h)

		// With two, a single brace is text, and a run of three is one of text and a hole's two.
		RawDoublePiece(close) : @Segment
			= ?!close & '"'               => @(Segment.Of("\""))
			| t: { [^ '"' | '{' | '}']+ } => @(Segment.Of(t))
			| '{' & ?!'{'                 => @(Segment.Of("{"))
			| '{' & ?=("{{" & ?!'{')      => @(Segment.Of("{"))
			| "{{" & h: Hole & "}}"       => @(h)
			| '}' & ?!'}'                 => @(Segment.Of("}"))

		RawBody(close)       : @Segment[] = parts: RawPiece(close)* & close       => @(parts)
		RawDoubleBody(close) : @Segment[] = parts: RawDoublePiece(close)* & close => @(parts)

		RawInterpolated3 : @InterpolatedText = "$\"\"\"" &      body: RawBody      ("\"\"\"")     => @(ExpressionParser.Raw(body, parserInput))
		RawInterpolated4 : @InterpolatedText = "$\"\"\"\"" &    body: RawBody      ("\"\"\"\"")   => @(ExpressionParser.Raw(body, parserInput))
		RawInterpolated5 : @InterpolatedText = "$\"\"\"\"\"" &  body: RawBody      ("\"\"\"\"\"") => @(ExpressionParser.Raw(body, parserInput))
		RawDoubled3      : @InterpolatedText = "$$\"\"\"" &     body: RawDoubleBody("\"\"\"")     => @(ExpressionParser.Raw(body, parserInput))
		RawDoubled4      : @InterpolatedText = "$$\"\"\"\"" &   body: RawDoubleBody("\"\"\"\"")   => @(ExpressionParser.Raw(body, parserInput))
		RawDoubled5      : @InterpolatedText = "$$\"\"\"\"\"" & body: RawDoubleBody("\"\"\"\"\"") => @(ExpressionParser.Raw(body, parserInput))

		// Six quotes and more after a dollar, or three dollars and more: the beginning is every dollar
		// and every quote, and the host measures the rest and cuts it into its pieces.
		RawByHand : @InterpolatedText
			= ('$'{3,} & '"'{3,} | '$'{1,2} & '"'{6,}) & @MeasureRaw
			=> @(ExpressionParser.RawByHand(parserText, parserInput, parserSpan))

		// A plain one as a hole holds it, where only its end matters, so the host measures it. Every
		// terminal that reads a hole reaches this rule, and one that reached a binding would have to be
		// a token of its own, which an interpolated string is not.
		RawBare = '"'{3,} & @MeasureRaw

		// Any of them, longest first, for a hole that holds one.
		RawAny = RawByHand | RawDoubled5 | RawDoubled4 | RawDoubled3
		       | RawInterpolated5 | RawInterpolated4 | RawInterpolated3 | RawBare
	}

	// §4.6: a keyword is a whole word, so `returned` is a name and not a jump, and
	// `internal` is a name and not the type `int`.
	wordboundary = [\p{L} | \p{Nd} | '_']

	trivia = { (' ' | '\t' | '\r' | '\n')* }

	// ── A lambda: what it takes, and what it does ───────────────────────────────

	// The lambda stands under a mark of its own (§7.8), which is what says which lambda a
	// `return` written inside it leaves — the same shape a loop uses for `break`, and for the
	// same reason: the jump is built before the thing it leaves, and the mark stands over both.
	Lambda : @LambdaExpression
		= Import* & f: Function with state @(Reading.Lambda) => @(context.Finished(f))

	Function : @LambdaExpression
		= '(' & (first: Parameter & (',' & rest: Parameter)*)? & ')' & "=>" & body: Body
		=> @(ExpressionParser.Lambda(null, context.Returning(body, parserState, parserMarks), ExpressionParser.Taking(first, rest), context.Text))

		// The same lambda with the types left out — `(tag, value) => …`, and `tag => …` with
		// no brackets at all — as C# writes one for the delegate it is being converted to. Only
		// a scope that named a delegate can read it, and that is what `Given` says: the types
		// are that delegate's, taken by position, and the guard declares them before the body
		// is read, which is the one moment this grammar has in the order it is written.
		//
		// Nothing of the inner lambda's machinery is needed here. `Untyped` defers because the
		// overload that would type it is chosen by the arguments, this one among them; here the
		// types are known before the first character is read, so the body is read once, with
		// its parameters already standing.
		//
		// The guard stands FIRST and reads nothing. Where there is no delegate this whole way
		// is not there at all, and a text that is no lambda is refused exactly where and in the
		// words it was refused before this way existed — which is what keeps the record of every
		// refusal, and the hand-written parser beside it, saying what they said.
		| when @(context.Compiling())
		& (only: Awaiting | '(' & head: Awaiting & (',' & tail: Awaiting)* & ')') & "=>"
		& when @(context.Given(Awaited.Of(only, head, tail), parserSpan))
		& given: Body => @(ExpressionParser.Lambda(null, context.Returning(given, parserState, parserMarks), context.Given(), context.Text))

	// The same thing written inside an expression, where it is an operand like any other.
	//
	// Its parameters say their types, which is what lets it be built where it is read.
	// `y => y * 2`, which says none, is `Untyped` below.
	//
	// The guard at the end is what keeps the parameter inside. A name is looked up by where
	// it is written (§7.7), and this records the extent an inner `y` is written in — the way
	// a `catch` keeps the variable it catches. Without it the parameter would be a name in
	// every block, which is right for the outer lambda's parameters, written as they are
	// outside every block, and wrong for these.
	Inner : @Expression
		= '(' & (first: Parameter & (',' & rest: Parameter)*)? & ')' & "=>" & body: Body
		& when @(context.Scoped(parserSpan))
		=> @(context.Nested(body, ExpressionParser.Taking(first, rest), parserState, parserMarks))

	// A lambda whose parameters say no types — `n => n * 2`, `(a, b) => a + b` — as C# writes
	// the one it hands to LINQ. Their types are the delegate's the chosen overload takes, and
	// that overload is chosen by the arguments, this one among them: so what is built here is
	// not a lambda but `Unbuilt`, which the call builds once it knows what it is handing it to.
	//
	// The body is read to find where it ends and nothing is built of it (`Held`): building it
	// needs the types. The parameters are declared after the `=>` and not before, because a
	// guard that ran on `(x) + 1` before finding no `=>` would leave an `x` behind that means
	// nothing. The call reads the body again over exactly its own text, the parameters now
	// typed, which is what the window a publication takes is for (§6.3).
	//
	// Asked first whether a `=>` follows at all, in a lookahead, because this is tried at every
	// name and every bracket an expression begins with — before `Name` and before a bracketed
	// expression, or `(a) => …` would be read as `(a)` — and nearly none of them is a lambda.
	// A lookahead refuses without saying what it wanted, so the expression that follows is
	// not also told it might have been a lambda at every one of those places.
	Untyped : @Expression
		= ?=((NameOnly | '(' & NameOnly & (',' & NameOnly)* & ')') & "=>")
		& (one: Awaiting | '(' & first: Awaiting & (',' & rest: Awaiting)* & ')') & "=>"
		& when @(context.Awaits(Awaited.Of(one, first, rest), parserSpan))
		& body: Held
		& when @(context.Scoped(parserSpan) && context.Settles(parserSpan))
		=> @(context.Deferred(Awaited.Of(one, first, rest), body, LimitedTry_DotGram_ParseBody))

	Awaiting : @Awaited = name: Identifier => @(new Awaited(name, parserSpan.Start))

	Held : @Held = HeldBody => @(new Held(parserSpan.Start, parserSpan.Length))

	// The body under the lambda's own mark. Read again once the types are known, it is read as
	// a publication of its own (ParseBody below), where no mark placed around the lambda stands
	// over it — so it places the lambda's mark itself, at the body's beginning, which is where
	// the returns inside it look for it. Read through here the first time as well, so that the
	// machine reading the lambda holds this rule and the publication is read by that machine;
	// nothing is built then, and a mark over nothing built is no mark at all.
	HeldBody : @Expression = b: Body with state @(Reading.Lambda) => @(ExpressionParser.Body(b))

	// What a lambda is worth: a value, a block, a statement. A rule of its own and not `Value`
	// written in place, because `Value` only hands on what each of its ways built, and a rule
	// that only hands on is folded into whatever calls it — so no machine holds it, and the
	// body could not be read again by the machine that read the lambda (ParseBody below).
	// The call is what keeps this one a rule.
	Body : @Expression = v: Value => @(ExpressionParser.Body(v))

	// A `using` stands before the lambda, as it stands at the top of a C# file. It names a
	// namespace whose types every name after it may mean, or gives a name of its own to one
	// type or one namespace. The guard records it while the text is read, which is the moment
	// every later guard asks about a name — and refuses what is not there, as C# does.
	//
	// Three rules rather than three alternatives of one, for the reason `Local` and `Inferred`
	// are two: a capture only some alternatives make is nullable in every guard of the rule
	// (§4.2). The capture here is named `i` in all three ways so that the `=>` of each reads a
	// capture every way makes, which is what `Branch` does above.
	Import : @string
		= i: Statically => @(i) | i: Aliases => @(i) | i: AliasesSpace => @(i) | i: Imports => @(i)

	// `using static System.Math;` — the type's own static members become names the text may
	// write bare, and its extension methods join the ones the imported namespaces give. Read
	// before the others because `static` is no keyword here and a namespace could be spelled
	// with the word; no C# namespace can be, so nothing is lost by preferring this reading.
	Statically? : @string
		= "using" & "static" & imported: Type & ';'
		  & when @(context.Statically(imported, parserSpan)) on fail "Expected a known type."
		  => @("static")

	// `using L = System.Collections.Generic.List<int>;` — a name for one type, closed generics
	// included. An open one (`List<>`) is refused, as C# refuses it (CS7003), and needs no rule
	// of its own to be: `Type` reads no such thing.
	//
	// Nothing is needed at the places a name is USED. An alias is answered by the same lookup
	// every name goes through, so `NamedType` finds it by asking what it always asks.
	Aliases? : @string
		= "using" & name: Identifier & '=' & aliased: Type & ';'
		  & when @(context.Aliases(name, aliased, parserSpan)) on fail "Expected an alias not already given to another type."
		  => @(name)

	// `using C = System.Collections.Generic;` — a name for a namespace, which is a name only
	// something else is written after: `C.List<int>` is a type and `C` alone is not, as in C#.
	AliasesSpace? : @string
		= "using" & name: Identifier & '=' & head: Identifier & ('.' & part: Identifier)* & ';'
		  & when @(context.Aliases(name, ExpressionParser.Dotted(head, part), parserSpan)) on fail "Expected an alias not already given, for a namespace that exists."
		  => @(name)

	Imports : @string
		= "using" & head: Identifier & ('.' & part: Identifier)* & ';'
		  & when @(context.Imports(ExpressionParser.Dotted(head, part), parserSpan)) on fail "Expected a known namespace."
		  => @(ExpressionParser.Dotted(head, part))

	// Each type names itself in C#, so `typeof(int)` is checked where it is written and
	// a word that is no type is not a declaration — the grammar refusing that reading
	// rather than a switch over strings refusing it at run time.
	// A type is a name for one, then `?` where C# writes nullable over it, and then as many
	// `[]` as the author wrote — `int?[]` is an array of nullable `int`, and `int[]?` a
	// nullable-annotated array, each `?` binding to whatever stands right before it, which is
	// why the mark is read at both places this rule can stand: right after `Core`, and right
	// after the fold adds a rank. Left recursive, so `int[][]` is read once and folded rather
	// than started over, and so is a `?` at either level: `string?[]?[]` is three readings, not
	// six.
	//
	// `Nulled` erases the mark where it falls on a reference type, as C# erases it at run time —
	// `string?` is `string` everywhere this rule is read. `Strict`, below, is the same shape
	// over the same `Core` for the few places C# refuses that erasure instead (`typeof`, a
	// constructor or object initializer): there the mark says something C# has no answer for,
	// rather than nothing C# needs an answer to.
	//
	// A rank is read by that loop and is no level of the reading, so a type of any rank costs no stack to read,
	// and the runtime cannot so much as name one some hundreds of ranks deep on a small stack. What each rank
	// makes is held to the reading's `MaxDepth` (State.Within), as the rules that nest are.
	Type : @Type on fail "Expected a type."
		= t: Type & "[]" & nulled: Marked?
		  => @(nulled == true ? ExpressionParser.Nulled(context.Within(t.MakeArrayType())) : context.Within(t.MakeArrayType()))
		| c: Core & nulled: Marked?
		  => @(nulled == true ? ExpressionParser.Nulled(c) : c)

	// A bare `?`, built apart from `Type`, `Strict` and `Tested` because a nested group takes
	// its result type from the rule around it (§3.7) — inside any of those, declared `@Type`,
	// `=> @(true)` would have to be a `Type` instead of the `bool` it is.
	Marked : @bool = '?' => @(true)

	// `typeof`, and the two `new` forms that make one value rather than an array — a
	// constructor call and an object or collection initializer — are where C# refuses the
	// erasure `Type` makes, CS8639 and CS8628: there is no running value for `typeof` to answer
	// with, and no instance for `new` to hand back, that a nullable ANNOTATION — erased before
	// either runs — could possibly be about. Same shape as `Type`, since neither of these
	// readings is the conditional operator's `?` to be confused with; only `Nulled` becomes
	// `NulledStrict`.
	Strict : @Type on fail "Expected a type."
		= t: Strict & "[]" & nulled: Marked?
		  => @(nulled == true ? ExpressionParser.NulledStrict(context.Within(t.MakeArrayType())) : context.Within(t.MakeArrayType()))
		| c: Core & nulled: Marked?
		  => @(nulled == true ? ExpressionParser.NulledStrict(c) : c)

	// `is` and `as` read a type where C#'s `?:` also reads one — `x is int ? 1 : 2` is `(x is
	// int) ? 1 : 2`, not `x is (int?)` with nothing after it — so here, unlike in `Type`, a bare
	// `?` is read as nullable only where what follows it could not be the start of a new
	// expression: a name, a keyword, a digit, a quoted, verbatim, interpolated or raw string or
	// character, `(`, or a unary `+ - ! ~` all open one. `x is int ? "a" : "b"`, `x as T ?
	// $"{x}" : @"n"` and `x as T ? 'a' : 'b'` all read as the ternary over a string or a char
	// exactly as C# reads them, and no mark is even asked about there, since `is`/`as` were
	// given a plain `int`/`T` to begin with; what follows a mark that IS kept — closing an
	// enclosing construct, continuing with an operator that is never a prefix, opening the
	// array rank `[]`, or a second `?` that is not this one's own other half (the real
	// conditional, or the coalesce operator once what is between them is a token in its own
	// right rather than two apart) — answers the other way: `x as int? ?? 5`, `x as int? < 5`
	// and `x is int? ? 1 : 2` all keep it, where `x as int??5` and `x is int ? 1 : 2` do not.
	// Each string and character form is asked for by the rule that already reads it (`Str`,
	// `Verbatim`, `Interpolated`, the raw forms, …) rather than the quotes, `@` or `$` that
	// open them read as bare characters: that cost the generated parser's own position tracking
	// elsewhere once any of the three stood in a lookahead this far from the lexer (a malformed
	// string many characters away answered one position short of where the hand-written carrier
	// did), the same way `Word` and `Digit` are asked for by name rather than by `\p{L}`/
	// `\p{Nd}` written out here, which cost the build outright (GRAM5004). A literal `"??"` is
	// excluded first and apart from the rest, checked immediately after this `?` rather than
	// past whatever trivia follows it, since that pair is the coalesce operator's own token
	// before either grammar reads a character of it, and nothing later in the alternative can
	// undo a `?` already taken to be this one's. `is`/`as` also refuse the erasure `Type`
	// makes, CS8650/CS8651, for the reason `Strict` does: a runtime type check or conversion has
	// no answer for an annotation that carries none.
	Tested : @Type on fail "Expected a type."
		= t: Tested & "[]" & nulled: TestedMarked?
		  => @(nulled == true ? ExpressionParser.NulledStrict(context.Within(t.MakeArrayType())) : context.Within(t.MakeArrayType()))
		| c: Core & nulled: TestedMarked?
		  => @(nulled == true ? ExpressionParser.NulledStrict(c) : c)

	TestedMarked : @bool
		= ?!"??" & '?'
		  & ?!(Word | Digit | Str | Char | Verbatim | Interpolated | VerbatimInterpolated
		     | RawByHand
		     | RawInterpolated3 | RawInterpolated4 | RawInterpolated5
		     | RawDoubled3 | RawDoubled4 | RawDoubled5 | '(' | '+' | '-' | '!' | '~')
		  => @(true)

	Core : @Type = "sbyte"      => @(typeof(sbyte))
	             | "byte"       => @(typeof(byte))
	             | "short"      => @(typeof(short))
	             | "ushort"     => @(typeof(ushort))
	             | "int"        => @(typeof(int))
	             | "uint"       => @(typeof(uint))
	             | "long"       => @(typeof(long))
	             | "ulong"      => @(typeof(ulong))
	             | "float"      => @(typeof(float))
	             | "double"     => @(typeof(double))
	             | "decimal"    => @(typeof(decimal))
	             | "bool"       => @(typeof(bool))
	             | "char"       => @(typeof(char))
	             | "string"     => @(typeof(string))
	             | "object"     => @(typeof(object))
	             | t: NamedType => @(t)

	// The keywords above are written where the C# compiler reads them. A name is not a
	// keyword and cannot be: what `Exception` means is a question about the namespaces the
	// text's `using`s name, and it is asked while the text is read so that the answer can
	// decide how the text reads.
	//
	// The generic form asks nothing while reading, and cannot: what a guard may look at is
	// what the text said, and the arguments here are types the `=>` has not built yet. It
	// needs no guard either — nothing else in this language is a name followed by `<`, a
	// type, and `>`, so a reading that gets that far is a generic type or is nothing.
	// The type arguments are an optional tail rather than a second alternative: written as
	// two, the dotted name is read once for each, and it is the most expensive operand
	// here. One reading is the same language because arguments begin with '<', which a
	// dotted name cannot contain.
	//
	// The guard keeps the place it had, which is load-bearing: a generic form needs no
	// name that resolves on its own — `List<int>` resolves and `List` does not — so it
	// asks only where there are no arguments to say what the name is.
	// The dotted name is read here rather than lexed, and that is a correction. As a lexeme
	// it was one unit that had to hand its own tail back when the guard below said the whole
	// of it named no type — `Math.PI` read as `Math.PI`, refused, then re-read as `Math` with
	// `.PI` left for member access. That works only where a lexeme may be taken apart again,
	// which is to say only over characters: a tokenizer decides where a token ends once, and
	// `Math.PI` arriving whole is a member access that can never be read.
	//
	// Written as words with dots between them it is the same language and gives the same
	// answer by the same means — the repetition hands a turn back where the lexeme handed a
	// suffix back — and the parts are captured rather than the run, so `System . Text` names
	// `System.Text` and the spaces the author put in are nowhere in the string.
	//
	// A name somebody gives or reaches — a parameter, a local, what a `catch` or a `foreach`
	// declares, a member after a dot, a part of a dotted name — is a word that is not a
	// keyword, which is C#'s definition of an identifier. Written as `Word`, each of those
	// places took `if` and `return`: `(int if) => 1` read, and so did `s.int`.
	//
	// Typed, so that under a repetition the parts arrive one at a time. A bare `part: Word`
	// there captures the run between the first and the last, spaces and dots and all; a typed
	// part is an array of words, and a name assembled from those has nothing in it the author
	// did not name.
	Identifier : @string on fail "Expected a name." = ?!Keyword & w: Word => @(w)

	// What Identifier reads, building nothing: for a look, which keeps nothing it reads and
	// which, reading a rule that builds, would have the carrier build it all the same — so a
	// lambda's parameters were built twice, once to be looked at. Until a look reads a rule that
	// builds as one that only recognizes, which the generator is to do (performance-ff, after C4).
	NameOnly = ?!Keyword & Word

	// A keyword is no type's name, which C# says by making it one and this says by refusing it
	// here: read as the head of a dotted name, `return` in `x + return` sent the parse looking
	// for a `.` after it, and the refusal came back as the end of the input.
	//
	// The parts are taken one at a time only as far as the name of a type in reach goes
	// (`Nests`). Past that no reading the repetition gives back can be a type either, and every
	// one of them read the parts and built the name again: a parameter typed `Missing.A.A.…`,
	// n parts after a root nothing declares, cost the square of n to refuse, and asked the type
	// tables about every prefix of every prefix. A generic name asks nothing while it is read,
	// so where the parts run on past that depth the rest of them is read whole (`Further`) for
	// the arguments to follow, and such a name is refused where it is built, as it always was.
	//
	// `args` is the `<` alone, which says that there are arguments and is all the rule asks of
	// it. Captured as the whole of `<…>`, it was the text of every nest inside it, copied again at
	// every level: `List<List<…>>` of n levels built the square of n in characters, accepted or not.
	NamedType? : @Type
		= ?!Keyword & head: Word & ('.' & part: Identifier & when @(context.Nests(parserSpan)))*
		  & ( '.' & when @(context.Deepest(parserSpan)) & more: Further
		      & args: '<' & first: Type & (',' & rest: Type)* & '>'
		    | args: '<' & first: Type & (',' & rest: Type)* & '>')?
		  & when @(!context.Binds(head, parserSpan) &&
		           (args != null || context.Resolves(ExpressionParser.Dotted(head, part)))) on fail "Expected a known type."
		  => @(args is null
		       ? context.Here(parserSpan).TypeNamed(ExpressionParser.Dotted(head, part))
		       : context.Within(context.Here(parserSpan).Generic(
		           ExpressionParser.Dotted(head, part, more), ExpressionParser.Types(first!, rest))))

	// What is left of a dotted name where it has more parts than any type in reach, read whole: a
	// rule over kinds gives nothing back, so a name that turns out to be no generic type is not
	// taken apart here again either.
	Further : @string = head: Identifier & ('.' & part: Identifier)* => @(ExpressionParser.Dotted(head, part))

	// One rule for every argument list there is, so that a call, a constructor and an
	// indexer all say it the same way and each hands the API one array.
	Arguments : @Expression[] = '(' & (first: Expression & (',' & rest: Expression)*)? & ')'
		     => @(ExpressionParser.Listed(first, rest))

	// What a member initializer sets, as the text said it: the member's name and the value,
	// with which member that is left until the type is known — which is at construction,
	// where the type is.
	//
	// Braces that begin `Name =` hold these and nothing else, which is C#'s rule: it decides
	// on those two tokens, and an entry after them that is not `Name =` is an error there
	// (CS0747) rather than a reason to read the braces again as elements. An `Element` never
	// begins `Name =`, so a text these refuse is not read a second time — and the second
	// reading was the costly one: `Next = …` is an assignment where a variable of that name is
	// in scope, so nested and never closed, each level read twice what the level inside it did.
	// A comma may follow the last of them, as in C#: after a comma, a member, an entry that
	// is not one, or the closing brace. Written inside the repetition rather than as `','?`
	// after it, where the comma would be one the repetition could also have begun with.
	//
	// Braces with nothing in them are these too, as in C#, where `{ }` is an object initializer
	// that sets nothing: `new List<int> { }` constructs, and `Items = { }` touches nothing.
	Bindings : @Setting[]
		= '{' & '}' => @(ExpressionParser.Unset())
		| '{' & first: Binding & (',' & (rest: Binding | Unbound | ?='}'))* & '}'
		=> @(ExpressionParser.Set(first, rest))

	// An entry after a member initializer that is not one, refused with the reason: what the
	// parser alone would say is where it stopped, and a list of tokens that could have stood
	// there says nothing about the braces having been settled two tokens in. Never a match —
	// the guard answers no — and it reads nothing.
	//
	// Only where the entry is there to be seen. A name at the end of the text may yet be
	// followed by its `=`, and a text cut short there is starved, not wrong; so a name has to
	// have a token after it, and anything else has to be a token at all — other than the
	// closing brace, after which the comma was a trailing one, and another comma, which is
	// no entry either.
	// A bracket is no entry here either: it begins an indexer's, and one that goes wrong is
	// refused where it does.
	Unbound = ?!(NameOnly & '=') & ?!'}' & ?!',' & ?!'[' & ?=(NameOnly & any | ?!NameOnly & any) & when @(context.Strays(parserSpan)) on fail "Expected a member assignment, not an element, in an object initializer."

	// The name and the `=` are read once, and what follows is `Initial`'s to tell apart. An
	// indexer is set the same way, `[1] = value`, as C# allows among a member initializer's
	// entries; its arguments stand where the name would.
	Binding : @Setting
		= name: Identifier & '=' & set: Initial => @(set with { Name = name })
		| index: Indices & '=' & set: Initial   => @(set with { Index = index })

	// Three things one syntax says after a member's `=`, told apart by what stands there — a
	// value, a nested initializer of members, or a nested one of elements. The braces are one
	// or the other by their first two tokens, so at most one of `Bindings` and `Elements`
	// reads past the first entry, and an expression never begins with a brace.
	//
	// A rule of its own for the `on fail`: a value missing here says so, where the list of
	// every token that could have stood there would name the lexer's kinds one by one.
	Initial : @Setting on fail "Expected an expression."
		= nested: Bindings            => @(new Setting("", null,  nested, null))
		| '{' & items: Elements & '}' => @(new Setting("", null,  null,   items))
		| value: Expression           => @(new Setting("", value, null,   null))

	// A collection initializer's elements, and a comma after the last, as C# allows; written
	// as `Bindings` writes it.
	Elements : @Element[]
		= first: Element & (',' & (rest: Element | Assigned | ?='}'))* & Written?
		=> @(ExpressionParser.Listed(first, rest))

	// An assignment among elements, which C# refuses as it refuses an element after members
	// (CS0747): its element is an expression that is no assignment. Refused here with the
	// reason, as an entry after members is, and never a match either. `Name =` after a comma
	// is one, since an element never begins so; any assignment operator after an element is
	// another, `b.Capacity = 2` or `x += 1`. A parenthesized assignment, `(x = 1)`, is an
	// expression like any other.
	//
	// Only once something stands after the operator, and read rather than looked at, so that
	// a text that ends there wants more: `{ true, x =` may yet go on as `x == 1` or `x => x`.
	//
	// An indexer's `[1] =` is one too, since no element begins with a bracket.
	Assigned = (NameOnly | Indices) & '=' & any & when @(context.Assigns(parserSpan)) on fail "Expected an element, not an assignment, in a collection initializer."

	Written = AssignOperator & any & when @(context.Assigns(parserSpan)) on fail "Expected an element, not an assignment, in a collection initializer."

	AssignOperator = '=' | "+=" | "-=" | "*=" | "/=" | "%=" | "&=" | "|=" | "^=" | "<<=" | ">>="

	// An element is what one call to `Add` takes, which is usually one expression and for
	// a dictionary is two. C# writes the second in braces of its own, and the API has a
	// node for it — `ElementInit` — because a collection whose `Add` takes two arguments
	// cannot be described by a list of values.
	//
	// The one expression is no assignment, which is C#'s rule for an element: a `Conditional`,
	// and never `Name =`, which begins a member initializer's braces instead.
	Element : @Element
		= '{' & first: Expression & (',' & rest: Expression)* & '}'
		  => @(new Element(ExpressionParser.Listed(first, rest)))
		| ?!(NameOnly & '=') & only: Conditional => @(ExpressionParser.Only(only))

	// `with { … }`: the members a copy is to differ in. `with` is no keyword, as it is none in
	// C#: a word, held to its spelling by a guard, so that a variable may still be called so.
	// Its braces are an object initializer's, read by `Bindings`; that a copy takes only
	// `Name = value` from them is the construction's to say.
	//
	// Asked only where a word and a brace follow the operand, which is looked at and not read:
	// a guard that refuses has read its word, and a word after an operand is what most texts
	// that go wrong there have — `a + b  c` would be refused past the `c` rather than at it.
	// Where a brace does follow, another word is refused past itself, as a misspelled `_` arm is.
	// The look asks for the brace through a negative look, whose body running out at the end of
	// the input is its own business: a word at the end is no `with` the input was cut short in,
	// and is refused where it stands as input that was there. Only `with` itself, at the end, is
	// asked for its brace in the open, and is refused as starved (§7.5): more input may hold it.
	// Shape: `?!(Word & ?!'{')` is "a brace follows" without running out; `WithWord`, a word held by
	// a guard, rather than the literal `"with"`, which would make every expected-list name `"with"`.
	//
	// It begins with the seam the look stands past: `Binary` climbs, so it keeps `Change*` as written,
	// with no seam between one change and the next (§4.5), and `with { … } with { … }` is spaced.
	Change : @Setting[] = trivia & ?=(?!(Word & ?!'{') & Word & '{' | ?!(?!WithWord) & Word & '{') & w: Word & when @(w == "with") on fail "Expected 'with'." & set: Bindings => @(set)

	// `with`, held to its spelling as `Change` holds it, for the look there to ask.
	WithWord = w: Word & when @(w == "with")

	// `new(…)` with the type left out, as C# leaves it out where the place it stands in says what
	// it is: `List<int> list = new();`, `Next = new() { … }`, `M(new(1))`. Built once that place
	// converts it (§10.2.18), and refused where nothing does. A rule of its own for the reason
	// `ImplicitArray` is one.
	TargetNew : @Expression
		= "new" & args: Arguments & (fields: Bindings | '{' & items: Elements & '}')?
		=> @(ExpressionParser.Targeted(args, fields, items, context.Here(parserSpan)))

	// `new[] { … }`: an array of the one type its elements' types all convert to, which is C#'s
	// best common type and the fixing a generic method's inference already does. The `[]` is one
	// token, as it is after a type. Braces with nothing typed in them — none, or only `null`s and
	// lambdas — say nothing it could be of, and are refused, as in C#. A rule of its own rather
	// than an alternative of `Primary`, whose captures are as many as a rule read by methods
	// may hold.
	ImplicitArray : @Expression
		= "new" & "[]" & '{' & (first: Expression & (',' & rest: Expression)* & ','?)? & '}'
		=> @(context.Within(ExpressionParser.Implicit(ExpressionParser.Listed(first, rest))))

	// `typeof`, and the two `new` forms that make one value rather than an array (a constructor
	// call, and an object or collection initializer with the parentheses left out), read `Strict`
	// rather than `Type` — the one difference being CS8639/CS8628, above where `Strict` is
	// declared. A rule of its own rather than three more alternatives of `Primary`, for the
	// reason `ImplicitArray` is one: `Primary` is read by methods, and asking it to commit to a
	// different type-reading rule than every other alternative there reaches for is a reading
	// those methods cannot commit to (GRAM5005).
	Instanced : @Expression
		= "new" & type: Strict & args: Arguments
		  & (fields: Bindings | '{' & items: Elements & '}')?
		  => @(ExpressionParser.Made(type, args, fields, items, context.Here(parserSpan).Reach))
		| "new" & type: Strict & when @(type is { IsArray: false }) on fail "Expected a type that is not an array."
		  & (fields: Bindings | '{' & items: Elements & '}')
		  => @(ExpressionParser.Made(type, [], fields, items, context.Here(parserSpan).Reach))
		| "typeof" & '(' & type: Strict & ')' => @(Expression.Constant(type, typeof(Type)))

	Indices : @Expression[]
		= '[' & first: Expression & (',' & rest: Expression)* & ']'
		=> @(ExpressionParser.Listed(first, rest))

	// The guard is the declaration: it runs while the text is read, which is the only
	// moment this grammar has in the order it is written — and `parserSpan` is where it
	// was read, which is the only thing that can say later which block it belongs to.
	Parameter : @ParameterExpression
		= type: Type & name: Identifier & when @(context.Takes(type, name, parserSpan)) on fail "Expected a parameter name not taken before."
		=> @(context.Named(name, parserSpan))

	// ── A block, which is an expression like any other ──────────────────────────

	// `Expression.Block` yields the value of its last expression, so this one does too:
	// statements, and then the expression the block is worth. C# writes that as `return`
	// and both are here — a `return` is a jump out of the whole lambda, as it is in C#,
	// and a trailing expression is the block's own value, as it is in the API.
	//
	// The guard at the end records the extent, which is what a name written inside it
	// resolves against. It runs while the text is read (§8.1); a `=>` would be too late,
	// because a use inside the block is built before the block is.
	//
	// The lines are read one way whether or not a `;` ends them. Written as statements and then
	// an optional expression, the last expression was read twice whenever no `;` followed it —
	// once as a statement that found no `;`, and again as the block's value — and so was every
	// block inside it: a lambda whose body ends with a value, nested in another one, cost twice
	// what the one inside it did. An expression line is read once, and a `;` or the closing brace
	// after it is what lets it stand.
	Block : @Expression
		= '{' & lines: Line* & '}'
		& when @(context.Scoped(parserSpan))
		=> @(context.Block(lines, parserSpan, null))

	// One line of a block: a statement, or the expression the block is worth, which nothing but
	// the closing brace may follow. Either is one of the block's lines to `Expression.Block`, which
	// is worth its last whatever that is, so nothing more is said of it.
	//
	// The last of the three ways after an expression never matches, since the one before it would
	// have: it is there so that a refusal at that place names the closing brace, as it did when
	// the block read its value apart. A lookahead refuses without a word.
	Line : @Expression on fail "Expected a statement or '}'."
		= s: Unexpressed                      => @(s)
		| e: Expression & (';' | ?='}' | '}') => @(e)

	Statement : @Expression
		= s: Unexpressed       => @(s)
		| s: Expression & ';'  => @(s)

	// Every statement but an expression and its `;`, which `Line` reads apart.
	//
	// An `if` here is a statement, and a `;` after one whose last branch is a bare expression
	// is that branch's own: `if (c) x = 1; else x = 2;`. `If` hands that `;` back rather than
	// reading it, because where a value is wanted it belongs to what follows; the guard asks
	// whether the `if` just read ended so (`If`, below).
	Unexpressed : @Expression
		= s: Simple                                          => @(s)
		| s: Block                                           => @(s)
		| s: If & (when @(context.Bare(parserSpan)) & ';')?  => @(s)
		| s: Control                                         => @(s)

	// The statements that are no expression and hold no other statement: a declaration, a
	// `return`, a jump. Each ends with its own `;`.
	Simple : @Expression
		= s: Local             => @(s)
		| s: InferredUnsettled => @(s)
		| s: Inferred          => @(s)
		| s: Return            => @(s)
		| s: Jump & ';'        => @(s)

	Local : @Expression
		= type: Type & name: Identifier & when @(context.Declare(type, name, parserSpan)) on fail "Expected a name not declared before."
		& '=' & value: Value & ';'
		=> @(ExpressionParser.Assigned(context.Named(name, parserSpan), value))

	// The same declaration with its type left to the initializer. The difference is when the
	// name is recorded: a written type is recorded before the initializer is read, which is
	// the order the API wants — `Expression.Variable` is handed a type at the declaration —
	// and `var` has nothing to hand over until the initializer is a tree, so it is recorded
	// after. A guard's `parserSpan` runs from where the rule began (§4.1) and not from where
	// the guard stands, so both record the same position and a name declared either way is
	// visible over the same extent.
	//
	// What the order does change is whether a name can see itself: `int x = x;` reads and
	// `var x = x;` does not, which is C#'s answer to each.
	//
	// A rule of its own rather than an alternative of `Local`, because a capture only some
	// alternatives make is nullable in every guard of the rule (§4.2): written there, the
	// `type` of the form above would have to be checked for null in a guard that cannot
	// receive one. Two rules, two sets of captures, and neither says anything about the other.
	//
	// `var` is contextual here as it is in C#, and nothing reserves it. `Local` is read
	// first, so a real type named `var` still wins; a text may still call a variable `var`;
	// and what tells the two apart is a guard over the word, which is all a contextual
	// keyword has ever been.
	//
	// The guard asks everything that tells this declaration from the two others that begin with
	// the same words, before the initializer is read: where `var` is a type, `Local` reads it, as
	// C# does; where the body is read before its lambda has types, `InferredUnsettled` does. Asked
	// only after the initializer, as they were, a declaration the other refused at its end — a
	// missing `;` — was read again here, and every declaration nested in its initializer with it.
	Inferred : @Expression
		= inferred: Word & when @(inferred == "var" && !context.Unsettled(parserSpan) && !context.Typed(inferred, parserSpan)) on fail "Expected a type."
		& name: Identifier & '=' & value: Value & ';'
		& when @(ExpressionParser.Inferable(value) && context.Declare(value.Type, name, parserSpan)) on fail "Expected a new name with a value of a known type."
		=> @(ExpressionParser.Implied(context.Named(name, parserSpan), value))

	// `var` in the body of a lambda whose parameters say no types, while that body is read
	// before they have them (`Untyped`). `Inferred` asks what the initializer is worth, and a
	// guard is handed what it names built: `n * 2` over an `n` with no type yet is worth nothing
	// and cannot be built. So this reads the initializer without naming it and declares the
	// name the way the parameters are declared, an `object` standing in. Nothing it makes is
	// kept — the body is read again once the types are known, and there this refuses at its
	// first guard and `Inferred` reads the declaration. A rule of its own for the reason
	// `Inferred` is one.
	InferredUnsettled : @Expression
		= inferred: Word & when @(inferred == "var" && context.Unsettled(parserSpan) && !context.Typed(inferred, parserSpan)) on fail "Expected a type."
		& name: Identifier & '=' & Value & ';'
		& when @(context.Declare(typeof(object), name, parserSpan)) on fail "Expected a name not declared before."
		=> @(Expression.Empty())

	Return : @Expression = "return" & value: Value & ';'
	                     => @(context.Return(value, parserState, parserMarks))

	// ── The statements that carry a body, and so end without a semicolon ────────
	//
	// An `if` with an `else` is worth what its branches are worth, so it is a `Primary` as
	// well as a statement and `int n = if (c) 1 else 2;` reads. `?:` is the same factory
	// and does not replace it: a branch there is an expression, and this one takes a
	// statement, which is where a block with declarations in it can go.
	//
	// The rest are void. The API would type a loop too — a `Loop` whose break label
	// carries a value is worth one — but only a loop with no ordinary way out can have it,
	// since the ordinary way out would have to carry one as well, and C# has no `break`
	// that does. A `switch` here is C#'s statement, likewise.

	// Where a value is expected and a block or an `if` may stand: an initializer, a
	// `return`, the branch of an `if`.
	//
	// **Two routes to one construct is what makes a parse exponential**, and this rule is
	// the answer to it. A `Block` that is both a statement and a `Primary` is read once as
	// each — at every level of a nest of them — and so is an `if` that is both a statement
	// and a `Primary`. Written that way, a chain of three `else if`s took 1.6 seconds and a
	// nest of five braces took 428 ms, both doubling and worse per level. Reachable one way
	// only, with the value positions naming them here, both are too fast to measure.
	Value : @Expression on fail "Expected an expression."
		= b: Block => @(b) | c: IfValue => @(c) | c: Control => @(c) | e: Expression => @(e)

	// An `if` where a value is wanted: the one rule an `if` is read by in both places, and the
	// guards asking what it is here (`If`, below) — whether it is a value at all, and whether
	// the `;` after it is its own. A rule of its own so that `Value` only hands on what its ways
	// built, as it did before the two were one.
	IfValue : @Expression
		= c: If & when @(context.Valued(parserSpan)) on fail "Expected a value after 'else', not a declaration."
		& (when @(context.Owns(parserSpan)) & ';')?
		=> @(c)

	// A loop and a switch stand under a mark of their own (§7.8), and so does everything read
	// inside them: that is how a `break` finds what it leaves, and the construct finds the same
	// label, since it is built under the same mark. `for` places its own, after its initializer.
	Control : @Expression
		= c: Try                                           => @(c)
		| c: While            with state @(Reading.Loop)   => @(c)
		| c: DoWhile          with state @(Reading.Loop)   => @(c)
		| c: For                                           => @(c)
		| c: Foreach          with state @(Reading.Loop)   => @(c)
		| c: ForeachUnsettled with state @(Reading.Loop)   => @(c)
		| c: ForeachInferred  with state @(Reading.Loop)   => @(c)
		| c: Switch           with state @(Reading.Switch) => @(c)

	// An `if`, in either of the two places it may stand, read once.
	//
	// The two places read it differently. As a statement its branches are statements:
	// `if (c) x = 1; else x = 2;`. Where a value is wanted the branches are values first, so that
	// the `;` after `else 0` in `int n = if (c) 1 else 0;` is the declaration's, and the
	// statement's reading is taken only where the value's finds no `else`, or no value after one.
	// Written as two rules, one per place, an `if` in a value position read its branch once as a
	// value and, where that failed, again as a statement: an `if` as that branch, an expression,
	// and everything nested in either, so a nest of them cost two or three times a level.
	//
	// Of a text both readings take, they take the same branches, and differ only at the end: a
	// `;` right after a last branch that is a bare expression is the branch's own in a statement,
	// and in a value only where the statement's reading was the one taken. So this rule reads the
	// text once, leaves that `;` unread, and says how it ended; the place takes the `;` where it
	// is the `if`'s (`Unexpressed`, `IfValue`), and a value position asks whether the text is a
	// value at all (`Valued`). A guard at the end of each way records that (`Trails`, `Closes`,
	// `Stands`, and the branch's own in `Otherwise`), and the guards after an inner `if` ask it
	// before anything else is read.
	//
	// The ways are told apart by the first token of the branch: a block or a loop, an `if`, or
	// neither. Where it is neither, one of the `Simple` statements is tried first and then an
	// expression, which only a `;` or an `else` after it lets stand: a text both read — `var x =
	// 1;` where `var` is also a variable — is the statement's, and the expression's reading of it
	// is followed by neither. An `else` after the branch is followed by a value where the value's
	// reading is taken (a branch without `;`, an inner `if` that is a value), and by a statement's
	// branch otherwise (`Stands`).
	If : @Expression
		= "if" & '(' & test: Expression & ')'
		& ( then: Simple & (otherwise: Standing | Closed)
		  | (then: Block | then: Control) & (otherwise: Valuing | Closed)
		  | then: If
		    & ( when @(context.Valued(parserSpan) && context.Owns(parserSpan)) & ';'
		        & (otherwise: Valuing | Closed)
		      | when @(context.Valued(parserSpan)) & otherwise: Valuing
		      | when @(!context.Valued(parserSpan)) & otherwise: Standing
		      | when @(context.Bare(parserSpan)) & ';' & (otherwise: Standing | Closed)
		      | Closed)
		  | then: Expression
		    & ( ';' & (otherwise: Standing | Closed)
		      | otherwise: Valuing))
		=> @(otherwise is null
		       ? Expression.IfThen(test, ExpressionParser.Unchained(then))
		       : ExpressionParser.Branched(test, then, otherwise))

	// An `else` and its branch, where the value's reading of the `if` is taken (`Valuing`), and
	// where the statement's is (`Standing`, whose `;` after a bare expression is the `if`'s own
	// wherever it stands).
	Valuing : @Expression = "else" & o: Otherwise => @(o)

	// An `if` that ends with no `else`, or with a branch that is no bare expression: a rule of its own
	// so that the guard saying so is written once. It reads nothing, so where it is asked is where
	// the `if` ends.
	Closed = when @(context.Closes(parserSpan, false))

	Standing : @Expression = "else" & o: Otherwise & when @(context.Stands(parserSpan)) => @(o)

	// The branch after an `else`, which is a statement where one was written and an expression
	// where one was: C# only has the first, and the second is what `int n = if (c) 1 else 2;`
	// needs. A `Simple` statement is tried first, as a statement's branch tries it; a value's
	// branch tries the expression first, and the two differ only on a text both read, where the
	// expression's reading is followed by what no value position takes. `Shadowed` says whether
	// this was such a text, and an `if` ending so is a statement only.
	Otherwise : @Expression
		= shadowed: Shadowed & s: Simple & when @(context.Closes(parserSpan, shadowed)) => @(s)
		| b: Block & Closed                                                             => @(b)
		| c: If                                                                         => @(c)
		| c: Control & Closed                                                           => @(c)
		| e: Expression & when @(context.Trails(parserSpan))                           => @(e)

	// Whether an expression reads the beginning of the statement that follows: a name a
	// variable has, a member of a type, or a static member a `using static` brought in. It is
	// what an expression begins with where a declaration does, and builds nothing. Both ways
	// read nothing, and the second only where the first refused: an optional that matched
	// nothing would have handed on no value at all.
	Shadowed : @bool = ?=Heads => @(true) | ?!Heads => @(false)

	// The three beginnings `Shadowed` asks about, each the beginning an expression reads with the
	// same question: `Name`'s, `Primary`'s type before a member, and a static member's. A recognizer
	// that builds nothing, so what its guards ask about is the text it read.
	Heads
		= ?!Keyword & Word
		& ( when @(context.Binds(parserText, parserSpan))
		  | ('.' & NameOnly & when @(context.Nests(parserSpan)))* & when @(context.TypeAhead(parserText, parserSpan)) & '.' & NameOnly
		  | when @(context.Statics() && context.Reads(parserText, parserSpan)))

	// Which loop a `break` belongs to is the same question a name asks — which block is it
	// written in — and it is answered the same way: the guard records the extent while the
	// text is read, and the jump looks it up when it is built. It has to be that way round
	// here too, because a `break` is built before the loop that holds it.
	While : @Expression
		= "while" & '(' & test: Expression & ')' & body: Statement
		=> @(Expression.Loop(
			Expression.Condition(
				test, body, Expression.Break(context.Exit(parserState, parserMarks)), typeof(void)),
			context.Exit(parserState, parserMarks),
			context.Again(parserState, parserMarks)))

	// `Expression.Loop`'s own continue label stands at the top of the body, which is where
	// C# puts it for a `while` and not where it puts it for a `do`: there it goes to the
	// test. So this one places the label itself, with `Expression.Label`, and leaves the
	// loop's own continue unused.
	DoWhile : @Expression
		= "do" & body: Statement & "while" & '(' & test: Expression & ')' & ';'
		=> @(Expression.Loop(
			Expression.Block(
				body,
				Expression.Label(context.Again(parserState, parserMarks)),
				Expression.Condition(
					test,
					Expression.Empty(),
					Expression.Break(context.Exit(parserState, parserMarks)),
					typeof(void))),
			context.Exit(parserState, parserMarks)))

	// A `for` is a scope as well as a loop — `int i = 0` belongs to it and not to what is
	// around it — so it records the scope, and the block that holds the initializer is what
	// declares the variable the initializer assigns. The loop is what follows the
	// initializer, and it alone stands under the mark: an initializer is no part of what a
	// `break` may leave, as it is not in C#.
	For : @Expression
		= "for" & '(' & init: Statement & loop: ForLoop with state @(Reading.Loop)
		& when @(context.Scoped(parserSpan))
		=> @(context.Block(new[] { init }, parserSpan, loop))

	ForLoop : @Expression
		= test: Expression & ';' & step: Expression & ')' & body: Statement
		=> @(Expression.Loop(
			Expression.Condition(
				test,
				Expression.Block(body, Expression.Label(context.Again(parserState, parserMarks)), step),
				Expression.Break(context.Exit(parserState, parserMarks)),
				typeof(void)),
			context.Exit(parserState, parserMarks)))

	// A `foreach` is a scope and a loop like a `for`, and what it declares belongs to it. The
	// API has no node for one, so the host writes out what C# lowers it to — the enumerator,
	// the test, the assignment that begins each turn, and the disposal.
	//
	// The name is recorded before the source is read here and after it in the rule below, for
	// the reason `Local` and `Inferred` are two rules: a written type is known where it is
	// written, and `var` is not known until the source is a tree with an element type to ask
	// for. Two rules rather than two alternatives of one, because a capture only some
	// alternatives make is nullable in every guard of the rule (§4.2).
	//
	// The two forms with `var` ask in their first guard what `Inferred` asks, for the reason it
	// does: the source and the body were otherwise read again by the next of the three whenever
	// one refused the text past them.
	Foreach : @Expression
		= "foreach" & '(' & type: Type & name: Identifier
		& when @(context.Declare(type, name, parserSpan)) on fail "Expected a name not declared before."
		& "in" & source: Expression & ')' & body: Statement
		& when @(context.Scoped(parserSpan))
		=> @(context.Block(
			[], parserSpan,
			ExpressionParser.Iterated(
				context.Named(name, parserSpan), source, body,
				context.Exit(parserState, parserMarks), context.Again(parserState, parserMarks))))

	ForeachInferred : @Expression
		= "foreach" & '(' & inferred: Word & when @(inferred == "var" && !context.Unsettled(parserSpan) && !context.Typed(inferred, parserSpan)) on fail "Expected a type."
		& name: Identifier & "in" & source: Expression & ')'
		& when @(ExpressionParser.Yielded(source) is { } item && context.Declare(item, name, parserSpan)) on fail "Expected a new name over a sequence of a known item type."
		& body: Statement
		& when @(context.Scoped(parserSpan))
		=> @(context.Block(
			[], parserSpan,
			ExpressionParser.Iterated(
				context.Named(name, parserSpan), source, body,
				context.Exit(parserState, parserMarks), context.Again(parserState, parserMarks))))

	// The same where the source is not worth anything yet, for the reason `InferredUnsettled`
	// is: the element type is asked of a source built over parameters that have no type, so
	// the name stands as an `object` until the body is read again. The loop still records its
	// scope, since what is declared inside it is looked up by it.
	ForeachUnsettled : @Expression
		= "foreach" & '(' & inferred: Word & when @(inferred == "var" && context.Unsettled(parserSpan) && !context.Typed(inferred, parserSpan)) on fail "Expected a type."
		& name: Identifier & "in" & Expression & ')'
		& when @(context.Declare(typeof(object), name, parserSpan)) on fail "Expected a name not declared before."
		& Statement
		& when @(context.Scoped(parserSpan))
		=> @(Expression.Empty())

	// A `switch` is what a `break` may name besides a loop, and C# says so — a `break` in a
	// case leaves the switch and not the loop around it. So it stands under a mark of its own
	// and puts the label the jumps go to after itself.
	Switch : @Expression
		= "switch" & '(' & value: Expression & ')' & '{' & cases: Case* & fallback: Fallback? & '}'
		=> @(Expression.Block(
			Expression.Switch(typeof(void), value, fallback, null, ExpressionParser.Against(cases, value.Type)),
			Expression.Label(context.Exit(parserState, parserMarks))))

	// One body under any number of labels: `case 1: case 2:` and `case 1 or 2:` are both one
	// case with two tests, which is the one shape the API has for them.
	Case : @SwitchCase
		= labels: Label+ & body: Statement+
		=> @(Expression.SwitchCase(Expression.Block(body), ExpressionParser.Labelled(labels)))

	Label : @Label = "case" & tests: Pattern & ':' => @(new Label(tests))

	Fallback : @Expression = "default" & ':' & body: Statement+ => @(Expression.Block(body))

	// An arm of `x switch { … }`: what the value is held against, and what the switch is
	// worth when it matches. `_` is the arm that matches anything, and `null` tests say so.
	// It is tried first, since `_ => 0` is what `Untyped` reads as a lambda.
	Arm : @Arm
		= Discard & "=>" & body: Expression => @(new Arm(null, body))
		| tests: Pattern & "=>" & body: Expression => @(new Arm(tests, body))

	// A pattern is constants joined by `or`, which is as much of C#'s patterns as is read:
	// no `not`, no relation, no type, no `when`.
	Pattern : @Expression[] on fail "Expected a pattern."
		= first: Constant & (Or & rest: Constant)* => @(ExpressionParser.Listed(first, rest))

	// `_` and `or` are words of a pattern and names anywhere else, so neither is a token the
	// lexer makes: each is a name read here and held to its spelling. Made tokens, they were
	// listed among what every expression may begin with.
	Discard : @string = w: Identifier & when @(w == "_") on fail "Expected '_'."  => @(w)
	Or      : @string = w: Identifier & when @(w == "or") on fail "Expected 'or'." => @(w)

	// A bare name that ends the pattern is read as the name before `Untyped` can take it for
	// a lambda's parameter: `limit => 1` in an arm is a constant and an arrow, not a lambda.
	// A name followed by a name can only be `limit or …`, since nothing else puts two names
	// side by side; asked as a name so that the lookahead holds no guard.
	Constant : @Expression = n: Known & ?=("=>" | ':' | Identifier) => @(n) | e: Binary => @(e)

	Jump : @Expression
		= "break"                     => @(Expression.Break(context.Exit(parserState, parserMarks)))
		| "continue"                  => @(Expression.Continue(context.Again(parserState, parserMarks)))
		| "throw" & value: Expression => @(ExpressionParser.Thrown(value))
		| "throw"                     => @(Expression.Rethrow())

	// Three shapes and one reading of each part: the handlers are read once, whether or not
	// a `finally` follows them. Written as three alternatives, the two that begin with
	// handlers read them twice over a `try` that has no `finally` — the first alternative
	// reads every handler, asks for `finally`, is refused, and the second reads them again.
	// The three factories are behind one, which asks what is there; the bodies are blocks and
	// so are worth something, which `TryCatch` requires them to agree on.
	Try : @Expression
		= "try" & body: Block
		& (handlers: Catch+ & ("finally" & final: Block)? | "finally" & final: Block)
		=> @(ExpressionParser.Tried(body, handlers, final))

	// The caught variable belongs to the handler and not to what is around it, so the
	// `catch` records a scope of its own — the `(` it is declared in stands outside the
	// handler's block, and without this the block around the `try` would claim it.
	Catch : @CatchBlock
		= "catch" & '(' & type: Type & name: Identifier
		& when @(context.Declare(type, name, parserSpan)) on fail "Expected a name not declared before." & ')' & body: Block
		& when @(context.Scoped(parserSpan))
		=> @(Expression.Catch(context.Named(name, parserSpan), body))

	// ── The operators: C#'s ladder, one rule per level of precedence (§4.3) ─────
	//
	// Read this section from the bottom up and it is the table out of the C# spec, in
	// order and with nothing skipped between a name and `?:`. Every level is left
	// recursive, which is where the associativity is — `10 - 3 - 2` is `(10 - 3) - 2` —
	// except the two C# groups to the right, which are written right recursive.

	Expression : @Expression on fail "Expected an expression." = e: Assignment => @(e)

	// C# puts assignment lowest of all and groups it to the right, and its left side is a
	// unary expression rather than any expression at all — `a + b = c` is not one. Here it
	// is narrower still, and deliberately: a name, a member of a name, or an element of
	// one. Written as `Unary`, each of these eleven alternatives would read a whole operand
	// before finding out it is not the one, and an operand may be a block — which made a
	// lambda with two braces in it take longer to read than there is time.
	Assignment : @Expression
		// Each compound form names the assignment the API has for it and the operator it
		// stands for: C#'s `x op= y` is `x = (T)(x op y)`, which is the node the API has only
		// where the operator's own type is the target's.
		= target: Target & "+="  & value: Assignment       => @(ExpressionParser.AddAssign       (target, value, parserState))
		| target: Target & "-="  & value: Assignment       => @(ExpressionParser.SubtractAssign  (target, value, parserState))
		| target: Target & "*="  & value: Assignment       => @(ExpressionParser.MultiplyAssign  (target, value, parserState))
		| target: Target & "/="  & value: Assignment       => @(ExpressionParser.ArithmeticAssign(Expression.DivideAssign, Expression.Divide, target, value, parserState))
		| target: Target & "%="  & value: Assignment       => @(ExpressionParser.ArithmeticAssign(Expression.ModuloAssign, Expression.Modulo, target, value, parserState))
		| target: Target & "&="  & value: Assignment       => @(ExpressionParser.IntegralAssign  (Expression.AndAssign, Expression.And, target, value, parserState))
		| target: Target & "|="  & value: Assignment       => @(ExpressionParser.IntegralAssign  (Expression.OrAssign, Expression.Or, target, value, parserState))
		| target: Target & "^="  & value: Assignment       => @(ExpressionParser.IntegralAssign  (Expression.ExclusiveOrAssign, Expression.ExclusiveOr, target, value, parserState))
		| target: Target & "<<=" & value: Assignment       => @(ExpressionParser.ShiftAssign     (Expression.LeftShiftAssign, Expression.LeftShift, target, value, parserState))
		| target: Target & ">>=" & value: Assignment       => @(ExpressionParser.ShiftAssign     (Expression.RightShiftAssign, Expression.RightShift, target, value, parserState))
		| target: Target & '=' & ?!'=' & value: Assignment => @(ExpressionParser.Assigned        (target, value))

		// An element is written to by the plain `=` alone, and it is read once: as the operand
		// it is, after which a `=` says it was a target. Read as a target first, as it was, an
		// index that found no `=` after it was read again as an operand — twice a level, so
		// `a[a[a[0]]]` twenty-four deep, a text C# accepts, took nine seconds; before that,
		// eleven alternatives each read it, and `a[a[a[a[0]]]] = 1` took most of a second.
		// Whether what was read is an element of a name and nothing more is what the guard
		// asks, of the one way that reads one (`Postfix`), so `a[0][1] = 1`, `(a)[0] = 1` and
		// `b + a[0] = 1` are refused where they always were. The lookahead keeps the guard
		// off every operand that no `=` follows. And the guard is handed only what its own
		// condition names — `parserSpan` and `context` — never the operand: nothing of it is
		// built to run a guard that only asks whether *something* is being written.
		| operand: Conditional & (?='=' & when @(context.Writes(parserSpan)) on fail "Expected something that can be assigned to." & '=' & ?!'=' & value: Assignment)?
		  => @(value is null ? operand : ExpressionParser.Assigned(context.Here(parserSpan).Written(operand), value))

	// What may be written to. An element is read one way and written another — `ArrayIndex`
	// answers with a value and `ArrayAccess` with a place — and which is wanted is decided
	// by where it stands, which is a thing the grammar knows and the API does not.
	// The member is an optional tail rather than a second alternative: written as two, the
	// name is read once for each and so is every alternative of `Assignment` that begins
	// with this. One reading is the same language here because a member begins with '.',
	// which a name cannot contain.
	// The guard is what lets an assignment read its target before it knows which operator
	// follows: `s.Trim()` is read here as `s` and a member `Trim` on the way to finding out
	// it is a call, and a construction that threw for a name that is not a property would
	// only work because it runs after the parse. What the guard asks is what the
	// construction is about to do, so the two cannot drift.
	Target : @Expression
		= n: Name & ('.' & member: Identifier)? & when @(ExpressionParser.Has(n, member, context.Reach)) on fail "Expected a known member."
		=> @(member is null ? n : ExpressionParser.Member(n, member, context.Here(parserSpan).Reach))

	// `?:` groups to the right and its condition is one level tighter, so `a ?? b ? c : d`
	// is `(a ?? b) ? c : d` and `a ? b : c ? d : e` is `a ? b : (c ? d : e)`.
	//
	// **The tail is optional rather than the whole thing being two alternatives**, and that
	// is the difference between this parser and one that cannot be used. Written as
	// `test: Coalesce & '?' & … | c: Coalesce`, each of these two rules reads its operand
	// once to look for an operator that is usually not there and once more to hand it on —
	// so each doubles per level of nesting, and the two of them together multiplied the
	// cost of a parenthesis by four. `(((0 + 1) + 1) + 1)` nine deep, sixty-eight
	// characters, took **thirty seconds**; with the tail optional it takes 0.39 ms.
	//
	// The left-recursive levels below never had this: §4.3 folds them, and a fold reads its
	// operand once by construction. These two are the only right-associative ones, which is
	// why they are the only two that were written this way.
	Conditional : @Expression
		= test: Coalesce & ('?' & then: Conditional & ':' & otherwise: Conditional)?
		  => @(ExpressionParser.Chosen(test, then, otherwise, context))

	Coalesce : @Expression
		= left: Binary & ("??" & right: Coalesce)?
		  => @(ExpressionParser.Coalesced(left, right))

	// C#'s ladder, from `||` down to `*`, as one rule with the strengths written down
	// (§4.3.1) rather than as ten rules stacked on one another. The language and the tree
	// are the same either way; what is not the same is what it costs to reach an operand.
	// Written as levels there are ten calls and ten first-set tests between an assignment
	// and a name, every one of them for every operand a text has — measured at 94
	// nanoseconds a parenthesis against a hand-written parser's 30, which is the whole of
	// what the two differed by (docs/internal/next.md).
	//
	// Three of the alternatives need a word about the character they begin with. `|` and
	// `&` each begin a two-character operator one level out, and the lookahead is what
	// tells them apart — cheaper than letting `a || b` be read as `a | (| b)` and unwound
	// by backtracking, and clearer about why it is not. `>` is the same and earns more:
	// the shift is a level tighter, so without the lookahead `a >> b` reads as `a > (> b)`.
	//
	// And the shift is written as two `>` glued rather than as one `">>"`, which is what
	// lets `List<List<int>>` close two argument lists with the same two characters C#
	// closes them with. A literal `">>"` is a token, and a token cannot be half spent: the
	// type argument list wants one `>` and would be handed a shift. Written this way there
	// is no `>>` for the lexer to make, `~` says the two stand with nothing between them,
	// and `a > > b` is refused exactly as C# refuses it.
	// A run of operators is a loop too, and an operator of the host's may give back a type one level deeper than
	// its operand, so what each gives back is held to the reading's `MaxDepth` (State.Within), as a chain's step is.
	Binary : @Expression on fail "Expected an expression."
		= left: Binary & "||" &         right: Binary <<  1 => @(context.Within(ExpressionParser.Logical(Expression.OrElse, left, right)))
		| left: Binary & "&&" &         right: Binary <<  2 => @(context.Within(ExpressionParser.Logical(Expression.AndAlso, left, right)))
		| left: Binary & '|'  & ?!'|' & right: Binary <<  3 => @(context.Within(ExpressionParser.Integral(Expression.Or, left, right)))
		| left: Binary & '^'  &         right: Binary <<  4 => @(context.Within(ExpressionParser.Integral(Expression.ExclusiveOr, left, right)))
		| left: Binary & '&'  & ?!'&' & right: Binary <<  5 => @(context.Within(ExpressionParser.Integral(Expression.And, left, right)))
		| left: Binary & "==" &         right: Binary <<  6 => @(context.Within(ExpressionParser.Equality(Expression.Equal, left, right)))
		| left: Binary & "!=" &         right: Binary <<  6 => @(context.Within(ExpressionParser.Equality(Expression.NotEqual, left, right)))
		| left: Binary & "is" &         type:  Tested <<  7 => @(context.Within(Expression.TypeIs(left, type)))
		| left: Binary & "as" &         type:  Tested <<  7 => @(context.Within(Expression.TypeAs(left, type)))
		| left: Binary & "<=" &         right: Binary <<  7 => @(context.Within(ExpressionParser.Relational(Expression.LessThanOrEqual, left, right)))
		| left: Binary & ">=" &         right: Binary <<  7 => @(context.Within(ExpressionParser.Relational(Expression.GreaterThanOrEqual, left, right)))
		| left: Binary & '<'  & ?!'<' & right: Binary <<  7 => @(context.Within(ExpressionParser.Relational(Expression.LessThan, left, right)))
		| left: Binary & '>'  & ?!'>' & right: Binary <<  7 => @(context.Within(ExpressionParser.Relational(Expression.GreaterThan, left, right)))
		| left: Binary & '<' ~ '<' &    right: Binary <<  8 => @(context.Within(ExpressionParser.Shift(Expression.LeftShift, left, right)))
		| left: Binary & '>'  ~ '>' &   right: Binary <<  8 => @(context.Within(ExpressionParser.Shift(Expression.RightShift, left, right)))
		| left: Binary & '+'  &         right: Binary <<  9 => @(context.Within(ExpressionParser.Add(left, right, parserState)))
		| left: Binary & '-'  &         right: Binary <<  9 => @(context.Within(ExpressionParser.Subtract(left, right, parserState)))
		| left: Binary & '*'  &         right: Binary << 10 => @(context.Within(ExpressionParser.Multiply(left, right, parserState)))
		| left: Binary & '/'  &         right: Binary << 10 => @(context.Within(ExpressionParser.Arithmetic(Expression.Divide, left, right)))
		| left: Binary & '%'  &         right: Binary << 10 => @(context.Within(ExpressionParser.Arithmetic(Expression.Modulo, left, right)))

		// C#'s `x switch { … }`, standing where C# puts it: over a unary and under the ladder,
		// so `a * b switch { … }` switches on `b` and `-x switch { … }` on `-x`. The tail is
		// optional on the operand rather than a level of its own, for the reason the ladder
		// gives: a level is a call for every operand, and nearly none of them is a switch.
		//
		// `x with { … }` stands at the same level in C#, after the switch, and may follow
		// itself: `r with { A = 1 } with { B = 2 }`. Another optional tail for the same reason.
		| u: Unary & ("switch" & '{' & first: Arm & (',' & rest: Arm)* & ','? & '}')? & changes: Change*
		  => @(ExpressionParser.Copied(first is { } head ? ExpressionParser.Matched(u, head, rest, context) : u, changes, context.Here(parserSpan).Reach))

	// `++` and `--` before `+` and `-`, so that `--x` is one operator and not two, and over
	// a name for the same reason assignment is: they write to what they read.
	Unary : @Expression
		= "++" & target:  Name  => @(Expression.PreIncrementAssign(target))
		| "--" & target:  Name  => @(Expression.PreDecrementAssign(target))
		| '-'  & operand: Unary => @(ExpressionParser.Negate(operand, parserState))
		| '+'  & operand: Unary => @(ExpressionParser.Arithmetic(Expression.UnaryPlus, operand))
		| '!'  & operand: Unary => @(ExpressionParser.Not(operand))
		| '~'  & operand: Unary => @(ExpressionParser.Integral(Expression.OnesComplement, operand))

		// A cast is told from a parenthesized expression by what stands inside it. A keyword
		// type is no name, and a name is a type only where `NamedType`'s guard finds one —
		// which is the question C# needs a rule of its own for, asked of the host while the
		// text is read: `(Exception)e` is a cast, and `(e)` is a parenthesis.
		| '(' & type: Type & ')' & operand: Unary => @(ExpressionParser.Cast(operand, type, parserState))
		| p: Postfix => @(p)

	// Everything written after an operand rather than before it. Left recursive, which is
	// what makes `a.b.c(d)[0]` one chain read once — §4.3 reads the operand at the head of
	// it and then folds the suffixes on, rather than starting over for each.
	//
	// Which method a name means is C#'s overload resolution, and `Called` is that. The API's
	// own, inside `Expression.Call`, takes an argument only of its parameter's exact type or
	// assignable to it by reference: `Math.Sqrt(x)` over an `int` finds nothing there, and
	// `Console.WriteLine(s)` finds two and refuses both.
	//
	// A chain is a loop as well, and a step of it may give back a type one level deeper than its target —
	// `.Select(x => new[] { x })` written again and again — so what each step gives back is held to the
	// reading's `MaxDepth` (State.Within).
	Postfix : @Expression
		= target: Postfix & '.' & member: Identifier & args: Arguments => @(context.Within(context.Here(parserSpan).Calling(target, member, args)))
		| target: Postfix & '.' & member: Identifier                   => @(context.Within(ExpressionParser.Member(target, member, context.Here(parserSpan).Reach)))

		// An index is a list, so a two-dimensional array and an indexer of two arguments are
		// both written without another rule.
		| target: Postfix & at: Indices => @(context.Within(ExpressionParser.Indexed(target, at, context.Here(parserSpan).Reach)))

		// `?.`, which reads the rest of the chain rather than one step of it. In C# the guard
		// protects everything written after it — `a?.b.c` is `a == null ? null : a.b.c` and
		// not `(a == null ? null : a.b).c`, which would read `.c` off a null — and a fold
		// builds as it goes, so by the time `.c` is reached `a?.b` is already a tree. So the
		// tail is read as data and handed over whole, and `Chained` builds it inside the test.
		| target: Postfix & chain: Guarded => @(context.Within(ExpressionParser.Chained(target, chain, context.Here(parserSpan))))

		// An element of a name, which is the one element `Assignment` writes to: read here with
		// its name, as a head of its own, so that what it was is known where a `=` follows. The
		// only way to read one — `Primary` takes no name a `[` follows, and no static member of
		// a name the text declared — so an index that is never closed is read once, and not
		// here and again as a suffix of the fold above.
		| target: Name & at: Indices & (?='=' & when @(context.Indexes(parserSpan)))?
		  => @(ExpressionParser.Indexed(target, at, context.Here(parserSpan).Reach))

		| target: Name & args: Arguments => @(ExpressionParser.Invoked(target, args))

		// A bare name that calls: a method a `using static` brought into reach. AFTER the way
		// above, which is what gives C's answer — a local delegate called as `f(x)` is called
		// even where a `using static` offers an `f` that would fit — and the ordering is the
		// whole of the rule, so nothing here asks about locals.
		//
		// A way of its own and not that one widened: `Name` answers with a variable, and a group
		// of methods is no value. Nothing is invented to stand for one.
		//
		// The guard stands BEFORE the arguments are read, and that is not tidiness. Written after
		// them, a name that calls nothing read `(-2)` before refusing, and the furthest refusal a
		// text earned moved to the end of it: `() => Abs(-2)` was refused at the `(` and became
		// starved at the close. A guard that can answer from the name alone is asked there.
		//
		// And a guard that reads NOTHING stands first, before the word: a text with no
		// `using static` in it cannot reach this way at all, and the whole of it should cost such
		// a text a field read. Without that it cost one more way tried at every identifier there
		// is — 5% of a text of four hundred plain terms, which is every text that names no
		// method.

		| target: Name & "++" => @(Expression.PostIncrementAssign(target))
		| target: Name & "--" => @(Expression.PostDecrementAssign(target))
		| p: Primary          => @(p)

		// LAST of the ways, and that is a measurement rather than a preference: every identifier
		// a text writes is tried against every way here, and standing before `Primary` this one
		// cost 5% of a text of four hundred plain terms — 20 ns an identifier for a way that such
		// a text can never take. After it, a name that reads as anything at all never reaches
		// here, and what does reach here would otherwise have been refused.
		| when @(context.Statics())
		& ?!Keyword & called: Word & when @(context.Calls(called, parserSpan)) on fail "Expected a method that can be called here." & args: Arguments
		  => @(context.Calling(called, args))

	// One step of a chain, said rather than built: which member, the arguments where it is a
	// call, the indices where it is an index, and whether a `?` stands before it.
	//
	// A guard is written with two tokens and not one. A lexer takes the longest match, so a
	// `"?."` of its own would swallow the `?` and the point of `.5` in `x ? .5 : 1`, where
	// the point belongs to the number. Read apart, that reads as C# reads it, and the only
	// thing the two spellings disagree about — `a ? . b : c` — is no C# at all.
	Step : @Step
		= '?' & '.' & member: Identifier & args: Arguments? => @(new Step(member, args, null, true))
		| '?' & at: Indices                                 => @(new Step(null, null, at, true))
		| '.' & member: Identifier & args: Arguments?       => @(new Step(member, args, null))
		| at: Indices                                       => @(new Step(null, null, at))

	// A guarded step and every step written after it, which belong to it: the guard protects
	// all of them, so all of them have to arrive together and unbuilt.
	//
	// The repetition is here, behind a rule of its own, and not in `Postfix` beside the
	// guard. Written there it is drawn into the fold that makes `Postfix` left recursive —
	// the loop that reads one suffix per turn — and `steps` comes back as the one step that
	// turn read rather than as the list of them.
	Guarded : @Step[]
		= '?' & '.' & member: Identifier & args: Arguments? & steps: Step*
		  => @(ExpressionParser.Chain(new Step(member, args, null, true), steps))
		| '?' & at: Indices & steps: Step*
		  => @(ExpressionParser.Chain(new Step(null, null, at, true), steps))

	// The raw strings, as two values: a plain one is a string, and every other form an
	// interpolated string, holes or none.
	RawLiteral : @InterpolatedText
		= l: RawByHand        => @(l)
		| l: RawInterpolated3 => @(l) | l: RawInterpolated4 => @(l) | l: RawInterpolated5 => @(l)
		| l: RawDoubled3      => @(l) | l: RawDoubled4      => @(l) | l: RawDoubled5      => @(l)

	Primary : @Expression
		= "new" & type: Type & '[' & size: Expression & ']'
		  => @(context.Within(Expression.NewArrayBounds(type, size)))
		// `new int[] { … }`: the `[]` is the array type's own — `Type` reads it as one token,
		// the lexer taking the longest match — and the braces are what tell this from a
		// constructor. Over kinds a rule's answer stands (§4), so `Type` is not asked to give
		// the `[]` back for a `"[]"` written here; the guard asks for an array type instead.
		| "new" & type: Type & when @(type is { IsArray: true }) on fail "Expected an array type."
		  & '{' & (first: Expression & (',' & rest: Expression)* & ','?)? & '}'
		  => @(context.Within(Expression.NewArrayInit(
		       type.GetElementType()!,
		       ExpressionParser.Converted(ExpressionParser.Listed(first, rest), type.GetElementType()!))))
		// An initializer is written after the constructor's own arguments, and which of the
		// two it is is what stands inside the braces: `Name = value` sets a member, and an
		// expression is an element to add. Both are one optional tail rather than three
		// alternatives, for the reason `Conditional` gives above — three alternatives read
		// the arguments three times before finding out which they are, and the arguments
		// hold whole expressions. Nine nested `new`s took a second that way.
		//
		// The parentheses may be left out when an initializer follows, which is C#'s rule:
		// `new List<int> { 448 }` is `new List<int>() { 448 }`. Not on their own — `new T` with
		// neither tail is no constructor call here, as it is none in C#. Not of an array type
		// either, whose braces are the array initializer's above — both the reading `Strict`
		// rather than `Type`, which `Instanced` says why, and both of it below.
		| made: Instanced     => @(made)
		| made: ImplicitArray => @(made)
		| made: TargetNew     => @(made)

		// A type, then something of it. Told from `a.b` by the guard inside `NamedType`,
		// which is the same question C# answers with a section of its own — a dotted name
		// is a type where it names one, and an expression where it does not. A keyword that
		// names a type is one too, so `string.Concat(a, b)` and `int.Parse(s)` read as
		// `Math.Max(a, b)` does: `Core` is the keywords and then `NamedType`.
		// The arguments are an optional tail rather than a second alternative: written as
		// two, the type and the member are read once for each, and a dotted type name is
		// not cheap to read. One reading is the same language because arguments begin with
		// '(', which nothing at the end of a member name can be.
		| type: Core & '.' & member: Identifier & args: Arguments?
		  => @(args is null
		       ? ExpressionParser.StaticMember(type, member, context.Here(parserSpan).Reach)
		       : ExpressionParser.Called(type, member, args, context.Here(parserSpan).Reach))

		// §7.8, and the one thing in this language that changes what a construction builds
		// without changing anything about what is read. The operand is an ordinary
		// expression, read by the ordinary rules; the mark stands over it and the
		// arithmetic below asks what it stands under.
		| "checked"   & '(' & inner: Expression with state @(Reading.Checked)   & ')' => @(inner)
		| "unchecked" & '(' & inner: Expression with state @(Reading.Unchecked) & ')' => @(inner)

		// `Expression.Default` is the API's own word for it. Only the written form: C# types a
		// bare `default` by what it stands against, and target typing is the pass this
		// language does not make.
		| "default" & '(' & type: Type & ')' => @(Expression.Default(type))

		// The name as written, which is what C# answers with — the last part of it, so
		// `nameof(s.Length)` is "Length". Nothing is looked up: C# requires the name to mean
		// something and refusing here would need a guard that asks what a member is before
		// the operand it is on is built, which is the one question a guard cannot ask (§8.1).
		| "nameof" & '(' & head: Identifier & ('.' & part: Identifier)* & ')'
		  => @(Expression.Constant(ExpressionParser.Last(head, part)))

		| l: Inner with state @(Reading.Lambda) => @(l)

		| u: Untyped => @(u)

		// A parenthesis and a tuple, read as ONE way and told apart by what follows the first
		// expression. `(a)` is the expression `a`; `(a, b)` is a `ValueTuple` of the two; a name
		// written on an element is read and then refused, in words about the name rather than
		// about the colon or about a name nothing declares.
		//
		// Written as three ways — one per form, as it was between 5bfa7b7b and this — each began
		// `'(' & Expression` and each read the whole of what followed before failing at its own
		// tail. Nothing was shared, so a `(` that is never closed cost three times what the next
		// one in cost: `(int x) => ((((x` allocated 17 KB at four parentheses and 296 MB at
		// twelve. Measured by taking one way away, the base is exactly the number of ways that
		// open `'(' & Expression`: one is flat, two is ×2.00, three is ×2.95 (2026-09-24). This
		// is the `(A+)*` shape of D57 with the repetition spelled as alternatives, and the cure
		// is the same one: read the shared beginning once. A rule of its own so that `later`
		// is the only member of it gathered onto the stack of strings: beside `nameof`'s
		// `part` in this rule, the immediate carrier would have to keep the two apart, which
		// it does not, and the grammar would go back to the tape.
		| b: Parenthesised => @(b)

		// The suffixed and prefixed forms first: ordered choice would otherwise read `1L`
		// as the `1` of an `int` and leave the letter to whatever comes next, and only
		// backtracking would find its way here (§11). Reals before integers for the same
		// reason, so that `1.5`, `1e5` and `0x1F` are each read whole rather than as a
		// number and something the parse then has nowhere to put.
		| token: Decimals => @(Expression.Constant(decimal.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture)))
		| token: Doubles  => @(Expression.Constant(double. Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture)))
		| token: Floats   => @(Expression.Constant(float.  Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture)))
		| token: Real     => @(Expression.Constant(double. Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture)))

		// An integer is the first of `int`, `uint`, `long` and `ulong` that holds it, and a
		// suffix strikes some of them off the list. Which one that is depends on the value,
		// which is a question about the digits rather than the text, so `Integer` answers
		// it — one alternative per way of writing a number, and not one per type it may be.
		| token: UnsignedLong(Hex) => @(ExpressionParser.Integer(token, 16, unsigned: true,  wide: true))
		| token: SignedLong(Hex)   => @(ExpressionParser.Integer(token, 16, unsigned: false, wide: true))
		| token: Unsigned(Hex)     => @(ExpressionParser.Integer(token, 16, unsigned: true,  wide: false))
		| token: Hex               => @(ExpressionParser.Integer(token, 16, unsigned: false, wide: false))

		| token: UnsignedLong(Bin) => @(ExpressionParser.Integer(token, 2,  unsigned: true,  wide: true))
		| token: SignedLong(Bin)   => @(ExpressionParser.Integer(token, 2,  unsigned: false, wide: true))
		| token: Unsigned(Bin)     => @(ExpressionParser.Integer(token, 2,  unsigned: true,  wide: false))
		| token: Bin               => @(ExpressionParser.Integer(token, 2,  unsigned: false, wide: false))

		| token: UnsignedLong(Dec) => @(ExpressionParser.Integer(token, 10, unsigned: true,  wide: true))
		| token: SignedLong(Dec)   => @(ExpressionParser.Integer(token, 10, unsigned: false, wide: true))
		| token: Unsigned(Dec)     => @(ExpressionParser.Integer(token, 10, unsigned: true,  wide: false))
		| token: Dec               => @(ExpressionParser.Integer(token, 10, unsigned: false, wide: false))

		| token: Verbatim  => @(Expression.Constant(token))
		| token: Str       => @(Expression.Constant(token))
		| token: Char      => @(Expression.Constant(token[0]))

		// Its holes are read here, each over its own window of the text, by the publication
		// below — this reading's own, whichever carrier it is — with the levels of `MaxDepth`
		// the readings around it left (State.NestedLimits).
		| literal: Interpolated         => @(ExpressionParser.Interpolation(literal, context.Here(parserSpan), LimitedTry_DotGram_ParseHole))
		| literal: VerbatimInterpolated => @(ExpressionParser.Interpolation(literal, context.Here(parserSpan), LimitedTry_DotGram_ParseHole))
		| literal: RawLiteral           => @(ExpressionParser.Interpolation(literal, context.Here(parserSpan), LimitedTry_DotGram_ParseHole))

		| "true"  => @(Expression.Constant(true))
		| "false" => @(Expression.Constant(false))

		// One node, and not a fresh constant each time: C# types `null` by where it stands,
		// and the conversions tell the literal from an `object` that happens to be null by
		// which node it is.
		| "null"  => @(ExpressionParser.Null)

		// Not before a `[`: an element of a name is `Postfix`'s own head.
		| n: Name & ?!'[' => @(n)

		// A bare name that is a static member a `using static` brought into reach. LAST, after the
		// name a text declared, which is C#'s order; and behind a guard that reads nothing, so a
		// text without the directive never reaches the word.
		| when @(context.Statics())
		& ?!Keyword & read: Word & when @(context.Reads(read, parserSpan)) on fail "Expected a known name."
		  => @(context.Read(read))

	// `( … )` read once whichever of its forms it turns out to be, as `Primary` says above.
	// A tuple's elements are a repetition and no level of the reading, and its type nests one level for every
	// seven of them (the eighth element is a tuple of the rest), so its type is held to `MaxDepth` (State.Within).
	Parenthesised : @Expression
		= '(' & (named: Identifier & ':')? & first: Expression
		  & (',' & (later: Identifier & ':')? & rest: Expression)* & ')'
		  => @(context.Within(ExpressionParser.Bracketed(first, rest, named, later)))

	// The guard is what makes this rule readable speculatively, which it has to be: an
	// assignment reads its target as a name before it knows which operator follows, and
	// `Math.Max(x, 1)` reads `Math` as one before `NamedType` gets a look. A `=>` that
	// threw for a name the next alternative reads perfectly well would only work because
	// it runs after the parse; a `when` refuses while it is being read, which is what the
	// rule means anyway — a name is a name where something declares it.
	//
	// A word with `=>` after it is no name here, and is not asked about: it is the parameter of
	// a lambda, which is about to declare it. Asked — an assignment's target is read before
	// anything else an expression could begin with — it was written down as a name nothing
	// declares, and the furthest such name is what a refused text is answered with: any
	// mistake after such a lambda, in its body or lines later, was told as "nothing named 'a'
	// is declared here", of a parameter declared right there.
	Name : @Expression = ?!Keyword & name: Word & ?!"=>" & when @(context.Knows(name, parserSpan)) on fail "Expected a known name."
	                   => @(context.Named(name, parserSpan))

	// The same where a `=>` after it is no lambda's: the constant an arm of a switch holds its
	// value against, `limit => 20`.
	Known : @Expression = ?!Keyword & name: Word & when @(context.Knows(name, parserSpan)) on fail "Expected a known name."
	                    => @(context.Named(name, parserSpan))

	// Internal, like everything below: what a scope has is `Parse`, `TryParse` and
	// `Compile`, which make the reading's state themselves.
	internal parse Lambda as ParseLambda

	// What a hole of an interpolated string is read with: an expression over a window of
	// the text, demanding no end (§6.3). `Assignment` and not `Expression`, which only hands
	// it on and is collapsed into it wherever it is called — so `Lambda`'s machine holds
	// `Assignment` and never `Expression`, and publishing the latter compiled the whole
	// expression grammar a second time. Private: nothing but this grammar reads a hole.
	private positional parse Assignment as ParseHole

	// And the body of a lambda whose parameters say no types, read again once they have one.
	private positional parse HeldBody as ParseBody
	""", Lexical = true, Carrier = GramCarrier.Immediate, ConstructionsMayThrow = true, MaxDepth = int.MaxValue)]

// The same grammar with every construction run after the parse is accepted, on the tape
// (§6.5). It is here to be measured and to be held against the reading above: the two must
// answer alike on every input, which is what CarrierAgreementTests and ExpressionCarrierTests
// ask. Compiled in the fixture only, as the comment above the grammar says.
#if DOTGRAM_EL_TAPE
[GramParserVariant("Tape", Carrier = GramCarrier.Deferred)]
#endif
// What a text names is looked up by reflection over whatever types the scope reaches, and the tree
// is built with generic instantiations and array types nobody wrote down: the trimmer cannot see
// either. Said on the class, so that every entry point warns where an application calls it, at
// publish time, rather than failing at run time. Under Native AOT what the application kept still
// works; what it did not keep is a name the text cannot find (README, "Native AOT and trimming").
[RequiresUnreferencedCode(Trimming)]
[RequiresDynamicCode(Aot)]
public static partial class ExpressionParser
{
	internal const string Trimming =
		"The expression language finds the types and members a text names by reflection: under trimming, " +
		"those the application does not otherwise keep are not found.";

	internal const string Aot =
		"The expression language builds trees with generic instantiations and array types chosen at run time: " +
		"under Native AOT, one not compiled ahead of time is not available, and Compile without an assembly " +
		"cannot find its caller.";

#if DOTGRAM_EL_TAPE
	// Declared here so that it is internal: a reading for the tests and the yardstick, and
	// no part of what a scope is given (docs/syntax.md §6.6).
	internal static partial class Tape
	{
	}
#endif

	// ParseLambda and TryParseLambda are generated here.

	/// <summary>Reads the text as a lambda over an expression tree.</summary>
	/// <exception cref="FormatException">
	/// The text is not this language, or names what is not there: a variable nothing
	/// declares, a namespace a `using` names, a type or a member.
	/// </exception>
	/// <exception cref="InvalidOperationException">
	/// It is this language and means nothing in it — an operator its operands do not
	/// support, a call no overload fits or two fit equally, a name two `using`s both give,
	/// a `?:` whose branches meet in no type. In C#'s words where the rule is C#'s, and in
	/// <c>System.Linq.Expressions</c>' own where it is the API that refuses.
	/// </exception>
	/// <exception cref="ArgumentException">
	/// The same, where the API calls it an argument: a value assigned to what cannot hold
	/// it, a condition that is not a <c>bool</c>.
	/// </exception>
	/// <exception cref="OverflowException">
	/// An integer too large for any integral type, which C# refuses as well (CS1021).
	/// </exception>
	/// <remarks>
	/// What a text may name is what C# written in the calling assembly could: public types,
	/// and that assembly's internal ones and their internal members. Which assembly that is,
	/// is asked of the call itself — which is why this is never inlined into its scope, and
	/// why it is asked here and not further in, where the frame asked about would be this
	/// class's own.
	/// </remarks>
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static LambdaExpression Parse(string text)
	{
		return Parse(text, ResolutionScope.Around(Assembly.GetCallingAssembly()));
	}

	/// <summary>
	/// Reads the text as a lambda over an expression tree, with names looked up as the given
	/// assembly's own compilation would see them: the assembly and what it references.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The same as <c>Parse(text, ResolutionScope.Around(caller))</c>. Before 0.2 this form looked
	/// in everything the process had loaded, which is neither what C# does nor something a caller
	/// could reason about.
	/// </para>
	/// <para>
	/// <see cref="Parse(string)"/> asks the call itself who is calling, and that question is a stack crawl:
	/// ~296 ns, which is a quarter of the shortest parse there is. A scope reading many texts
	/// asks it once instead — <c>typeof(Whatever).Assembly</c> costs about 7 ns, and a static
	/// field holding it about 3 — and hands the answer to each reading.
	/// </para>
	/// <para>
	/// What is handed over is not only a saving. The assembly is what decides which internal
	/// types and members a text may name, so naming another one here reads the text with that
	/// assembly's reach rather than the scope's.
	/// </para>
	/// </remarks>
	public static LambdaExpression Parse(string text, Assembly caller)
	{
		return Parse(text, ResolutionScope.Around(caller ?? throw new ArgumentNullException(nameof(caller))));
	}

	/// <summary>
	/// Reads the text as a lambda over an expression tree, with names looked up in the given scope.
	/// </summary>
	public static LambdaExpression Parse(string text, ResolutionScope scope)
	{
		return Parse(text, scope, null);
	}

	/// <summary>The same, read for a place that already says what the lambda is to give back.</summary>
	/// <remarks>
	/// C# reads a switch expression whose arms meet in no type of their own by converting every
	/// arm to what the place it stands in asks for, and the outermost lambda's place is the
	/// delegate it is being compiled to — which <see cref="Compile{TDelegate}(string, Assembly)"/>
	/// knows before the text is read and <see cref="Parse(string, Assembly)"/> never does.
	/// Without a target, such a switch is refused exactly as it was before there was any target
	/// typing at all.
	/// </remarks>
	static LambdaExpression Parse(string text, ResolutionScope scope, Type? target, Type? delegated = null)
	{
		var limits = Limits;
		var state  = new State(scope) { Text = text, Target = target, Delegated = delegated, Limits = limits };
		Match<LambdaExpression> match;

		try
		{
			match = LimitedTry_DotGram_ParseLambda(limits, text, state);
		}
		catch (Exception thrown) when (IsRefusal(thrown) && state.Overread is { } overread)
		{
			// What refused after the limit was passed is the limit's doing, whichever
			// construction it reached first.
			throw new FormatException(overread, thrown);
		}

		if (match.IsSuccess && state.Overread is null)
			return match.Value!;

		// A name nothing declares is refused by `Name`'s guard like anything else, and what
		// the parser then says is that it wanted an expression here. It is the state that
		// knows why, so where the parse ended exactly where a name was refused, it is the
		// state that says it.
		throw new FormatException(state.Refused() ?? match.Error!);
	}

	/// <summary>
	/// Reads the text as a lambda over an expression tree, as <see cref="Parse(string)"/> does,
	/// answering with a failed match where that would throw.
	/// </summary>
	/// <remarks>
	/// <para>
	/// For everything <see cref="Parse(string)"/> would throw for, and not only for text that is not
	/// this language: a name nothing declares, a member the type does not have, an operator
	/// its operands do not support. A scope holding text somebody typed cannot tell those
	/// from a mistake in the syntax before asking, and should not need a second way of
	/// being told.
	/// </para>
	/// <para>
	/// Where the text was read and the tree it asked for could not be built,
	/// <c>Position</c> is zero: the whole text was read, and the factory that refused it
	/// does not say where.
	/// </para>
	/// </remarks>
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static Match<LambdaExpression> TryParse(string text)
	{
		return TryParse(text, ResolutionScope.Around(Assembly.GetCallingAssembly()));
	}

	/// <summary>
	/// Reads the text as a lambda over an expression tree, answering with a failed match rather
	/// than throwing, with names looked up as the given assembly's own compilation would see them:
	/// the assembly and what it references.
	/// </summary>
	/// <remarks>
	/// What that assembly decides, and what asking the call for it costs, is written under
	/// <see cref="Parse(string, Assembly)"/>.
	/// </remarks>
	public static Match<LambdaExpression> TryParse(string text, Assembly caller)
	{
		return TryParse(text, ResolutionScope.Around(caller ?? throw new ArgumentNullException(nameof(caller))));
	}

	/// <summary>
	/// Reads the text as a lambda over an expression tree, answering with a failed match rather
	/// than throwing, with names looked up in the given scope.
	/// </summary>
	public static Match<LambdaExpression> TryParse(string text, ResolutionScope scope)
	{
		var limits = Limits;
		var state  = new State(scope) { Text = text, Limits = limits };
		Match<LambdaExpression> match;

		try
		{
			match = LimitedTry_DotGram_ParseLambda(limits, text, state);
		}
		catch (Exception thrown) when (IsRefusal(thrown))
		{
			// Where the construction that refused was written, and 0 where nothing recorded one
			// — which is what this said of every refusal before anything did. A reading whose
			// lambdas went past what they may be read again is refused for that, below.
			if (state.Overread is null)
				return Match<LambdaExpression>.Failed(
					Outcome.NoMatch, thrown.Message, state.Where < 0 ? 0 : state.Where, null, null);

			// Never returned: the limit's own refusal below takes its place.
			match = Match<LambdaExpression>.Failed(Outcome.NoMatch, thrown.Message, 0, null, null);
		}

		// Refused where the reading that went past the limit begins, whatever the parse made of
		// the rest of the text after it.
		if (state.Overread is { } overread)
			return Match<LambdaExpression>.Failed(Outcome.NoMatch, overread, state.RefusedAt, null, null);

		return match.IsSuccess || state.Refused() is not { } refused
			? match
			: Match<LambdaExpression>.Failed(Outcome.NoMatch, refused, state.RefusedAt, null, null);
	}

	/// <summary>Whether an exception is the text being refused, as against a defect here.</summary>
	/// <remarks>
	/// The four <see cref="Parse(string)"/> documents, and not the null checks every helper in this
	/// class makes: an <c>ArgumentNullException</c> is this class handing itself nothing,
	/// which no text can cause and an answer would hide.
	/// </remarks>
	static bool IsRefusal(Exception thrown)
	{
		return thrown is FormatException or InvalidOperationException or OverflowException ||
		thrown is ArgumentException and not ArgumentNullException;
	}

	/// <summary>
	/// Reads the text as a lambda and compiles it to a delegate of type <typeparamref name="TDelegate"/>,
	/// with names looked up as C# written in the calling assembly would see them.
	/// </summary>
	/// <remarks>
	/// Where the two halves meet a scope: what the text declares has to match what the
	/// delegate takes, and <c>Expression.Lambda</c> is what says so — in a message naming
	/// both, which is better than anything this could invent. What the body is worth is
	/// converted to what the delegate returns, as C# converts a lambda's body, so
	/// `(int x) => x` is a <c>Func&lt;int, long&gt;</c> as well.
	/// </remarks>
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static TDelegate Compile<TDelegate>(string text)
		where TDelegate : Delegate
	{
		return Compile<TDelegate>(text, ResolutionScope.Around(Assembly.GetCallingAssembly()));
	}

	/// <summary>
	/// Reads the text as a lambda and compiles it to a delegate of type <typeparamref name="TDelegate"/>,
	/// with names looked up as the given assembly's own compilation would see them: the assembly
	/// and what it references.
	/// </summary>
	/// <remarks>
	/// What that assembly decides, and what asking the call for it costs, is written under
	/// <see cref="Parse(string, Assembly)"/>.
	/// </remarks>
	public static TDelegate Compile<TDelegate>(string text, Assembly caller)
		where TDelegate : Delegate
	{
		return Compile<TDelegate>(text, ResolutionScope.Around(caller ?? throw new ArgumentNullException(nameof(caller))));
	}

	/// <summary>
	/// Reads the text as a lambda and compiles it to a delegate of type <typeparamref name="TDelegate"/>,
	/// with names looked up in the given scope.
	/// </summary>
	public static TDelegate Compile<TDelegate>(string text, ResolutionScope scope)
		where TDelegate : Delegate
	{
		var returns = typeof(TDelegate).GetMethod("Invoke")!.ReturnType;
		var lambda  = Parse(text, scope, returns == typeof(void) ? null : returns, typeof(TDelegate));
		var body    = returns == typeof(void) ? lambda.Body : Converted(lambda.Body, returns);

		return (TDelegate)Lambda(typeof(TDelegate), body, lambda.Parameters, null).Compile();
	}

	/// <summary>What a piece of the text is being read under — the grammar's `state` (§7.8).</summary>
	/// <remarks>
	/// One type for the whole grammar, which is what §7.8 asks: a second concern would be
	/// more values here rather than a second declaration, and what tells two concerns apart
	/// is that a reader of one walks past the values of the other. <see cref="Checked"/>
	/// asks for the arithmetic that throws on overflow; <see cref="Unchecked"/> asks for
	/// the arithmetic that wraps, and exists so that it can be asked for again inside a
	/// `checked` that already stands over it.
	///
	/// The second concern is where a jump goes: <see cref="Loop"/>, <see cref="Switch"/> and
	/// <see cref="Lambda"/> stand over what is read inside each, and a <c>break</c>, a
	/// <c>continue</c> or a <c>return</c> leaves the nearest it may, told apart from others of
	/// its kind by where each was placed (`parserMarks`).
	/// </remarks>
	internal enum Reading
	{
		Checked,
		Unchecked,
		Loop,
		Switch,
		Lambda,
	}

	/// <summary>Whether the nearest mark that speaks about overflow says to check it.</summary>
	/// <remarks>
	/// Read from the end, which is the nearest, and stopping at the first value of this
	/// concern rather than at the first value: that is what lets a mark about something
	/// else stand between a `checked` and the arithmetic under it without hiding it. C#'s
	/// default is unchecked, and so is the answer where nothing says otherwise.
	/// </remarks>
	static bool Checked(ReadOnlySpan<Reading> reading)
	{
		for (var i = reading.Length - 1; i >= 0; i--)
			switch (reading[i])
			{
				case Reading.Checked   : return true;
				case Reading.Unchecked : return false;
			}

		return false;
	}

	// The eight nodes `System.Linq.Expressions` has two of. Written here rather than in the
	// grammar for the reason everything else in this class is: the grammar says what a `+`
	// is, in the word every language uses for it, and the host says what a `+` turns into
	// here. A conditional written eight times into the notation would have said the same
	// thing worse, and would have put a C# question — which overload — where a reader is
	// looking for the shape of an expression.

	/// <remarks>
	/// And the one of them that means something else over text: a `+` with a string on
	/// either side is concatenation, which C# compiles to <c>string.Concat</c> and the API has
	/// no operator for.
	/// </remarks>
	internal static Expression Add(Expression left, Expression right, ReadOnlySpan<Reading> reading)
	{
		Operated(left, right);

		return Joined(left, right) ?? Arithmetic(Checked(reading) ? Expression.AddChecked : Expression.Add, left, right);
	}

	internal static Expression Subtract(Expression left, Expression right, ReadOnlySpan<Reading> reading)
	{
		Operated(left, right);

		return Arithmetic(Checked(reading) ? Expression.SubtractChecked : Expression.Subtract, left, right);
	}

	internal static Expression Multiply(Expression left, Expression right, ReadOnlySpan<Reading> reading)
	{
		Operated(left, right);

		return Arithmetic(Checked(reading) ? Expression.MultiplyChecked : Expression.Multiply, left, right);
	}

	/// <remarks>
	/// `-2147483648` is the <c>int</c> it looks like, though `2147483648` alone is a
	/// <c>uint</c>, and `-9223372036854775808` is a <c>long</c> in the same way: C# reads
	/// each as one literal where it stands after a minus, and they are the only two
	/// constants that have to be read that way to be written at all.
	///
	/// Any other literal with a minus before it is folded into a constant as well, because
	/// that is what C# calls it: `sbyte s = -1` converts only because `-1` is a constant
	/// that fits. And a <c>uint</c> is negated as the <c>long</c> C# makes of it.
	/// </remarks>
	internal static Expression Negate(Expression operand, ReadOnlySpan<Reading> reading)
	{
		Operated(operand, null);

		if (operand is ConstantExpression { Value: var value })
		{
			if (value is 2147483648u)
				return Expression.Constant(int.MinValue);

			if (value is 9223372036854775808ul)
				return Expression.Constant(long.MinValue);

			if (Negative(value) is { } negative)
				return Expression.Constant(negative);
		}

		Func<Expression, UnaryExpression> make = Checked(reading) ? Expression.NegateChecked : Expression.Negate;

		if (Operand(_negatables, operand, null) is { } type)
			return make(Implicitly(operand, type)!);

		Typeless(operand, null);

		return make(operand);
	}

	/// <summary>A constant's negation, or null where it has none of its own type.</summary>
	static object? Negative(object? value)
	{
		return value switch
		{
			int number when number != int.MinValue => -number,
			long number when number != long.MinValue => -number,
			float number => -number,
			double number => -number,
			decimal number => -number,
			_ => null,
		};
	}

	/// <remarks>
	/// A cast is where the difference is most visible and least like the others: `(byte)300`
	/// is 44 unchecked and throws checked, and neither is an error the C# compiler would
	/// have caught here — the value is not a constant until the tree is compiled.
	///
	/// A value with no type of its own — a `new(…)` that leaves it out, a switch or a `?:` whose
	/// branches meet in none — is typed by the cast, as C# types it: `(Box)new()` is a
	/// <c>Box</c>.
	/// </remarks>
	internal static Expression Cast(Expression operand, Type type, ReadOnlySpan<Reading> reading)
	{
		if (operand is Targetless targetless)
			return targetless.Built(type);

		return ReferenceEquals(operand, Null) && CanBeNull(type) ? Expression.Constant(null, type)
		: Formattable(operand, type) is { } formattable ? formattable
		: Checked(reading) ? Expression.ConvertChecked(operand, type)
		: Expression.Convert(operand, type);
	}

	/// <summary>`throw value`: an exception, which is what a value with no type of its own is typed as.</summary>
	/// <remarks>C#'s `throw new();` constructs an <c>Exception</c>, typed by the throw.</remarks>
	internal static Expression Thrown(Expression value)
	{
		if (value is null)
			throw new ArgumentNullException(nameof(value));

		return Expression.Throw(value is Targetless targetless ? targetless.Built(typeof(Exception)) : value);
	}

	internal static Expression AddAssign(Expression target, Expression value, ReadOnlySpan<Reading> reading)
	{
		return Compound(
			Checked(reading) ? Expression.AddAssignChecked : Expression.AddAssign,
			Add(target, value, reading), target, reading);
	}

	internal static Expression SubtractAssign(Expression target, Expression value, ReadOnlySpan<Reading> reading)
	{
		return Compound(
			Checked(reading) ? Expression.SubtractAssignChecked : Expression.SubtractAssign,
			Subtract(target, value, reading), target, reading);
	}

	internal static Expression MultiplyAssign(Expression target, Expression value, ReadOnlySpan<Reading> reading)
	{
		return Compound(
			Checked(reading) ? Expression.MultiplyAssignChecked : Expression.MultiplyAssign,
			Multiply(target, value, reading), target, reading);
	}

	/// <summary>A compound assignment whose operator is arithmetic and has no checked form.</summary>
	internal static Expression ArithmeticAssign(
		Func<Expression, Expression, BinaryExpression> assign, Func<Expression, Expression, BinaryExpression> make,
		Expression target, Expression value, ReadOnlySpan<Reading> reading)
	{
		return Compound(assign, Arithmetic(make, target, value), target, reading);
	}

	/// <summary>A compound assignment whose operator is bitwise.</summary>
	internal static Expression IntegralAssign(
		Func<Expression, Expression, BinaryExpression> assign, Func<Expression, Expression, BinaryExpression> make,
		Expression target, Expression value, ReadOnlySpan<Reading> reading)
	{
		return Compound(assign, Integral(make, target, value), target, reading);
	}

	/// <summary>A compound assignment whose operator is a shift.</summary>
	internal static Expression ShiftAssign(
		Func<Expression, Expression, BinaryExpression> assign, Func<Expression, Expression, BinaryExpression> make,
		Expression target, Expression value, ReadOnlySpan<Reading> reading)
	{
		return Compound(assign, Shift(make, target, value), target, reading);
	}

	/// <summary>C#'s <c>x op= y</c>, which is <c>x = (T)(x op y)</c>.</summary>
	/// <remarks>
	/// The API's own node where the operator came out in the target's type over the target
	/// itself — `a += 5` over an `int` is <c>AddAssign</c>, as it always was. Where it did not
	/// — a <c>byte</c>, which C#'s arithmetic reads as an <c>int</c>, or a string, which it
	/// concatenates — the cast back is written out, checked where a `checked` stands over it.
	/// Reading the target twice is safe, because a target here is a name or a member of one.
	/// </remarks>
	static Expression Compound(
		Func<Expression, Expression, BinaryExpression> assign, Expression computed, Expression target,
		ReadOnlySpan<Reading> reading)
	{
		return computed is BinaryExpression binary && binary.Left == target && binary.Type == target.Type &&
		binary.Method?.DeclaringType != typeof(string)
			? assign(target, binary.Right)
			: Expression.Assign(target, computed.Type == target.Type ? computed : Cast(computed, target.Type, reading));
	}

	// ── An interpolated string ──────────────────────────────────────────────────

	/// <summary>One piece of an interpolated string: text as it reads, or a hole where it stands.</summary>
	/// <remarks>
	/// A hole is a window of the input and not its text. The expression in it is read over
	/// that window, where every name keeps the position it has in the text — which is what
	/// finds a lambda's parameter from inside a string. <see cref="Text"/> is null for a hole.
	/// </remarks>
	internal readonly record struct Segment(string? Text, int At, int Length, string? Format)
	{
		/// <summary>Text, standing for itself.</summary>
		public static Segment Of(string text)
		{
			return new(text, 0, 0, null);
		}

		/// <summary>A hole, and where in the input its expression stands.</summary>
		public static Segment Hole(int at, int length)
		{
			return new(null, at, length, null);
		}

		/// <summary>The same hole, with the format written after its colon.</summary>
		public Segment Formatted(string? format)
		{
			return this with { Format = format };
		}
	}

	/// <summary>An interpolated string as the lexer measured it: its pieces, and the text they stand in.</summary>
	internal readonly record struct InterpolatedText(Segment[] Parts, string Input);

	/// <summary>A lambda's body, as it was built.</summary>
	/// <remarks>
	/// Nothing is done here, and that is the point: a rule whose every way hands on what it
	/// read is folded into its callers, and `Body` has to stay a rule, so that the machine
	/// reading a lambda holds it and a body can be read again there on its own.
	/// </remarks>
	internal static Expression Body(Expression value)
	{
		return value;
	}

	/// <summary>A parameter written with no type: its name, and where it was written.</summary>
	internal readonly record struct Awaited(string Name, int At)
	{
		/// <summary>The parameters of either form, as one list.</summary>
		public static Awaited[] Of(Awaited? one, Awaited? first, Awaited[]? rest)
		{
			return one is { } only
				? [only]
				: first is { } head
					? [head, .. rest ?? []]
					: [];
		}
	}

	/// <summary>Where a lambda's body stands in the text, which is all that is kept of it until it can be built.</summary>
	internal readonly record struct Held(int At, int Length);

	static readonly MethodInfo FormatOne   = typeof(string).GetMethod(nameof(string.Format), [typeof(string), typeof(object)])!;
	static readonly MethodInfo FormatTwo   = typeof(string).GetMethod(nameof(string.Format), [typeof(string), typeof(object), typeof(object)])!;
	static readonly MethodInfo FormatThree = typeof(string).GetMethod(nameof(string.Format), [typeof(string), typeof(object), typeof(object), typeof(object)])!;
	static readonly MethodInfo FormatMany  = typeof(string).GetMethod(nameof(string.Format), [typeof(string), typeof(object[])])!;

	/// <summary>An interpolated string, lowered the way C# lowers one inside an expression tree.</summary>
	/// <remarks>
	/// <para>
	/// C# builds such a string with a handler that is a <c>ref struct</c>, which no tree can
	/// hold, so in a lambda converted to a tree it calls <c>string.Format</c> instead: a
	/// constant where there is no hole, the overloads of one, two and three arguments, and an
	/// array past that. So does this.
	/// </para>
	/// <para>
	/// Each hole is read by <paramref name="read"/> over its window, with the limits the readings
	/// around it left (<see cref="State.NestedLimits"/>). The lexer ended the window where
	/// C#'s lexer ends one — at the colon standing at its top. A conditional written there
	/// without brackets is therefore cut in half, and is refused in C#'s words (CS8361). What is
	/// left of the window after the expression is its alignment, or nothing.
	/// </para>
	/// </remarks>
	internal static Expression Interpolation(
		InterpolatedText literal, State context, Func<ParserLimits?, string, int, int, State, Match<Expression>> read)
	{
		var (parts, input) = literal;

		if (parts is null || input is null)
			throw new ArgumentNullException(nameof(literal));

		if (read is null)
			throw new ArgumentNullException(nameof(read));

		var format    = new StringBuilder();
		var arguments = new List<Expression>();
		var counted   = false;

		foreach (var part in parts)
		{
			if (part.Text is { } text)
			{
				format.Append(text.Replace("{", "{{").Replace("}", "}}"));
				continue;
			}

			// A string built again reads its holes again, and a string in one of its holes is
			// built once for every reading of that hole: each build of a string with holes is
			// one reading for State.Reread, however many holes it has. Its characters are not
			// counted: strings nested in holes are read again a level at a time, as deep as they
			// are written, which costs the square of the depth and no more.
			if (!counted)
			{
				context.Reread(part.At, 0, input.Length);
				counted = true;
			}

			// What a hole is read with is the reading's own state, so what that says of the last
			// `if` read is put back after it (State.Ended). The hole is a level of the nesting,
			// which the reading of the string, a lexeme to it, never sees (State.EnterInner).
			var ended = context.Ended;
			Match<Expression> match;

			context.EnterInner();

			try
			{
				match = read(context.NestedLimits(), input, part.At, part.Length, context);
			}
			catch (InsufficientExecutionStackException refusal) when (State.IsDepthRefusal(refusal))
			{
				throw context.Restated(refusal);
			}
			finally
			{
				context.LeaveInner();
				context.Ended = ended;
			}

			if (!match.IsSuccess && context.Overread is { } overread)
				throw new FormatException(overread);

			if (!match.IsSuccess)
			{
				var cut = part.Format is not null &&
					match.Position >= part.At + part.Length &&
					input.IndexOf('?', part.At, part.Length) >= 0;

				throw new FormatException(cut
					? "A conditional expression cannot be used directly in a string interpolation because " +
						"the ':' ends the interpolation. Parenthesize the conditional expression."
					: match.Error + " at " + match.Position.ToString(CultureInfo.InvariantCulture));
			}

			var value = match.Value!;

			if (value.Type == typeof(void))
				throw new InvalidOperationException("An expression of type 'void' cannot be interpolated.");

			format.Append('{').Append(arguments.Count.ToString(CultureInfo.InvariantCulture));

			var rest = input.Substring(part.At + match.Length, part.Length - match.Length).Trim();

			if (rest.Length > 0)
			{
				// The window ended at the colon, so a conditional stood there cut in half, and
				// the expression read is its condition alone.
				if (rest[0] == '?' && part.Format is not null)
					throw new FormatException(
						"A conditional expression cannot be used directly in a string interpolation because " +
						"the ':' ends the interpolation. Parenthesize the conditional expression.");

				if (rest[0] != ',' ||
					!int.TryParse(rest.Substring(1).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var width))
				{
					throw new FormatException(
						"Expected ',' and an alignment, or '}', at " +
						(part.At + match.Length).ToString(CultureInfo.InvariantCulture));
				}

				format.Append(',').Append(width.ToString(CultureInfo.InvariantCulture));
			}

			if (part.Format is { } written)
				format.Append(':').Append(written);

			format.Append('}');

			arguments.Add(value.Type.IsValueType ? Expression.Convert(value, typeof(object)) : value);
		}

		var made = Expression.Constant(format.ToString());

		Expression lowered = arguments.Count switch
		{
			0 => Expression.Constant(string.Concat(parts.Select(one => one.Text))),
			1 => Expression.Call(FormatOne,   made, arguments[0]),
			2 => Expression.Call(FormatTwo,   made, arguments[0], arguments[1]),
			3 => Expression.Call(FormatThree, made, arguments[0], arguments[1], arguments[2]),
			_ => Expression.Call(FormatMany,  made, Expression.NewArrayInit(typeof(object), arguments)),
		};

		Interpolations.Add(lowered, new Interpolated(format.ToString(), [.. arguments]));

		return lowered;
	}

	/// <summary>What an interpolated string was made of: the format it lowered to, and the values in its holes.</summary>
	sealed record Interpolated(string Format, Expression[] Arguments);

	/// <summary>Every interpolated string made, by the node it was made into.</summary>
	/// <remarks>
	/// <para>
	/// An interpolated string is a <c>string</c>, and it also converts to a <c>FormattableString</c> and
	/// an <c>IFormattable</c> — a conversion no other string has, so what was interpolated has to be
	/// known after it is built: `$"abc"` is a constant exactly like `"abc"`, and only the first
	/// converts. Kept beside the tree by the node rather than in it, so that nothing of this
	/// language's own reaches a tree a scope is handed, and weakly, so that a tree let go of lets go
	/// of this too.
	/// </para>
	/// <para>
	/// A node is itself and nothing it is put into: `$"a" + "b"` is not interpolated, and C#
	/// converts it to nothing but what a string converts to either.
	/// </para>
	/// </remarks>
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Expression, Interpolated> Interpolations = new();

	static readonly MethodInfo FormattableCreate = typeof(System.Runtime.CompilerServices.FormattableStringFactory)
		.GetMethod(nameof(System.Runtime.CompilerServices.FormattableStringFactory.Create), new[] { typeof(string), typeof(object[]) })!;

	/// <summary>An interpolated string as the <c>FormattableString</c> or <c>IFormattable</c> it converts to, or null where it is none.</summary>
	/// <remarks>
	/// Made by <c>FormattableStringFactory.Create</c> over the format and the holes, which is the
	/// call C# makes for one inside a tree as well.
	/// </remarks>
	static Expression? Formattable(Expression value, Type to)
	{
		if (to != typeof(FormattableString) && to != typeof(IFormattable) || !Interpolations.TryGetValue(value, out var made))
			return null;

		var created = Expression.Call(
			FormattableCreate, Expression.Constant(made.Format), Expression.NewArrayInit(typeof(object), made.Arguments));

		return to == created.Type ? created : Expression.Convert(created, to);
	}

	// ── A chain a `?` guards ────────────────────────────────────────────────────
	//
	// The API has no node for `?.` and there is nothing to add: what C# means by it is a
	// test, a temporary and a conditional, which the API does have. What it takes to say it
	// correctly is the order — the guard protects the whole of the chain after it, so the
	// chain has to arrive unbuilt.

	/// <summary>One step of a chain: a member, a call or an index, and whether a `?` guards it.</summary>
	/// <remarks>
	/// Said rather than built, because a step written after a `?` belongs inside the test and
	/// a fold would have built it outside. <see cref="Indices"/> tells an index from a member;
	/// <see cref="Arguments"/>, which is empty for `a.b()` and null for `a.b`, tells a call.
	/// </remarks>
	internal readonly record struct Step(
		string? Member, Expression[]? Arguments, Expression[]? Indices, bool Guarded = false);

	/// <summary>A guarded step and the steps written after it, as the one chain they are.</summary>
	internal static Step[] Chain(Step head, Step[]? steps)
	{
		var all = new Step[(steps?.Length ?? 0) + 1];

		all[0] = head;

		if (steps is { Length: > 0 })
			Array.Copy(steps, 0, all, 1, steps.Length);

		return all;
	}

	/// <summary>A chain whose first step is guarded: the receiver read once, and null where it is.</summary>
	/// <remarks>
	/// Given the whole context and not only the calling assembly, because a step of a chain is
	/// a call like any other and may be an extension method — `s?.Shout("!")` finds what
	/// `s.Shout("!")` finds, and the `using`s that say so live there.
	/// </remarks>
	internal static Expression Chained(Expression target, Step[] chain, State context)
	{
		if (target  is null) throw new ArgumentNullException(nameof(target));
		if (chain   is null) throw new ArgumentNullException(nameof(chain));
		if (context is null) throw new ArgumentNullException(nameof(context));

		return Tested(target, chain, 0, context);
	}

	/// <summary>The steps from one on, built onto a value until a guarded one is met.</summary>
	static Expression Continued(Expression value, Step[] steps, int from, State context)
	{
		for (var at = from; at < steps.Length; at++)
		{
			// Everything after it belongs inside its test, so the rest is built there.
			if (steps[at].Guarded)
				return Tested(value, steps, at, context);

			value = Applied(value, steps[at], context);
		}

		return value;
	}

	/// <summary>A guarded step and all that follows it, inside the test the `?` asks for.</summary>
	/// <remarks>
	/// The receiver is held in a variable because C# evaluates it once, however many times
	/// the test and the access mention it. What comes back is the nullable of what the chain
	/// is worth — `s?.Length` is an `int?` — except where it is worth nothing at all, and
	/// there the whole thing is a statement that runs or does not.
	/// </remarks>
	static Expression Tested(Expression value, Step[] steps, int at, State context)
	{
		// One level for every `?.`, and a text may write a hundred thousand.
		if (!WalkStack.Enough())
			return WalkStack.Deeper((value, steps, at, context), static state => Tested(state.value, state.steps, state.at, state.context));

		if (!CanBeNull(value.Type))
			throw new FormatException(
				$"Operator '?' cannot be applied to '{value.Type.Name}', which is never null.");

		var held  = Expression.Variable(value.Type);
		var inner = Continued(Applied(Unwrapped(held), steps[at], context), steps, at + 1, context);

		var type =
			inner.Type == typeof(void) || CanBeNull(inner.Type)
				? inner.Type
				: Lifted(inner.Type);

		return Expression.Block(
			[held],
			Expression.Assign(held, value),
			type == typeof(void)
				? Expression.IfThen(Expression.Not(IsNull(held)), Unchained(inner))
				: Expression.Condition(IsNull(held), Expression.Default(type), Converted(inner, type), type));
	}

	/// <summary>One step built onto what it is written after.</summary>
	static Expression Applied(Expression value, Step step, State context)
	{
		return step.Indices is { } at
			? Indexed(value, at, context.Reach)
			: step.Arguments is { } args
				? context.Calling(value, step.Member!, args)
				: Member(value, step.Member!, context.Reach);
	}

	/// <summary>Whether that value is null, asked as its type allows.</summary>
	static Expression IsNull(Expression value)
	{
		return Nullable.GetUnderlyingType(value.Type) is not null
			? Expression.Not(Expression.Property(value, "HasValue"))
			: Expression.ReferenceEqual(value, Expression.Constant(null, value.Type));
	}

	/// <summary>
	/// What a guarded step is written on, which for a nullable value type is what it holds.
	/// </summary>
	/// <remarks>
	/// C# looks the member up on the underlying type: `int? x` answers `x?.GetTypeCode()`,
	/// which `Nullable&lt;int&gt;` has no method for. Reached past the test, so the value is
	/// there to be had.
	/// </remarks>
	static Expression Unwrapped(Expression value)
	{
		return Nullable.GetUnderlyingType(value.Type) is not null
			? Expression.Property(value, "Value")
			: value;
	}

	/// <summary>A generic type's arguments, in the order they were written.</summary>
	internal static Type[] Types(Type first, Type[] rest)
	{
		if (rest is null)
			throw new ArgumentNullException(nameof(rest));

		var arguments = new Type[rest.Length + 1];

		arguments[0] = first;
		rest.CopyTo(arguments, 1);

		return arguments;
	}

	/// <summary>What one member initializer said, before the type is known.</summary>
	/// <remarks>
	/// The one type of this file's own, and it carries syntax rather than meaning: which
	/// member a name is cannot be worked out where the name is read, because the type is a
	/// sibling of the braces rather than something above them. A pair of a name and a value
	/// is what the text said and nothing more. A tuple would have said the same, and the
	/// notation has no place to write one — a rule's type is a name.
	/// </remarks>
	/// <param name="Name">What the member is called, or empty where an indexer is set.</param>
	/// <param name="Value">What the member is assigned, or null where it is initialized.</param>
	/// <param name="Fields">A nested member initializer's own settings, or null.</param>
	/// <param name="Items">A nested collection initializer's own elements, or null.</param>
	/// <param name="Index">An indexer's arguments, `[1] = …`, or null where a member is named.</param>
	internal readonly record struct Setting(
		string Name, Expression? Value, Setting[]? Fields, Element[]? Items, Expression[]? Index = null);

	/// <summary>What one call to a collection's `Add` takes.</summary>
	/// <remarks>
	/// A list rather than an expression, because `Add` is not obliged to take one thing:
	/// `new Dictionary&lt;int, string&gt; { { 1, "a" } }` calls it with two, which is what
	/// `Expression.ElementInit` exists to say and what a list of values could not.
	/// </remarks>
	internal readonly record struct Element(Expression[] Arguments);

	/// <summary>One element, where the text wrote it without braces of its own.</summary>
	internal static Element Only(Expression value)
	{
		return new([value]);
	}

	/// <summary>What an initializer sets, in the order it was written.</summary>
	internal static Setting[] Set(Setting first, Setting[] rest)
	{
		if (rest is null)
			throw new ArgumentNullException(nameof(rest));

		var set = new Setting[rest.Length + 1];

		set[0] = first;
		rest.CopyTo(set, 1);

		return set;
	}

	/// <summary>An initializer that sets nothing: `{ }`, which C# reads as an object initializer.</summary>
	internal static Setting[] Unset()
	{
		return [];
	}

	/// <summary>Those settings against the type that has the members, where each is a value.</summary>
	/// <remarks>
	/// The grammar reads `Name = value` and stops there, because which member a name is
	/// cannot be known where it is read: the type is a sibling of the braces rather than
	/// something above them. So the pairs travel as text and a value, and the member is
	/// found here, where the type is in hand.
	///
	/// Only values: a nested initializer is written out by <see cref="Unrolled(NewExpression, Setting[], ResolutionScope)"/>,
	/// since C# reads the member again for every entry inside it and <c>MemberBind</c> and
	/// <c>ListBind</c> read it once. Braces with nothing in them touch nothing, as in C#, and
	/// are left out — a binding with no bindings of its own would still call the getter.
	/// </remarks>
	internal static MemberBinding[] Bound(Type type, Setting[] settings, ResolutionScope scope)
	{
		if (type     is null) throw new ArgumentNullException(nameof(type));
		if (settings is null) throw new ArgumentNullException(nameof(settings));

		var bound = new List<MemberBinding>(settings.Length);

		for (var at = 0; at < settings.Length; at++)
		{
			var member = Initialized(type, settings, at, scope);

			if (settings[at].Value is { } value)
				bound.Add(Expression.Bind(member, Converted(value, MemberType(member))));
		}

		return [.. bound];
	}

	/// <summary>The member one setting names, refused where C# refuses it.</summary>
	/// <remarks>
	/// A member set twice in one initializer is refused, as C# refuses it (CS1912); an indexer
	/// may be set as often as it is written. A property of a value type cannot have an
	/// initializer of its own, since what it would set is a copy (CS1918); a field can. And the
	/// accessor the setting uses has to be one the text may call: the setter where a value is
	/// assigned (CS0272, CS0200, and CS0191 for a read-only field), the getter where an
	/// initializer of the member's own is run on what it holds.
	/// </remarks>
	static MemberInfo Initialized(Type type, Setting[] settings, int at, ResolutionScope scope)
	{
		var setting = settings[at];
		var member  = InstanceMember(type, setting.Name, scope) ?? throw new FormatException(
			$"'{type.Name}' has no property or field named '{RefusalText.Quoted(setting.Name)}'.");

		for (var before = 0; before < at; before++)
			if (settings[before].Index is null && settings[before].Name == setting.Name)
				throw new InvalidOperationException($"Duplicate initialization of member '{setting.Name}'.");

		if (setting.Value is null)
		{
			Unboxed(type, member);
			Readable(type, member, scope);
		}
		else
		{
			Writable(type, member, scope);
		}

		return member;
	}

	/// <summary>Refuses a nested initializer of a property whose type is a value type (CS1918).</summary>
	static void Unboxed(Type type, MemberInfo member)
	{
		if (member is PropertyInfo { PropertyType.IsValueType: true } property)
			throw new InvalidOperationException(
				$"Members of property '{type.Name}.{property.Name}' of type '{property.PropertyType.Name}' cannot be " +
				"assigned with an object initializer because it is of a value type.");
	}

	/// <summary>Refuses a member or indexer whose setter the text cannot call, or that has none.</summary>
	static void Writable(Type type, MemberInfo member, ResolutionScope scope)
	{
		switch (member)
		{
			case FieldInfo { IsInitOnly: true } or FieldInfo { IsLiteral: true }:
				throw new InvalidOperationException(
					$"A readonly field cannot be assigned to: '{type.Name}.{member.Name}'.");
			case PropertyInfo { SetMethod: null } property:
				throw new InvalidOperationException(
					$"Property or indexer '{type.Name}.{property.Name}' cannot be assigned to -- it is read only.");
			case PropertyInfo property when !Reachable(property.SetMethod, scope):
				throw new InvalidOperationException(
					$"The property or indexer '{type.Name}.{property.Name}' cannot be used in this context because the set accessor is inaccessible.");
		}
	}

	/// <summary>Refuses a member or indexer whose getter the text cannot call, or that has none.</summary>
	static void Readable(Type type, MemberInfo member, ResolutionScope scope)
	{
		if (member is PropertyInfo property && (property.GetMethod is null || !Reachable(property.GetMethod, scope)))
			throw new InvalidOperationException(
				$"The property or indexer '{type.Name}.{property.Name}' cannot be used in this context because the get accessor is inaccessible.");
	}

	/// <summary>Whether an initializer has to be written out: an indexer, or an initializer of a member's own.</summary>
	/// <remarks>
	/// Where every entry is `Name = value`, <c>MemberInit</c> runs exactly what C# runs. Where one
	/// is not, it would not: it has no binding for an indexer, and it reads a member once for all
	/// the entries of that member's own braces, where C# reads it once for each. Empty braces
	/// count for nothing, since they run nothing either way.
	/// </remarks>
	static bool Nested(Setting[] settings)
	{
		foreach (var setting in settings)
			if (setting.Index is not null || setting.Items is not null || setting.Fields is { Length: > 0 })
				return true;

		return false;
	}

	/// <summary>A construction and its initializer as the statements C# runs for them, in a block.</summary>
	/// <remarks>
	/// <para>
	/// The object into a variable, each entry an assignment to it, a nested initializer's entries
	/// assignments to (and calls of `Add` on) what its member or indexer reads, and the variable
	/// last, as its value.
	/// </para>
	/// <para>
	/// In the order C# runs them, and as often: a nested initializer's member or indexer is read
	/// again for every entry inside it, and an indexer's arguments are worked out once, where its
	/// entry is and before anything that holds it is read — even where the braces after it are
	/// empty and nothing is read at all.
	/// </para>
	/// </remarks>
	static Expression Unrolled(NewExpression made, Setting[] settings, ResolutionScope scope)
	{
		var held  = Expression.Variable(made.Type, "made");
		var temps = new List<ParameterExpression> { held };
		var steps = new List<Expression> { Expression.Assign(held, made) };

		Unrolled(held, settings, scope, temps, steps);

		steps.Add(held);

		return Expression.Block(made.Type, temps, steps);
	}

	static void Unrolled(
		Expression target, Setting[] settings, ResolutionScope scope, List<ParameterExpression> temps, List<Expression> steps)
	{
		// One level for every initializer inside another, which a type that holds its own kind lets a text nest.
		if (!WalkStack.Enough())
		{
			WalkStack.Deeper(
				(target, settings, scope), (temps, steps),
				static (place, into) => Unrolled(place.target, place.settings, place.scope, into.temps, into.steps));

			return;
		}

		for (var at = 0; at < settings.Length; at++)
		{
			var setting = settings[at];
			Expression place;

			if (setting.Index is { } index)
			{
				var element = Slot(target, index, scope);

				if (element.Indexer is { } indexer)
				{
					if (setting.Value is null)
					{
						Unboxed(target.Type, indexer);
						Readable(target.Type, indexer, scope);
					}
					else
					{
						Writable(target.Type, indexer, scope);
					}
				}

				// The arguments are worked out where the entry is, before what holds the indexer
				// is read, as C# works them out: held in variables of their own, so that a nested
				// initializer, which reads the place again for each entry inside it, does not work
				// them out again. Only the object itself, a variable, needs no holding before them.
				if (setting.Value is null || target is not ParameterExpression)
				{
					var arguments = new Expression[element.Arguments.Count];

					for (var one = 0; one < arguments.Length; one++)
					{
						var argument = Expression.Variable(element.Arguments[one].Type, "index");

						temps.Add(argument);
						steps.Add(Expression.Assign(argument, element.Arguments[one]));
						arguments[one] = argument;
					}

					element = element.Update(element.Object!, arguments);
				}

				place = element;
			}
			else
			{
				place = Expression.MakeMemberAccess(target, Initialized(target.Type, settings, at, scope));
			}

			if (setting.Fields is { } fields)
			{
				Unrolled(place, fields, scope, temps, steps);
			}
			else if (setting.Items is { } items)
			{
				foreach (var added in Added(place.Type, items, scope))
					steps.Add(Expression.Call(place, added.AddMethod, added.Arguments));
			}
			else
			{
				steps.Add(Expression.Assign(place, Converted(setting.Value!, place.Type)));
			}
		}
	}

	/// <summary>The element `[…]` names, as a place to write: an indexer's, or an array's own.</summary>
	/// <remarks>
	/// An indexer that returns a reference, `ref int this[int i]`, is one C# assigns through; an
	/// expression tree has no node that does, so it is refused, saying so.
	/// </remarks>
	static IndexExpression Slot(Expression target, Expression[] index, ResolutionScope scope)
	{
		if (target.Type.IsArray)
			return Expression.ArrayAccess(target, Converted(index, typeof(int)));

		try
		{
			return (IndexExpression)Indexed(target, index, scope);
		}
		catch (ArgumentException) when (Array.Exists(
			target.Type.GetProperties(), static one => one.PropertyType.IsByRef && one.GetIndexParameters().Length > 0))
		{
			throw new InvalidOperationException(
				$"The indexer of '{target.Type.Name}' returns a reference, which an expression tree cannot assign " +
				"through, so it cannot be set in an initializer.");
		}
	}

	/// <summary>What a field or property holds, which a nested initializer is written in.</summary>
	static Type MemberType(MemberInfo member)
	{
		return member is PropertyInfo property ? property.PropertyType : ((FieldInfo)member).FieldType;
	}

	/// <summary>Those elements against the collection type that has the `Add`.</summary>
	/// <remarks>
	/// The overload is chosen by the arguments, the same way a call's is — and for the same
	/// reason it is done here and not in the grammar: what `Add` a collection has is a
	/// question about the type, and the type is a sibling of the braces rather than
	/// something inside them. The type has to be enumerable, as C# requires of a collection
	/// initializer (CS1922), whatever `Add` it has.
	/// </remarks>
	internal static ElementInit[] Added(Type type, Element[] elements, ResolutionScope scope)
	{
		if (type is null)
			throw new ArgumentNullException(nameof(type));

		if (elements is null)
			throw new ArgumentNullException(nameof(elements));

		if (!typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
			throw new InvalidOperationException(
				$"Cannot initialize type '{type.Name}' with a collection initializer because it does not implement " +
				"'System.Collections.IEnumerable'.");

		var added = new ElementInit[elements.Length];

		for (var at = 0; at < elements.Length; at++)
		{
			var arguments = elements[at].Arguments;
			var chosen    = Resolved(
				Methods(type, "Add", instance: true, arguments, scope), arguments, $"'{type.Name}' has no method 'Add'");

			added[at] = Expression.ElementInit((MethodInfo)chosen.Member, Passed(chosen, arguments));
		}

		return added;
	}

	/// <summary>A construction, with whatever initializer was written after it.</summary>
	/// <remarks>
	/// Three factories and one syntax, and which is meant is whether an initializer was
	/// written and what stood inside its braces. That could have been three alternatives,
	/// each naming its own factory, and reading the arguments three times is what that cost
	/// — so the reading is one and the choosing is here. It is the shape a generator that
	/// factored the common head of its alternatives would let the grammar keep.
	/// </remarks>
	internal static Expression Made(Type type, Expression[] args, Setting[]? fields, Element[]? items, ResolutionScope scope)
	{
		var made = Constructed(type, args, scope);

		Required(made, fields);

		if (fields is not null && Nested(fields))
			return Unrolled(made, fields, scope);

		return fields is not null ? Expression.MemberInit(made, Bound(type, fields, scope))
			: items is not null   ? Expression.ListInit(made, Added(type, items, scope))
			: made;
	}

	/// <summary>Refuses a construction that leaves a `required` member unset (CS9035).</summary>
	/// <remarks>
	/// C# requires every member marked `required`, the type's own and its bases', to be set by
	/// name in the object initializer, unless the constructor called says it sets them all
	/// (<c>[SetsRequiredMembers]</c>). Both are attributes, asked for by name, since the
	/// frameworks this builds for do not all declare them.
	/// </remarks>
	static void Required(NewExpression made, Setting[]? fields)
	{
		const string Marked = "System.Runtime.CompilerServices.RequiredMemberAttribute";
		const string Sets   = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";

		if (!Attributed(made.Type, Marked) || made.Constructor is { } constructor && Attributed(constructor, Sets))
			return;

		const BindingFlags Declared =
			BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

		for (var each = made.Type; each is not null; each = each.BaseType)
			foreach (var member in each.GetMembers(Declared))
				if (member is FieldInfo or PropertyInfo && Attributed(member, Marked) &&
					(fields is null || !Array.Exists(fields, one => one.Index is null && one.Name == member.Name)))
					throw new InvalidOperationException(
						$"Required member '{each.Name}.{member.Name}' must be set in the object initializer or attribute constructor.");
	}

	static bool Attributed(MemberInfo member, string name)
	{
		foreach (var attribute in member.CustomAttributes)
			if (attribute.AttributeType.FullName == name)
				return true;

		return false;
	}

	/// <summary>The arguments of a call, in the order they were written.</summary>
	internal static Expression[] Listed(Expression? first, Expression[] rest)
	{
		if (first is null)
			return [];

		var arguments = new Expression[rest.Length + 1];

		arguments[0] = first;
		rest.CopyTo(arguments, 1);

		return arguments;
	}

	/// <summary>The elements of a collection initializer, in the order they were written.</summary>
	/// <remarks>
	/// The same shape as the one above and a second method rather than a generic one: an
	/// <see cref="Element"/> is a struct and an <see cref="Expression"/> is not, so the
	/// absent case they would have to share is spelled two different ways. Here there is
	/// no absent case — the grammar asks for one element before the run — which is the
	/// other half of why they do not merge.
	/// </remarks>
	internal static Element[] Listed(Element first, Element[] rest)
	{
		if (rest is null)
			throw new ArgumentNullException(nameof(rest));

		var elements = new Element[rest.Length + 1];

		elements[0] = first;
		rest.CopyTo(elements, 1);

		return elements;
	}

	/// <summary>The parameters a lambda takes, in the order it wrote them.</summary>
	internal static ParameterExpression[] Taking(ParameterExpression? first, ParameterExpression[] rest)
	{
		if (first is null)
			return [];

		var parameters = new ParameterExpression[rest.Length + 1];

		parameters[0] = first;
		rest.CopyTo(parameters, 1);

		return parameters;
	}

	/// <summary>An <c>if</c> with an <c>else</c>, worth what its branches agree on.</summary>
	/// <remarks>
	/// <c>Expression.Condition</c> is one factory with two answers — the branches' own type,
	/// or <c>typeof(void)</c> where they have none in common — and which of them a given
	/// <c>if</c> could have meant is a question about this API and not about the language.
	/// The grammar says what an `if` is, in the words every language uses for it; this says
	/// what that turns into here. Written the other way round, the grammar would have to
	/// carry a distinction that only <c>System.Linq.Expressions</c> makes.
	///
	/// Agreeing is what <see cref="Chosen"/> asks of a `?:` — one branch converts to the
	/// other's type and not back — and where neither does, the answer is <c>void</c> rather
	/// than a refusal: an `if` is a statement first.
	/// </remarks>
	internal static Expression Branched(Expression test, Expression then, Expression otherwise)
	{
		return Common(then, otherwise) is { } type
			? Expression.Condition(test, Unchained(Implicitly(then, type)!), Implicitly(otherwise, type)!, type)
			: Expression.Condition(test, Unchained(then), otherwise, typeof(void));
	}

	/// <summary>How many conditionals and blocks, one inside another, may each take its type from the one inside it.</summary>
	const int Borrowed = 32;

	/// <summary>A branch given a type of its own, where too many inside it have none.</summary>
	/// <remarks>
	/// <para>
	/// A conditional whose branches are both of its type keeps no type: asked for it, it asks its
	/// first branch (<c>ConditionalExpression.Type</c>), and a block asks the last thing in it. So
	/// a conditional written in the first branch of another, n deep, answers in n steps, and it is
	/// asked at every level it is built into: by <c>Expression.Condition</c> more than once, and by
	/// whatever here weighs one branch against the other. A `?:` nested in its own first branch
	/// was read in the square of its depth for that, and an `if` in an `if` likewise.
	/// </para>
	/// <para>
	/// Nothing in the API gives such a node a type to keep, so the chain is cut instead: a branch
	/// that already has this many links under it is wrapped in a conversion to the type it has,
	/// which keeps that type, changes nothing a compiled lambda does and is what C# itself writes
	/// for an identity conversion. A tree gets one only where it nests that deep, and a type is
	/// then never more than this many steps away, however deep the text goes.
	/// </para>
	/// <para>
	/// Not where the branch gives nothing: an `if` in an `if`, or a chain of `?.` that ends in a
	/// call giving nothing. C# has no conversion to <c>void</c>, and a <c>Convert</c> to it is a node
	/// no compiler writes, so such a branch is cut by a block that ends in an empty expression
	/// instead, which keeps its type in that last expression, one step down.
	/// </para>
	/// </remarks>
	internal static Expression Unchained(Expression branch)
	{
		var link = branch ?? throw new ArgumentNullException(nameof(branch));

		for (var links = 0; links < Borrowed; links++)
		{
			if (link is ConditionalExpression chosen)
				link = chosen.IfTrue;
			else if (link is BlockExpression block)
				link = block.Result;
			else
				return branch;
		}

		return branch.Type == typeof(void)
			? Expression.Block(branch, Expression.Empty())
			: Expression.Convert(branch, branch.Type);
	}

	/// <summary>A <c>try</c> of whichever shape was written: handlers, a finally, or both.</summary>
	/// <remarks>
	/// Three factories behind one, because the three shapes are one reading (§4.1): what is
	/// written after the block decides, and the API has a method for each. A <c>try</c> with
	/// neither handlers nor a <c>finally</c> is not a shape the grammar can reach — the reading
	/// that gets here read one or the other.
	/// </remarks>
	internal static Expression Tried(Expression body, CatchBlock[]? handlers, Expression? final)
	{
		if (handlers is null || handlers.Length == 0)
			return Expression.TryFinally(body, final!);

		return final is null
			? Expression.TryCatch(body, handlers)
			: Expression.TryCatchFinally(body, final, handlers);
	}

	/// <summary>A <c>?:</c> where one was written, and the test alone where none was.</summary>
	/// <remarks>
	/// Typed as C# types one: where one branch converts to the other's type and not back,
	/// that type, and a literal <c>null</c> takes the type of the branch beside it. Where
	/// neither — `c ? 1 : "a"`, `c ? new() : null` — it has no type of its own and is typed by
	/// the place it stands in, as C# types it (the target-typed conditional), converting each
	/// branch to what that place asks for; where nothing asks, it is refused as C# refuses it
	/// (CS0173), and not made <c>void</c> as an `if` would be: a `?:` is always worth something.
	/// </remarks>
	internal static Expression Chosen(Expression test, Expression? then, Expression? otherwise, State context)
	{
		if (then is null || otherwise is null)
			return test;

		if (context is null)
			throw new ArgumentNullException(nameof(context));

		if (Common(then, otherwise) is not { } type)
		{
			context.Waiting();

			return new Unchosen(test, then, otherwise);
		}

		return Expression.Condition(test, Unchained(Implicitly(then, type)!), Implicitly(otherwise, type)!);
	}

	/// <summary>The one type two branches meet in, or null where they meet in none.</summary>
	/// <remarks>
	/// Asked of the expressions first, so that a constant converts as a constant: `c ? u : 1`
	/// over a <c>ulong</c> is a <c>ulong</c>. Where both convert that way the types decide,
	/// as `c ? (byte)1 : 1` is an <c>int</c> — the byte widens and the int does not narrow.
	/// </remarks>
	static Type? Common(Expression first, Expression second)
	{
		// A branch with no type of its own — a `new(…)` that leaves it out, a switch or a `?:`
		// whose branches meet in none — has none to meet in, and the `object` it answers with is
		// not one: the other branch's type is the one, where it converts to it, as C# types
		// `c ? new() : list` by `list`. Asked before the types are compared for that reason.
		if (first is Targetless || second is Targetless)
		{
			var (untyped, other) = first is Targetless ? (first, second) : (second, first);

			return Typed(other) && Converts(untyped, other.Type) ? other.Type : null;
		}

		if (first.Type == second.Type)
			return first.Type;

		if (ReferenceEquals(first, Null))
			return CanBeNull(second.Type) ? second.Type : null;

		if (ReferenceEquals(second, Null))
			return CanBeNull(first.Type) ? first.Type : null;

		var toSecond = Converts(first, second.Type);
		var toFirst  = Converts(second, first.Type);

		if (toSecond && toFirst)
		{
			toSecond = Standard(first.Type, second.Type);
			toFirst  = Standard(second.Type, first.Type);
		}

		return toSecond == toFirst ? null : toSecond ? second.Type : first.Type;
	}

	/// <summary>A <c>??</c> where one was written, and the left side where none was.</summary>
	/// <remarks>
	/// C#'s three cases in C#'s order: the right side converted to what the left one holds,
	/// to the left side's own type, and then the left side converted to the right's. Where
	/// none applies, the API is asked as written and refuses in its own words.
	/// </remarks>
	internal static Expression Coalesced(Expression left, Expression? right)
	{
		if (right is null)
			return left;

		var held = Nullable.GetUnderlyingType(left.Type);

		if (held is not null && Implicitly(right, held) is { } plain)
			return Expression.Coalesce(left, plain);

		if (Implicitly(right, left.Type) is { } same)
			return Expression.Coalesce(left, same);

		if (Standard(held ?? left.Type, right.Type))
			return Expression.Coalesce(
				Expression.Convert(left, CanBeNull(right.Type) ? right.Type : Lifted(right.Type)), right);

		return Expression.Coalesce(left, right);
	}

	/// <summary>An integer constant, typed the way C# types one.</summary>
	/// <remarks>
	/// <para>
	/// The first of a list of types that holds the value, and the suffix is what says which
	/// list: none is <c>int</c>, <c>uint</c>, <c>long</c>, <c>ulong</c>; <c>u</c> is
	/// <c>uint</c>, <c>ulong</c>; <c>l</c> is <c>long</c>, <c>ulong</c>; <c>ul</c> is
	/// <c>ulong</c> alone.
	/// </para>
	/// <para>
	/// The base changes nothing about it. `0xFFFFFFFF` is the <c>uint</c> 4294967295, as it
	/// is in C#, where reading the digits as an <c>int</c>'s bits — which is what
	/// <c>Convert.ToInt32(digits, 16)</c> does — makes it −1 without a word.
	/// </para>
	/// </remarks>
	/// <param name="digits">The digits alone: no prefix, no suffix, no separator.</param>
	/// <param name="radix">The base they are written in: 2, 10 or 16.</param>
	/// <param name="unsigned">Whether a <c>u</c> struck the signed types off the list.</param>
	/// <param name="wide">Whether an <c>l</c> struck the 32-bit types off the list.</param>
	/// <exception cref="OverflowException">No type in the list holds it, which C# refuses as well (CS1021).</exception>
	internal static ConstantExpression Integer(string digits, int radix, bool unsigned, bool wide)
	{
		var value = radix == 10
			? ulong.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture)
			: Convert.ToUInt64(digits, radix);

		return !unsigned && !wide && value <= int.MaxValue ? Expression.Constant((int)value)
			: !wide && value <= uint.MaxValue              ? Expression.Constant((uint)value)
			: !unsigned && value <= long.MaxValue          ? Expression.Constant((long)value)
			: Expression.Constant(value);
	}

	// ── Conversions: the ones C# makes without being asked ──────────────────────
	//
	// `System.Linq.Expressions` builds every conversion there is — `Expression.Convert` takes
	// a numeric widening, a boxing, a nullable, a user-defined `op_Implicit` alike — and
	// decides none of them: `Expression.Add` over an `int` and a `double` is refused rather
	// than widened. Which conversion C# would make unasked is a question about types, and the
	// API keeps its own answer to it internal. So the answer is here, written from the C#
	// specification, and every conversion it chooses is built by `Expression.Convert`.

	/// <summary>The literal <c>null</c>, one node wherever it is written.</summary>
	/// <remarks>
	/// C# types <c>null</c> by where it stands, and the conversions below are where that is
	/// decided — so the literal has to be told apart from an <c>object</c> that happens to be
	/// null, and being this node is how. Typed <c>object</c> until something converts it.
	/// </remarks>
	internal static readonly ConstantExpression Null = Expression.Constant(null, typeof(object));

	/// <summary>Whether a declaration can take its type from this initializer.</summary>
	/// <remarks>
	/// C# refuses both of these, and this refuses them for C#'s reasons. The literal
	/// <c>null</c> is typed by where it stands and so has none of its own to give — told from
	/// an <c>object</c> that happens to be null by being <see cref="Null"/>, the same question
	/// the conversions ask. And a statement is worth nothing at all: a loop, or a block that
	/// ends in one, is <c>void</c>, which no variable can be. Answering rather than throwing
	/// leaves the reading to the alternatives after it (§8.1).
	/// </remarks>
	internal static bool Inferable(Expression? value)
	{
		return value is not null && value.Type != typeof(void) && !ReferenceEquals(value, Null);
	}

	/// <summary>C#'s predefined arithmetic operators take one of these, in this order.</summary>
	static readonly Type[] _arithmetics =
		[typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal)];

	/// <summary>And its bitwise ones and its shifts one of these.</summary>
	static readonly Type[] _integrals = [typeof(int), typeof(uint), typeof(long), typeof(ulong)];

	/// <summary>And its unary minus one of these: there is none over an unsigned type.</summary>
	static readonly Type[] _negatables = [typeof(int), typeof(long), typeof(float), typeof(double), typeof(decimal)];

	static readonly MethodInfo _concatStrings =
		typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!;

	static readonly MethodInfo _concatObjects =
		typeof(string).GetMethod(nameof(string.Concat), [typeof(object), typeof(object)])!;

	/// <summary>The value converted to that type as C# converts implicitly, or as it is where C# would not.</summary>
	/// <remarks>
	/// Unconverted rather than refused where there is no conversion: the factory it is handed
	/// to is what refuses it, in its own words — `Expression.Assign` says which type cannot be
	/// assigned to which, better than a message this could invent.
	/// </remarks>
	internal static Expression Converted(Expression value, Type to)
	{
		if (value is null)
			throw new ArgumentNullException(nameof(value));

		return Implicitly(value, to) ?? value;
	}

	/// <summary>`new[] { … }`: an array of its elements' best common type, each converted to it.</summary>
	/// <remarks>
	/// C#'s rule (§12.6.3.15) is the fixing of an inferred type argument with the elements'
	/// types as its bounds, which is <see cref="Fixed"/>: the one type all the others convert
	/// to. An element with no type of its own — `null`, a lambda not yet built — is no bound,
	/// and is converted to what the others settle on, or refused there.
	/// </remarks>
	internal static Expression Implicit(Expression[] elements)
	{
		if (elements is null)
			throw new ArgumentNullException(nameof(elements));

		var bounds = new List<Type>(elements.Length);

		foreach (var element in elements)
			if (Typed(element) && !bounds.Contains(element.Type))
				bounds.Add(element.Type);

		var type = Fixed(bounds) ?? throw new InvalidOperationException("No best type found for implicitly-typed array.");

		return Expression.NewArrayInit(type, Converted(elements, type));
	}

	/// <summary>`x with { … }`, once for each `with` written: a copy, with those members set on it.</summary>
	/// <remarks>
	/// <para>
	/// C#'s rule: a struct is copied by being a value, and a record class by its <c>&lt;Clone&gt;$</c>
	/// method, which the compiler writes into every record and calls for this — which is how this
	/// tells a record from any other class, as C# does (CS8858). Then each member is assigned in
	/// the order written, and the copy is what the expression is worth. A block, since there is
	/// no node for it: the copy into a variable, an assignment per member, the variable last.
	/// </para>
	/// <para>
	/// The braces are `Bindings`', which reads more than a copy takes: only `Name = value` is an
	/// entry here, so a nested initializer and an indexer are refused, as C# refuses them. A member
	/// set twice is refused as it is in any initializer (CS1912), and one that cannot be written,
	/// a read-only field or a property with no setter, by the API that will not assign it. An
	/// <c>init</c> accessor is a setter to the API, and is what a record's positional property has.
	/// </para>
	/// </remarks>
	internal static Expression Copied(Expression value, Setting[][] changes, ResolutionScope scope)
	{
		if (value   is null) throw new ArgumentNullException(nameof(value));
		if (changes is null) throw new ArgumentNullException(nameof(changes));

		foreach (var settings in changes)
			value = Copied(value, settings, scope);

		return value;
	}

	static Expression Copied(Expression value, Setting[] settings, ResolutionScope scope)
	{
		var type  = Typed(value) ? value.Type : null;
		var clone = type is { IsValueType: false }
			? type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)
			: null;

		if (type is null || !type.IsValueType && clone is null)
			throw new InvalidOperationException(
				$"The receiver type '{(type is null ? Shown(value) : type.Name)}' is not a valid record type and is not a struct type.");

		// A record's clone is declared to return the record it is written in; a derived one
		// overrides it, and is asked here through the type the value has.
		var copy  = clone is null ? value : Expression.Call(value, clone);
		var held  = Expression.Variable(type, "copy");
		var steps = new List<Expression>(settings.Length + 2)
		{
			Expression.Assign(held, copy.Type == type ? copy : Expression.Convert(copy, type)),
		};

		for (var at = 0; at < settings.Length; at++)
		{
			if (settings[at] is not { Index: null, Value: { } assigned })
				throw new InvalidOperationException(
					"Invalid initializer member declarator: a 'with' expression sets members to values, and nothing else.");

			var member = Initialized(type, settings, at, scope);

			steps.Add(Expression.Assign(Expression.MakeMemberAccess(held, member), Converted(assigned, MemberType(member))));
		}

		steps.Add(held);

		return Expression.Block(type, [held], steps);
	}

	/// <summary>Each of those values converted to that type.</summary>
	internal static Expression[] Converted(Expression[] values, Type to)
	{
		if (values is null)
			throw new ArgumentNullException(nameof(values));

		var converted = new Expression[values.Length];

		for (var at = 0; at < values.Length; at++)
			converted[at] = Converted(values[at], to);

		return converted;
	}

	/// <summary>A `var` declaration's assignment: of a value that has a type of its own to give it.</summary>
	/// <remarks>
	/// A switch whose arms meet in no type and a `new(…)` with its type left out answer
	/// <c>object</c> for want of one, and converted to the <c>object</c> variable that answer
	/// declared they would be built as one. C# refuses both here (CS8506, CS8754), and so does
	/// this, in the words each is refused in where nothing ever types it.
	/// </remarks>
	internal static Expression Implied(ParameterExpression variable, Expression value)
	{
		if (value is Targetless targetless)
			throw targetless.Refusal();

		return Assigned(variable, value);
	}

	/// <summary>An assignment, the value converted to what it is assigned to.</summary>
	internal static Expression Assigned(Expression target, Expression value)
	{
		if (target is null)
			throw new ArgumentNullException(nameof(target));

		return Expression.Assign(target, Converted(value, target.Type));
	}

	/// <summary>A switch's cases, each test converted to the type of what is switched on.</summary>
	/// <remarks>
	/// A case is built before the switch it belongs to, so its test is typed by itself:
	/// `case 1:` is an <c>int</c> until it meets the <c>byte</c> it is compared with.
	/// </remarks>
	internal static SwitchCase[] Against(SwitchCase[] cases, Type type)
	{
		if (cases is null)
			throw new ArgumentNullException(nameof(cases));

		var against = new SwitchCase[cases.Length];

		for (var at = 0; at < cases.Length; at++)
			against[at] = Expression.SwitchCase(cases[at].Body, Converted([.. cases[at].TestValues], type));

		return against;
	}

	/// <summary>One `case` label: the tests it names.</summary>
	internal readonly record struct Label(Expression[] Tests);

	/// <summary>The tests of every label of a case, as the one list the case holds.</summary>
	internal static Expression[] Labelled(Label[] labels)
	{
		if (labels is null)
			throw new ArgumentNullException(nameof(labels));

		if (labels.Length == 1)
			return labels[0].Tests;

		var count = 0;

		foreach (var label in labels)
			count += label.Tests.Length;

		var tests = new Expression[count];
		var at    = 0;

		foreach (var label in labels)
		{
			label.Tests.CopyTo(tests, at);
			at += label.Tests.Length;
		}

		return tests;
	}

	/// <summary>An arm of `x switch { … }`: its tests, or null for `_`, and what it is worth.</summary>
	internal readonly record struct Arm(Expression[]? Tests, Expression Body);

	static readonly ConstructorInfo _unmatched = typeof(InvalidOperationException).GetConstructor([typeof(string)])!;

	/// <summary>The `x switch { … }` those arms make over that value.</summary>
	/// <remarks>
	/// Typed as C# types one: the one type every arm converts to, found the way <see cref="Chosen"/>
	/// finds it for a `?:`, and refused as C# refuses it where there is none. A `_` arm is
	/// the default and may only stand last, since nothing after it is reached; without one,
	/// a value no arm matches throws, as C#'s does — an <c>InvalidOperationException</c>
	/// rather than C#'s own, which the older framework this builds for does not have.
	/// The tests are converted to the value's type, as a `case` label's are, and the API
	/// makes of them what it can: a jump table over an integral or a character, a hash
	/// over strings, and the type's own equality over anything else.
	/// </remarks>
	internal static Expression Matched(Expression value, Arm first, Arm[] rest, State context)
	{
		if (value is null)
			throw new ArgumentNullException(nameof(value));

		var arms = new Arm[(rest?.Length ?? 0) + 1];

		arms[0] = first;
		rest?.CopyTo(arms, 1);

		// Where `_` stands is a question about the arms alone, so it is asked before anything
		// about their types — a switch with an unreachable arm is refused whether or not the
		// rest of it would have had a type.
		for (var at = 0; at < arms.Length - 1; at++)
			if (arms[at].Tests is null)
				throw new FormatException("The arm after '_' is never reached.");

		if (Choosing(arms, out var left, out var right) is { } chosen)
			return Switched(value, arms, chosen.Type);

		context.Waiting();

		return new Untargeted(value, arms, left, right);
	}

	/// <summary>The arm whose type the others all convert to, or null where there is none.</summary>
	/// <remarks>
	/// An arm and not a type, so that a constant is weighed as a constant, the way
	/// <see cref="Common"/> weighs the branches of a `?:`. Where they meet in nothing, the two
	/// that did not meet come back to be named in the refusal — the whole switch in a message
	/// says less than the pair that disagreed.
	/// </remarks>
	static Expression? Choosing(Arm[] arms, out Expression left, out Expression right)
	{
		var chosen = arms[0].Body;

		left  = chosen;
		right = chosen;

		for (var at = 1; at < arms.Length; at++)
		{
			var body = arms[at].Body;

			if (Common(chosen, body) is not { } type)
			{
				left  = chosen;
				right = body;

				return null;
			}

			if (type != chosen.Type)
				chosen = body;
		}

		return chosen;
	}

	/// <summary>The switch those arms make over that value, every arm converted to that type.</summary>
	static Expression Switched(Expression value, Arm[] arms, Type type)
	{
		var cases     = new List<SwitchCase>(arms.Length);
		var otherwise = default(Expression);

		for (var at = 0; at < arms.Length; at++)
		{
			var body = Implicitly(arms[at].Body, type) ?? throw new InvalidOperationException(
				$"A switch arm worth '{Shown(arms[at].Body)}' does not convert to '{type.Name}'.");

			if (arms[at].Tests is { } tests)
				cases.Add(Expression.SwitchCase(body, Converted(tests, value.Type)));
			else
				otherwise = body;
		}

		otherwise ??= Expression.Throw(
			Expression.New(_unmatched, Expression.Constant("Non-exhaustive switch expression failed to match its input.")),
			type);

		return Expression.Switch(type, value, otherwise, null, cases);
	}

	// ── `foreach`, which this API has no node for ───────────────────────────────

	static readonly MethodInfo _dispose = typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose))!;

	/// <summary>How a value is iterated: one decision, read by both halves of a `foreach`.</summary>
	/// <param name="Enumerable">What the source is converted to before it is asked for an enumerator.</param>
	/// <param name="GetEnumerator">What the source is asked for its enumerator.</param>
	/// <param name="MoveNext">What moves the enumerator, and says whether it moved.</param>
	/// <param name="Current">What the enumerator is asked for the value of a turn.</param>
	/// <param name="Item">What each turn yields, before the declared type takes it.</param>
	readonly record struct Iteration(
		Type Enumerable, MethodInfo GetEnumerator, MethodInfo MoveNext, PropertyInfo Current, Type Item);

	/// <summary>C#'s <c>foreach</c> pattern over a type, or null where the type has none.</summary>
	/// <remarks>
	/// C# looks for a public <c>GetEnumerator()</c> first and falls back to the interfaces.
	/// An array is taken as the <c>IEnumerable&lt;T&gt;</c> it implements and not by the
	/// pattern, which is what gives `foreach (int n in a)` its <c>int</c> where
	/// <c>Array.GetEnumerator</c> would give an <c>object</c>.
	///
	/// One decision with two readers, deliberately: <see cref="Yielded"/> asks it for the
	/// element type before the variable is declared, and <see cref="Iterated"/> asks it for
	/// everything. Written twice, the two could disagree about what a text means.
	/// </remarks>
	static Iteration? Iterating(Type type)
	{
		const BindingFlags Instance = BindingFlags.Public | BindingFlags.Instance;

		if (type.IsArray && type.GetArrayRank() == 1)
			return Interface(typeof(IEnumerable<>).MakeGenericType(type.GetElementType()!));

		if (type.GetMethod("GetEnumerator", Instance, null, Type.EmptyTypes, null) is { } pattern &&
			pattern.ReturnType.GetMethod("MoveNext", Instance, null, Type.EmptyTypes, null) is { } moves &&
			moves.ReturnType == typeof(bool) &&
			pattern.ReturnType.GetProperty("Current", Instance) is { } current)
			return new Iteration(type, pattern, moves, current, current.PropertyType);

		foreach (var each in Kinds(type))
			if (each.IsGenericType && each.GetGenericTypeDefinition() == typeof(IEnumerable<>))
				return Interface(each);

		return typeof(System.Collections.IEnumerable).IsAssignableFrom(type)
			? Interface(typeof(System.Collections.IEnumerable))
			: null;

		// The non-generic pair yields an `object`, which is what C# yields there too — and
		// what makes `foreach (int n in ...)` over one a conversion the declaration asks for.
		static Iteration Interface(Type enumerable)
		{
			var enumerator = enumerable == typeof(System.Collections.IEnumerable)
				? typeof(System.Collections.IEnumerator)
				: typeof(IEnumerator<>).MakeGenericType(enumerable.GetGenericArguments()[0]);

			var current = enumerator.GetProperty("Current")!;

			return new Iteration(
				enumerable,
				enumerable.GetMethod("GetEnumerator")!,
				typeof(System.Collections.IEnumerator).GetMethod("MoveNext")!,
				current,
				current.PropertyType);
		}
	}

	/// <summary>What a <c>foreach</c> over this value yields, for the form that writes no type.</summary>
	/// <remarks>
	/// Answering rather than throwing: it stands in a guard, and a source nothing can iterate
	/// leaves the reading to the alternatives after it (§8.1). Named for what it answers and
	/// not for the element it names, because <see cref="Element"/> is already what one call to
	/// a collection's <c>Add</c> takes.
	/// </remarks>
	internal static Type? Yielded(Expression? source)
	{
		return source is not null && Iterating(source.Type) is { } plan ? plan.Item : null;
	}

	/// <summary>A <c>foreach</c>, written out as what C# lowers one to.</summary>
	/// <remarks>
	/// The enumerator in a variable of its own, a loop whose test is <c>MoveNext</c>, each
	/// turn beginning by taking <c>Current</c> into the declared name, and — where the
	/// enumerator is disposable — the whole of it inside a <c>finally</c> that disposes it.
	/// The <c>continue</c> label stands at the end of the body, which is where a turn ends.
	///
	/// The declared variable belongs to the block the rule makes around this, and is not
	/// declared here: the text declared it, and what collects a block's declarations is the
	/// state that recorded them.
	///
	/// C# converts what a turn yields to the declared type explicitly — `foreach (int n in`
	/// an <c>IEnumerable</c>`)` is the case it exists for — so an implicit conversion is
	/// taken where there is one and a cast where there is not.
	/// </remarks>
	internal static Expression Iterated(
		ParameterExpression item, Expression source, Expression body, LabelTarget exit, LabelTarget again)
	{
		if (item is null)
			throw new ArgumentNullException(nameof(item));

		if (source is null)
			throw new ArgumentNullException(nameof(source));

		var plan = Iterating(source.Type) ?? throw new InvalidOperationException(
			$"'{source.Type.Name}' cannot be iterated: it has no public 'GetEnumerator' and is no 'IEnumerable'.");

		var enumerator = Expression.Variable(plan.GetEnumerator.ReturnType, "enumerator");
		var current    = (Expression)Expression.Property(enumerator, plan.Current);

		var loop = Expression.Loop(
			Expression.Condition(
				Expression.Call(enumerator, plan.MoveNext),
				Expression.Block(
					Expression.Assign(item, Implicitly(current, item.Type) ?? Expression.Convert(current, item.Type)),
					body,
					Expression.Label(again)),
				Expression.Break(exit),
				typeof(void)),
			exit);

		return Expression.Block(
			[enumerator],
			Expression.Assign(enumerator, Expression.Call(Converted(source, plan.Enumerable), plan.GetEnumerator)),
			typeof(IDisposable).IsAssignableFrom(enumerator.Type)
				? Expression.TryFinally(loop, Expression.Call(enumerator, _dispose))
				: loop);
	}

	// ── Operators: C#'s predefined ones, and the promotion they imply ───────────
	//
	// C#'s binary numeric promotion is its overload resolution over the predefined operators,
	// and it is written that way here: every type of the operator's list both operands
	// convert to is a candidate, and the answer is the one better than all the others. That
	// is what makes `byte + byte` an `int`, `int + uint` a `long`, `uint + 1` a `uint` — the
	// constant fits — and `long + ulong` nothing at all, as in C#. Lifted, where either side
	// is nullable, to the nullable of the same answer. Where either operand is not a
	// predefined numeric type the API is asked as written, which is where a user-defined
	// operator is found — `DateTime - TimeSpan` — and where a refusal is said in its words.

	/// <summary>The type C# promotes the operands to, or null where no predefined operator applies.</summary>
	static Type? Operand(Type[] among, Expression left, Expression? right)
	{
		// The common case: one type already, and one the operator takes.
		if (!ReferenceEquals(left, Null) &&
			(right is null || right.Type == left.Type && !ReferenceEquals(right, Null)) &&
			Array.IndexOf(among, Underlying(left.Type)) >= 0)
			return left.Type;

		if (!Predefined(left) || right is not null && !Predefined(right))
			return null;

		var lifted = IsLifted(left) || right is not null && IsLifted(right);
		var fits   = new List<Type>(among.Length);

		foreach (var each in among)
		{
			var operand = lifted ? Lifted(each) : each;

			if (Converts(left, operand) && (right is null || Converts(right, operand)))
				fits.Add(each);
		}

		foreach (var each in fits)
			if (fits.TrueForAll(other => other == each || BetterTarget(each, other) > 0))
				return lifted ? Lifted(each) : each;

		return null;
	}

	/// <summary>Refuses a `new(…)` with its type left out as an operator's operand (CS8310).</summary>
	/// <remarks>
	/// It converts to every type, so an operator would find one for it — `1 + new()` an
	/// <c>int</c> and `"a" + new()` an <c>object</c> — where C# gives an operator nothing to
	/// type it by and refuses it. `??` is no such operator: its right side is converted to
	/// what its left one is, as C# converts it.
	/// </remarks>
	static void Operated(Expression left, Expression? right)
	{
		if (left is Unmade || right is Unmade)
			throw new InvalidOperationException("An operator cannot be applied to operand 'new()': it has no type of its own.");
	}

	/// <summary>Refuses a switch or a `?:` that met in no type as a plain operator's operand (CS8506/CS0173).</summary>
	/// <remarks>
	/// Asked only once everything above has already failed to give the operator's own resolution a
	/// type for it — a numeric promotion, a lifted nullable, a string beside it. An ordinary operator
	/// never supplies a target the way an assignment, a <c>return</c>, an argument or a cast does, so
	/// there is nothing left here to give such a value a type, and it is refused in the same words it
	/// would have been refused in had nothing anywhere asked for one.
	/// </remarks>
	static void Typeless(Expression left, Expression? right)
	{
		if (left is Targetless one)
			throw one.Refusal();

		if (right is Targetless two)
			throw two.Refusal();
	}

	/// <summary>Whether an operand is one C#'s predefined numeric operators could take.</summary>
	static bool Predefined(Expression operand)
	{
		return ReferenceEquals(operand, Null) || IsNumeric(Underlying(operand.Type));
	}

	/// <summary>An arithmetic operator — <c>+ - * / %</c> — over operands promoted as C# promotes them.</summary>
	internal static Expression Arithmetic(
		Func<Expression, Expression, BinaryExpression> make, Expression left, Expression right)
	{
		Operated(left, right);

		if (Operand(_arithmetics, left, right) is { } type)
			return make(Implicitly(left, type)!, Implicitly(right, type)!);

		Typeless(left, right);

		return make(left, right);
	}

	/// <summary>The unary <c>+</c>, likewise.</summary>
	internal static Expression Arithmetic(Func<Expression, UnaryExpression> make, Expression operand)
	{
		Operated(operand, null);

		if (Operand(_arithmetics, operand, null) is { } type)
			return make(Implicitly(operand, type)!);

		Typeless(operand, null);

		return make(operand);
	}

	/// <summary>A bitwise operator — <c>&amp; | ^</c> — over integers, <c>bool</c>s or one enum.</summary>
	/// <remarks>
	/// An enum's flags are combined as its underlying integers and made the enum again, which
	/// is what C# does and the API has no operator for.
	/// </remarks>
	internal static Expression Integral(
		Func<Expression, Expression, BinaryExpression> make, Expression left, Expression right)
	{
		Operated(left, right);

		if (Operand(_integrals, left, right) is { } type)
			return make(Implicitly(left, type)!, Implicitly(right, type)!);

		Typeless(left, right);

		var (first, second) = Unified(left, right);

		return first.Type == second.Type && Underlying(first.Type).IsEnum
			? Expression.Convert(make(AsUnderlying(first), AsUnderlying(second)), first.Type)
			: make(first, second);
	}

	/// <summary>The unary <c>~</c>, likewise.</summary>
	internal static Expression Integral(Func<Expression, UnaryExpression> make, Expression operand)
	{
		Operated(operand, null);

		if (Operand(_integrals, operand, null) is { } type)
			return make(Implicitly(operand, type)!);

		Typeless(operand, null);

		return Underlying(operand.Type).IsEnum ? Expression.Convert(make(AsUnderlying(operand)), operand.Type) : make(operand);
	}

	/// <summary>A shift: the left side promoted on its own, and the count an <c>int</c>.</summary>
	internal static Expression Shift(
		Func<Expression, Expression, BinaryExpression> make, Expression left, Expression right)
	{
		Operated(left, right);

		if (Operand(_integrals, left, null) is not { } promoted)
		{
			Typeless(left, right);

			return make(left, right);
		}

		var lifted = IsLifted(left) || IsLifted(right);
		var type   = lifted ? Lifted(Underlying(promoted)) : promoted;
		var count  = lifted ? typeof(int?) : typeof(int);

		if (Implicitly(left, type) is { } shifted && Implicitly(right, count) is { } by)
			return make(shifted, by);

		Typeless(left, right);

		return make(left, right);
	}

	/// <summary><c>==</c> and <c>!=</c>: numbers promoted, and otherwise one side converted to the other's type.</summary>
	/// <remarks>
	/// Which is how `s == null` compares a string with a string, `n == 3` a nullable with a
	/// nullable, and `e == 0` an enum with the enum a literal zero converts to.
	/// </remarks>
	internal static Expression Equality(
		Func<Expression, Expression, BinaryExpression> make, Expression left, Expression right)
	{
		Operated(left, right);

		if (Operand(_arithmetics, left, right) is { } type)
			return make(Implicitly(left, type)!, Implicitly(right, type)!);

		Typeless(left, right);

		var (first, second) = Unified(left, right);

		return make(first, second);
	}

	/// <summary><c>&lt; &gt; &lt;= &gt;=</c>: likewise, and an enum ordered by its underlying number.</summary>
	internal static Expression Relational(
		Func<Expression, Expression, BinaryExpression> make, Expression left, Expression right)
	{
		Operated(left, right);

		if (Operand(_arithmetics, left, right) is { } type)
			return make(Implicitly(left, type)!, Implicitly(right, type)!);

		Typeless(left, right);

		var (first, second) = Unified(left, right);

		return first.Type == second.Type && Underlying(first.Type).IsEnum
			? make(AsUnderlying(first), AsUnderlying(second))
			: make(first, second);
	}

	/// <summary><c>&amp;&amp;</c> and <c>||</c>, over operands that are already <c>bool</c> or lift to one.</summary>
	internal static Expression Logical(Func<Expression, Expression, BinaryExpression> make, Expression left, Expression right)
	{
		Operated(left, right);
		Typeless(left, right);

		return make(left, right);
	}

	/// <summary><c>!</c>, over an operand that is already <c>bool</c> or lifts to one.</summary>
	internal static Expression Not(Expression operand)
	{
		Operated(operand, null);
		Typeless(operand, null);

		return Expression.Not(operand);
	}

	/// <summary>A `+` over text, which is <c>string.Concat</c>; null where neither side is a string.</summary>
	/// <remarks>
	/// Written as the API's <c>Add</c> node with the method it runs, so the tree still reads as
	/// the `+` the text wrote. Two strings are joined as strings, and anything else beside a
	/// string as an <c>object</c> — what C#'s own <c>string + object</c> operator takes.
	/// </remarks>
	static Expression? Joined(Expression left, Expression right)
	{
		var leftText  = left.Type == typeof(string);
		var rightText = right.Type == typeof(string);

		if (!leftText && !rightText)
			return null;

		if ((leftText || ReferenceEquals(left, Null)) && (rightText || ReferenceEquals(right, Null)))
			return Expression.Add(
				Implicitly(left, typeof(string))!, Implicitly(right, typeof(string))!, _concatStrings);

		return Expression.Add(Converted(left, typeof(object)), Converted(right, typeof(object)), _concatObjects);
	}

	/// <summary>Two operands of one type where one converts to the other's, and as they are otherwise.</summary>
	static (Expression, Expression) Unified(Expression left, Expression right)
	{
		return left.Type == right.Type ? (left, right)
		: Implicitly(right, left.Type) is { } asLeft ? (left, asLeft)
		: Implicitly(left, right.Type) is { } asRight ? (asRight, right)
		: (left, right);
	}

	/// <summary>An enum as its underlying number, nullable where it was.</summary>
	static Expression AsUnderlying(Expression value)
	{
		var number = Enum.GetUnderlyingType(Underlying(value.Type));

		return Expression.Convert(value, Nullable.GetUnderlyingType(value.Type) is null ? number : Lifted(number));
	}

	/// <summary>
	/// What one reading of this language works out, and <c>System.Linq.Expressions</c> has
	/// nowhere to keep.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The grammar declares this as its `context` (§7.7) and the scope hands one over, so
	/// it lives exactly as long as a parse. It was seven <c>[ThreadStatic]</c> fields and a
	/// <c>Begin</c> that cleared them, which is a discipline rather than a guarantee — and
	/// the discipline failed: the generated <c>TryParseLambda</c> never called it, so one
	/// parse's blocks were still standing when the next one asked and a perfectly good text
	/// was told there was no such name. Nothing here can be forgotten to be cleared, because
	/// nothing survives the call.
	/// </para>
	/// <para>
	/// What is here and not shared includes the `using`s: a text's are its own, and the
	/// next text reads with none. What is not here is what the loaded assemblies say — the
	/// type a full name means, the namespaces there are — which is the same for every
	/// reading and is shared on purpose.
	/// </para>
	/// </remarks>
	[RequiresUnreferencedCode(Trimming)]
	[RequiresDynamicCode(Aot)]
	internal sealed class State
	{
		/// <summary>A reading on behalf of whoever calls this.</summary>
		/// <remarks>
		/// Asked of the call itself — which is why this is never inlined into its scope — so
		/// that a parser used through the generated <c>TryParseLambda</c> sees what one used
		/// through <see cref="Parse(string)"/> sees: public types, and the calling assembly's internal
		/// ones.
		/// </remarks>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public State()
			: this(ResolutionScope.Around(Assembly.GetCallingAssembly()))
		{
		}

		/// <summary>A reading on behalf of an assembly the scope names.</summary>
		/// <remarks>
		/// The form above asks the call who is calling, and that is a stack crawl — ~296 ns,
		/// a quarter of the shortest parse there is — paid once for every reading. A scope
		/// reading many texts asks once and hands the answer to each. And it is a choice as
		/// well as a saving: the assembly is what decides which internal types and members
		/// the text may name.
		/// </remarks>
		/// <summary>A reading for the scope that assembly's own compilation would have.</summary>
		/// <remarks>
		/// <c>ResolutionScope.Around(caller)</c>, written out, so that a caller holding an
		/// assembly need not know the scope exists — which most of them do not.
		/// </remarks>
		public State(Assembly caller)
			: this(ResolutionScope.Around(caller ?? throw new ArgumentNullException(nameof(caller))))
		{
		}

		/// <summary>A reading whose names are looked for in that scope.</summary>
		public State(ResolutionScope scope)
		{
			Reach = scope ?? throw new ArgumentNullException(nameof(scope));

			// The namespaces every text gets, NAMED and not copied: the set is one static array and
			// a reading points at it, so a reading holds five namespaces for no bytes. Copying them
			// into the list below cost 64 bytes of every reading there is, and that figure is
			// arithmetic and not a measurement: `AddRange` of the five sets an empty list’s capacity
			// to five, and a `string[5]` is sixteen bytes of header, eight of length and five
			// references of eight — exactly 64. A reading agreed with it to the byte, but the
			// arithmetic is the ground, since nothing about an instrument can move it.
			//
			// They are not looked for either: one the scope does not hold is simply absent, and
			// looking would walk the closure for a text that may name no type at all (42c6d5b0).
			_defaults = Reach.UsesDefaultImports ? ResolutionScope.DefaultImports : null;

			Members = new MemberResolver(Reach, _imports, _statics, _defaults);
		}

		/// <summary>Where this reading's names are looked for.</summary>
		/// <remarks>
		/// Not `Scope`: that name is taken here by the extent of a block, which is a different
		/// question about a different thing, and one of them had to give.
		/// </remarks>
		internal ResolutionScope Reach { get; }

		/// <summary>What a member is here: the two things it needs from the reading, and nothing else.</summary>
		/// <remarks>
		/// The resolver holds the calling assembly and this reading's `using`s, which is all
		/// that a question about members depends on. Everything it answers can be asked of it
		/// directly, without a text to parse — which is the whole reason it is a thing of its
		/// own and not a set of methods taking the same two arguments over and over.
		/// </remarks>
		internal MemberResolver Members { get; private set; }

		/// <summary>The text being read, where the one reading it said so.</summary>
		/// <remarks>
		/// What a lambda whose parameters say no types is read again over, once they have one.
		/// Set by <see cref="Parse(string, Assembly)"/> and <see cref="TryParse(string, Assembly)"/>
		/// rather than asked of the parse: a construction that asks for the input takes the
		/// whole syntactic half off its methods (GRAM5005).
		/// </remarks>
		internal string? Text { get; set; }

		/// <summary>
		/// The limits the reading began with, which <see cref="Parse(string)"/> and <see cref="TryParse(string)"/>
		/// read once; null where the reading was begun otherwise, and the parser reads the class's own.
		/// </summary>
		internal ParserLimits? Limits
		{
			get
			{
				return _limits;
			}

			init
			{
				_limits  = value;
				MaxDepth = value?.MaxDepth ?? int.MaxValue;
			}
		}

		readonly ParserLimits? _limits;

		/// <summary>
		/// How deep the text, and a type it makes, may nest (<c>ParserLimits.MaxDepth</c>); <c>int.MaxValue</c>,
		/// where nothing set it, asks nothing.
		/// </summary>
		internal int MaxDepth { get; private init; } = int.MaxValue;

		/// <summary>How many readings begun inside this one are open (<see cref="EnterInner"/>).</summary>
		int _inner;

		/// <summary>
		/// One reading more begun inside this one — a hole of an interpolated string, the body of a lambda read
		/// again once its parameters have types: a level of the nesting, refused past <see cref="MaxDepth"/> with
		/// the exception the reading throws past its own.
		/// </summary>
		/// <remarks>
		/// <para>
		/// The reading of the text takes a string as one lexeme and steps over the body of such a lambda, so it
		/// counts no level inside either; each is read afterwards, by a reading of its own, which would count its
		/// levels from the whole limit again. So a string in a hole of a string, as deep as the text writes it,
		/// went unbounded, and cost the square of its depth to read. Such a reading is a level here instead, and
		/// is read with the levels the ones around it left (<see cref="NestedLimits"/>).
		/// </para>
		/// <para>
		/// What the reading around it had spent where it stands is not known here, so that is not taken off: the
		/// readings nest at most <c>MaxDepth</c> deep, the one <c>k</c> deep is held to <c>MaxDepth - k + 1</c>
		/// levels, its own among them, and the text as a whole nests at most <c>MaxDepth × (MaxDepth + 3) / 2</c>
		/// levels — the square of the limit, where a text read in one reading nests no deeper than the limit.
		/// </para>
		/// </remarks>
		internal void EnterInner()
		{
			if (MaxDepth == int.MaxValue)
				return;

			if (_inner >= MaxDepth)
				throw new InsufficientExecutionStackException(DeeperThanAllowed("The input", MaxDepth));

			_inner++;
		}

		/// <summary>The message of a refusal at <paramref name="limit"/> levels: the limit as the user set it, in the singular where it is one.</summary>
		static string DeeperThanAllowed(string subject, int limit)
		{
			return subject + " nests deeper than MaxDepth allows (" +
				limit.ToString(CultureInfo.InvariantCulture) + (limit == 1 ? " level)." : " levels).");
		}

		/// <summary>
		/// Whether the exception is a refusal for depth, by what it says: one a reading begun inside this one
		/// raised, which names the levels it was left (<see cref="NestedLimits"/>) and not the limit the user set.
		/// </summary>
		internal static bool IsDepthRefusal(InsufficientExecutionStackException refusal)
		{
			return refusal.Message.Contains(" nests deeper than MaxDepth allows (", StringComparison.Ordinal);
		}

		/// <summary>The refusal the user's limit makes of one a reading begun inside this one raised (<see cref="IsDepthRefusal"/>).</summary>
		internal InsufficientExecutionStackException Restated(InsufficientExecutionStackException refusal)
		{
			return new InsufficientExecutionStackException(DeeperThanAllowed("The input", MaxDepth), refusal);
		}

		/// <summary>The reading <see cref="EnterInner"/> entered, done.</summary>
		internal void LeaveInner()
		{
			if (MaxDepth != int.MaxValue)
				_inner--;
		}

		/// <summary>
		/// The limits a reading begun inside this one is read with (<see cref="EnterInner"/>): the reading's own,
		/// with as many levels as the readings around it left, the level of the one being begun among them —
		/// the reading counts that one itself as it enters what it reads.
		/// </summary>
		internal ParserLimits? NestedLimits()
		{
			if (MaxDepth == int.MaxValue || _limits is null)
				return _limits;

			return _limits.WithMaxDepth(MaxDepth - _inner + 1);
		}

		/// <summary>How deep each type <see cref="Within(Type)"/> was asked about nests, so that a type is walked once.</summary>
		Dictionary<Type, int>? _depths;

		/// <summary>
		/// The type, where it nests no deeper than <see cref="MaxDepth"/>: one level for an array's element, a
		/// pointer's or a reference's, and one for the arguments of a generic type, a tuple's included.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Asked where the text makes a type in a loop or from a list rather than by nesting — a rank, a step of
		/// a chain, an operator, the elements of a tuple or an array, the arguments of a generic type — since
		/// what nests is held to the limit by the reading itself. A flat tuple is the sharpest of them: its
		/// type nests a level for every seven elements. Past it, the type is refused with the
		/// exception the reading throws past its own: the runtime names, compares and compiles such a type
		/// by recursion of its own, and a few hundred levels end the process on a small stack, in the message
		/// of an operator it does not have as much as anywhere.
		/// </para>
		/// <para>
		/// The walk is a loop over a stack of its own and not a recursion, for the same reason, and what it
		/// learned is kept: a chain asks of a type one level deeper than the one before.
		/// </para>
		/// </remarks>
		internal Type Within(Type type)
		{
			if (MaxDepth == int.MaxValue)
				return type;

			var depths = _depths ??= [];

			if (depths.ContainsKey(type))
				return type;

			var pending = new Stack<Type>();

			pending.Push(type);

			while (pending.Count > 0)
			{
				var top = pending.Peek();

				if (depths.ContainsKey(top))
				{
					pending.Pop();
					continue;
				}

				var deepest = 0;
				var known   = true;

				foreach (var part in PartsOf(top))
				{
					if (depths.TryGetValue(part, out var depth))
					{
						deepest = Math.Max(deepest, depth + 1);
					}
					else
					{
						pending.Push(part);
						known = false;
					}
				}

				if (!known)
					continue;

				if (deepest > MaxDepth)
					throw new InsufficientExecutionStackException(DeeperThanAllowed("The text makes a type that", MaxDepth));

				depths[top] = deepest;
				pending.Pop();
			}

			return type;
		}

		/// <summary>The expression, where its type nests no deeper than <see cref="MaxDepth"/> (<see cref="Within(Type)"/>).</summary>
		internal Expression Within(Expression made)
		{
			if (MaxDepth != int.MaxValue)
				Within(made.Type);

			return made;
		}

		/// <summary>What a type is one level over: an element, or the arguments of a generic type.</summary>
		static Type[] PartsOf(Type type)
		{
			if (type.HasElementType)
				return [type.GetElementType()!];

			return type.IsConstructedGenericType ? type.GenericTypeArguments : [];
		}

		/// <summary>A block's extent, which is the whole of what a scope is.</summary>
		readonly record struct Scope(int From, int To);

		/// <summary>A variable, the name the text calls it, and where that name was written.</summary>
		/// <remarks>
		/// <c>Made</c> counts the declarations made before it, the ones taken back included, so
		/// that a type given to a parameter later is known to be given to this one (<see cref="Bound"/>).
		/// </remarks>
		readonly record struct Declaration(int At, string Name, ParameterExpression Variable, int Made);

		/// <summary>A block as it was written down: its extent, and where the block beginning at the same place ended before it, or 0.</summary>
		readonly record struct Recorded(int From, int To, int Before);

		/// <summary>Every block read, by where it stood, each extent written down once.</summary>
		/// <remarks>
		/// <para>
		/// Recorded by position rather than pushed and popped, and the difference is
		/// backtracking. A guard runs on readings the parse goes on to abandon, so a stack
		/// would be left holding a scope nothing is inside; a position is the same fact
		/// however many times it is written down, and an abandoned reading records an extent
		/// that no surviving name is written inside.
		/// </para>
		/// <para>
		/// The same fact is written down only the once, all the same (<see cref="Scoped"/>). A text
		/// is read more than once wherever a lambda says no types: its body before they are known
		/// and again after, and every lambda inside it each time. Each of those readings closes
		/// the same blocks at the same places, and a list that took every one of them held the
		/// blocks times the readings — 130,000 extents for a thousand lambdas, one inside another.
		/// </para>
		/// </remarks>
		List<Recorded>? _scopes;

		/// <summary>The variables of the lambda being read, in the order they were declared.</summary>
		/// <remarks>
		/// A <c>ParameterExpression</c> is an identity: the one made for <c>(int x)</c> has to
		/// be the very object every <c>x</c> in the body reads, or the compiled lambda closes
		/// over a variable nothing assigns. A list rather than a table by name, because two
		/// blocks beside each other may each declare an <c>x</c> and those are two variables —
		/// which is legal C#, and the whole reason a name is looked up by where it is written.
		/// </remarks>
		List<Declaration>? _declared;

		/// <summary>The first and last place any block reaches, so a position outside them is quick.</summary>
		int _opened = int.MaxValue;

		int _closed;

		/// <summary>
		/// Where the blocks end, by where they begin: a tree over the positions of the text, each
		/// stretch standing over its two halves and holding the furthest end among the blocks that
		/// begin in it, down to a position alone, which holds the end of the block beginning there.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Everything asked about blocks is asked of this — the innermost block a position stands in
		/// (<see cref="Holding"/>), the blocks straight inside another (<see cref="Block"/>), whether
		/// an extent is written down already (<see cref="Scoped"/>) — and every answer takes the
		/// steps it takes to halve the text down to one position, whatever the blocks are and
		/// whatever order they were recorded in.
		/// </para>
		/// <para>
		/// The blocks were kept in a list in the order they begin, and no such list is kept up
		/// cheaply: a block is recorded when it closes, after every block inside it, so it was put
		/// in before all it holds and they were moved to make room. Blocks n deep moved n² of them,
		/// and an answer then walked back over the blocks closed before the position, which had to
		/// be remembered in its turn.
		/// </para>
		/// <para>
		/// Sized by the text (<see cref="Text"/>), and made again wider only for a reading that
		/// did not say what its text was. Kept in pieces (<see cref="Tree"/>), each small enough to
		/// stay off the large-object heap, which one array of the whole tree is from a text of 8 KB on.
		/// </para>
		/// </remarks>
		Tree? _ends;

		/// <summary>
		/// A tree over the positions of a text, as <see cref="_ends"/> keeps it: its nodes numbered
		/// from 1, the root, each node's halves at twice its number and the one after, and the
		/// positions themselves the last <see cref="Wide"/> of them.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Its nodes are held in arrays of 8,192 at most, 32 KB, where they were one array of twice
		/// as many as the text has characters, rounded up to a power of two. An array of 85,000 bytes
		/// or more is put on the large-object heap, which only a full collection gives back, so from
		/// a text of 8 KB on every reading of a text with a block in it cost the host's heap a share
		/// of a full collection: 3,000 readings of a 10 KB text, each block beside the next, made
		/// 124 of them, where 3,000 readings had made none before the tree. In pieces the tree
		/// is no different to the collector than any other short-lived arrays a reading makes.
		/// </para>
		/// <para>
		/// A piece is found by the number's high bits and the node in it by its low bits, a shift
		/// and a mask, which is all a node costs more to reach than it did in one array. A text
		/// under 4 KB is one piece as long as its tree.
		/// </para>
		/// </remarks>
		readonly struct Tree
		{
			public Tree(int wide)
			{
				var nodes  = 2 * wide;
				var pieces = new int[(nodes + Piece - 1) >> Bits][];

				for (var one = 0; one < pieces.Length; one++)
					pieces[one] = new int[Math.Min(Piece, nodes - (one << Bits))];

				Wide    = wide;
				_pieces = pieces;
			}

			/// <summary>How many positions the tree stands over, a power of two: the number of the first of them.</summary>
			public readonly int Wide;

			readonly int[][] _pieces;

			public ref int this[int node] => ref _pieces[node >> Bits][node & (Piece - 1)];

			/// <summary>The nodes in one piece, 8,192, as a power of two.</summary>
			const int Bits  = 13;
			const int Piece = 1 << Bits;
		}

		/// <summary>A block, recorded while the text is read (§8.1).</summary>
		/// <remarks>
		/// <para>
		/// It has to be read rather than built: <c>=&gt;</c> runs children before parents, so
		/// every name inside a block is built before the block itself is, and a scope recorded
		/// there would arrive after the last thing that needed it.
		/// </para>
		/// <para>
		/// A block recorded takes nothing back. It adds one extent, in the steps it takes to reach
		/// its place in <see cref="_ends"/>, and a block read again where it was read before adds
		/// nothing at all. What takes blocks back is a reading given up, and that is
		/// <see cref="Rollback"/>.
		/// </para>
		/// </remarks>
		internal bool Scoped(SourceSpan span)
		{
			var from = span.Start;
			var to   = span.Start + span.Length;

			if (_ends is not { } ends || to > ends.Wide)
			{
				var wide  = 1;
				var least = Math.Max(Text?.Length ?? 0, to);

				while (wide < least)
					wide <<= 1;

				ends  = new Tree(wide);
				_ends = ends;

				if (_scopes is { } written)
				{
					foreach (var one in written)
						ends[one.From + wide] = one.To;

					for (var node = wide - 1; node > 0; node--)
						ends[node] = Math.Max(ends[2 * node], ends[2 * node + 1]);

					Places += wide;
				}
			}

			var known = ends[from + ends.Wide];

			// Read again, and closed where it closed before.
			if (known == to)
				return true;

			if (from < _opened)
				_opened = from;

			if (to > _closed)
				_closed = to;

			// Another end from the same beginning, which is another reading of the same text: what
			// a lookup passed over was passed over for the block as it was.
			if (known != 0)
				_passed++;

			(_scopes ??= []).Add(new Recorded(from, to, known));

			Ends(from, to);

			return true;
		}

		/// <summary>Where the block beginning at a place ends, written into <see cref="_ends"/>; 0 for no block there.</summary>
		void Ends(int from, int to)
		{
			var ends = _ends!.Value;
			var node = from + ends.Wide;

			ends[node] = to;

			for (node >>= 1; node > 0; node >>= 1)
			{
				Places++;

				ends[node] = Math.Max(ends[2 * node], ends[2 * node + 1]);
			}
		}

		/// <summary>
		/// A declaration, made while the text is read (§8.1) — the only moment this grammar
		/// has in the order it is written.
		/// </summary>
		/// <returns>
		/// Whether this reads as a declaration at all. A guard answers rather than throws,
		/// and it has to: <c>when</c> runs during the match, so it also runs on readings the
		/// parse goes on to abandon.
		/// </returns>
		/// <remarks>
		/// What that costs is that an abandoned reading leaves its name behind. It is a name
		/// at a position now, though, so only a use inside the same block can find it — and
		/// where the reading was abandoned, no such use is left.
		/// </remarks>
		internal bool Declare(Type type, string name, SourceSpan at)
		{
			return Holds(Expression.Variable(type ?? throw new ArgumentNullException(nameof(type)), name), name, at);
		}

		/// <summary>The same for a lambda's parameter, which the API names apart.</summary>
		/// <remarks>
		/// <c>Expression.Parameter</c> and <c>Expression.Variable</c> make the same kind of
		/// node, and the API keeps two names for it because a language does: one is what a
		/// lambda is handed and the other is what a block declares. This one reads them apart
		/// because it can — they are two rules — and says so by naming both.
		/// </remarks>
		internal bool Takes(Type type, string name, SourceSpan at)
		{
			return Holds(Expression.Parameter(type ?? throw new ArgumentNullException(nameof(type)), name), name, at);
		}

		/// <summary>The parameters of a lambda that says no types, declared until they have one.</summary>
		/// <remarks>
		/// Each stands as an <c>object</c>, which is enough for a name in the body to be known
		/// while the body is read to find where it ends — nothing is built of it then.
		/// <see cref="Deferred"/> puts the typed parameter in its place before the body is read
		/// again.
		/// </remarks>
		internal bool Awaits(Awaited[] parameters, SourceSpan at)
		{
			foreach (var one in parameters ?? throw new ArgumentNullException(nameof(parameters)))
				Holds(Expression.Parameter(typeof(object), one.Name), one.Name, new SourceSpan(one.At, one.Name.Length));

			var unsettled = _unsettled ??= [];
			var pending   = new Pending(unsettled.Count, at.Start + at.Length, Array.ConvertAll(parameters, static one => one.At));

			unsettled.Add(pending);
			(_open ??= []).Add(pending.Key);

			var waiting = _waiting ??= [];

			foreach (var place in pending.Parameters)
			{
				if (!waiting.TryGetValue(place, out var those))
					waiting[place] = those = [];

				those.Add(pending);
			}

			Cover(pending.From, 1);

			return true;
		}

		/// <summary>The extent a body read by <see cref="Awaits"/> turned out to have.</summary>
		/// <remarks>
		/// Every body still open that begins inside the span ends where the span does: the
		/// lambda's own, and any a reading given up inside it left open. They are found by where
		/// they begin among the open ones (<see cref="_open"/>) and leave it once they end, so a
		/// body is settled once and a text of many lambdas does not walk the finished ones again
		/// at every lambda after them.
		/// </remarks>
		internal bool Settles(SourceSpan span)
		{
			var end = span.Start + span.Length;

			var low  = (long)span.Start << 32;
			var high = ((long)end << 32) | uint.MaxValue;

			if (_open is not { } open)
				return true;

			// The body that ends here began last of the open ones, nearly always, and so did any
			// a reading given up inside it left open: they are taken off the top, which asks for
			// nothing to be made. Only where a body begins past this one's end is the range looked
			// for among the rest.
			while (open.Count > 0 && open.Max >= low && open.Max <= high)
			{
				var key = open.Max;

				open.Remove(key);

				Settle(key, end);
			}

			if (open.Count > 0 && open.Max > high)
			{
				var settling = _settling ??= [];

				foreach (var key in open.GetViewBetween(low, high))
					settling.Add(key);

				foreach (var key in settling)
				{
					open.Remove(key);

					Settle(key, end);
				}

				settling.Clear();
			}

			return true;
		}

		/// <summary>A body that was open, ended where the lambda holding it does.</summary>
		void Settle(long key, int end)
		{
			Visited++;

			var one = _unsettled![Pending.Index(key)];

			one.To = end;

			if (!one.Known)
				Cover(end, -1);
		}

		/// <summary>Whether a position is in a body read before the lambda holding it has types.</summary>
		/// <remarks>
		/// <para>
		/// What the forms that ask what a value is worth — `var`, `foreach (var …)` — ask first:
		/// there nothing over the parameters can be built, and the body is read again once it can.
		/// Known by position, as every extent here is, and marked settled by <see cref="Rebind"/>
		/// once the parameters have types — which is what tells the first reading of a body from
		/// the one a call makes, and a lambda nested in a body read again from the one around it,
		/// whose own parameters are declared afresh there and wait for types of their own.
		/// </para>
		/// <para>
		/// Answered by counting the bodies still waiting that hold the position (<see cref="_covered"/>),
		/// and not by walking every body written down: a text of many lambdas with a <c>var</c> in
		/// each walked all the lambdas before it at every one.
		/// </para>
		/// </remarks>
		internal bool Unsettled(SourceSpan at)
		{
			if (_unsettled is null)
				return false;

			var covered = _covered ?? Coverage();
			var count   = 0;

			for (var index = Math.Min(at.Start + 1, covered.Length - 1); index > 0; index -= index & -index)
			{
				Visited++;

				count += covered[index];
			}

			return count > 0;
		}

		/// <summary>A body read before its lambda has types: where it begins, where it ends, and whose parameters wait.</summary>
		/// <remarks>
		/// <paramref name="index"/> is where it stands in <see cref="_unsettled"/>, which is what
		/// <see cref="Rollback"/> takes back by and what tells two bodies that begin at one place
		/// apart in <see cref="_open"/>.
		/// </remarks>
		sealed class Pending(int index, int from, int[] parameters)
		{
			public int From { get; } = from;

			public int To { get; set; } = int.MaxValue;

			public int[] Parameters { get; } = parameters;

			public bool Known { get; set; }

			/// <summary>Where it begins and then where it stands: the order of <see cref="_open"/>.</summary>
			public long Key { get; } = ((long)from << 32) | (uint)index;

			public static int Index(long key)
			{
				return (int)(key & uint.MaxValue);
			}
		}

		/// <summary>Every body read before its lambda had types, in the order they were read.</summary>
		List<Pending>? _unsettled;

		/// <summary>The bodies whose end is not known yet, by where they begin (<see cref="Pending.Key"/>).</summary>
		SortedSet<long>? _open;

		/// <summary>What <see cref="Settles"/> ends, gathered before they leave <see cref="_open"/>.</summary>
		List<long>? _settling;

		/// <summary>The bodies waiting for types, by the place of each parameter that waits, in the order they were read.</summary>
		/// <remarks>
		/// What <see cref="Rebind"/> marks known and then forgets: a body marked known stays known,
		/// so each is marked once, however often its parameter is given a type again.
		/// </remarks>
		Dictionary<int, List<Pending>>? _waiting;

		/// <summary>
		/// How many bodies still waiting for types hold each position of the text, as a tree of
		/// sums over the positions (a Fenwick tree): each body adds one where it begins and takes
		/// it away where it ends.
		/// </summary>
		/// <remarks>
		/// Made the first time <see cref="Unsettled"/> asks, from <see cref="_unsettled"/>, and
		/// kept up to date after that; where a position falls past its end it is dropped and made
		/// again, at the size the bodies then need, the next time it is asked.
		/// </remarks>
		int[]? _covered;

		/// <summary>The tree <see cref="_covered"/>, made from every body still waiting.</summary>
		int[] Coverage()
		{
			var last = Text?.Length ?? 0;

			foreach (var one in _unsettled!)
			{
				Visited++;

				last = Math.Max(last, one.To == int.MaxValue ? one.From : one.To);
			}

			_covered = new int[last + 2];

			foreach (var one in _unsettled)
			{
				if (one.Known)
					continue;

				Cover(one.From, 1);

				if (one.To != int.MaxValue)
					Cover(one.To, -1);
			}

			return _covered!;
		}

		/// <summary>One more or one fewer body waiting from a position on.</summary>
		void Cover(int at, int by)
		{
			if (_covered is not { } covered)
				return;

			if (at + 1 >= covered.Length)
			{
				_covered = null;

				return;
			}

			for (var index = at + 1; index < covered.Length; index += index & -index)
				covered[index] += by;
		}

		/// <summary>A body that waited for types is no longer counted as waiting.</summary>
		void Uncover(Pending one)
		{
			Cover(one.From, -1);

			if (one.To != int.MaxValue)
				Cover(one.To, 1);
		}

		/// <summary>
		/// How many entries a reading has looked at to answer for the lambdas read before their
		/// types: what is settled, what is given its types, and what is still read without them.
		/// </summary>
		/// <remarks>
		/// <para>
		/// The same instrument as <see cref="Places"/>, for the same reason: what a text of many
		/// lambdas costs is ASSERTED as a count, which is the same on every machine, and not timed
		/// on a quiet one. A text of n lambdas that say no types looks at a number of entries
		/// proportional to n; walking every entry written so far at every lambda made it n².
		/// </para>
		/// <para>
		/// Eight bytes on every reading, and an increment on paths that already read an entry.
		/// </para>
		/// </remarks>
		internal long Visited;

		/// <summary>A parameter declared by <see cref="Awaits"/>, given the type it turned out to have.</summary>
		/// <remarks>
		/// <para>
		/// Every declaration of it, since reading the body again reads any lambda nested in it
		/// again too, and that declares its own parameters a second time at the same place.
		/// </para>
		/// <para>
		/// Not by writing the type into each of them, which walked every declaration in the text
		/// for every parameter given a type: the latest type given at a place is kept here
		/// (<see cref="_rebound"/>) with the number of declarations made by then, and a
		/// declaration at that place made before it reads that type (<see cref="Bound"/>). Every
		/// type given at the place was written over every declaration there that existed, so
		/// the latest is what each of them held; one made after it holds its own.
		/// </para>
		/// </remarks>
		void Rebind(Awaited parameter, ParameterExpression typed)
		{
			if (_waiting is not null && _waiting.TryGetValue(parameter.At, out var those))
			{
				foreach (var one in those)
				{
					Visited++;

					if (one.Known)
						continue;

					one.Known = true;

					Uncover(one);
				}

				those.Clear();
			}

			(_rebound ??= [])[parameter.At] = new Rebound(parameter.Name, typed, _made);
		}

		/// <summary>The latest type a parameter was given at a place, and how many declarations had been made by then.</summary>
		/// <remarks>
		/// By the place alone: a parameter's place is where its name is written, so every type
		/// given there is given to the same name.
		/// </remarks>
		readonly record struct Rebound(string Name, ParameterExpression Variable, int Made);

		Dictionary<int, Rebound>? _rebound;

		/// <summary>How many declarations this reading has made, the ones taken back included.</summary>
		int _made;

		/// <summary>The variable a declaration stands for now: its own, or the type its parameter was given since.</summary>
		ParameterExpression Bound(Declaration declaration)
		{
			if (_rebound is not null &&
				_rebound.TryGetValue(declaration.At, out var rebound) &&
				declaration.Made < rebound.Made &&
				string.Equals(declaration.Name, rebound.Name, StringComparison.Ordinal))
			{
				return rebound.Variable;
			}

			return declaration.Variable;
		}

		bool Holds(ParameterExpression variable, string name, SourceSpan at)
		{
			(_declared ??= []).Add(new Declaration(at.Start, name, variable, _made++));

			if (_byPlace is not null)
				Index(_declared.Count - 1, name, at.Start);
			else if (_declared.Count > Indexed)
				Index();

			return true;
		}

		/// <summary>How many declarations a reading may hold before indexing them pays.</summary>
		/// <remarks>
		/// <para>
		/// The indexes below answer where a name was declared and what a block declares without
		/// reading every declaration in the text, which is what makes a text of blocks cost its
		/// length. They also cost two collections and a list per name to build, and <c>(int x) => x</c>
		/// declares ONE name: indexing it costs 360 bytes on a parse of 864. That pair is a control
		/// and not a row: the same text read at <see cref="Indexed"/> nought against int.MaxValue in
		/// one process, each figure read again until two rounds agreed to the byte and the pair taken
		/// in both orders (2026-09-27). Every row of the language’s own yardstick paid it, the short
		/// ones 8 to 16% of their time with it.
		/// </para>
		/// <para>
		/// So a reading walks what it has written until there is enough of it to be worth indexing,
		/// and builds the indexes when it passes this. A walk over so few is what the indexes replaced
		/// and is bounded by this number, so nothing here can grow with the text; what grows with the
		/// text is indexed, and the count that says so (<see cref="Places"/>) counts both paths.
		/// </para>
		/// <para>
		/// A field, and settable, for a reason that is not about speed: there are two paths through
		/// every question about a name now, and every ordinary text lands on ONE of them — almost all
		/// of them on the walk and a few long ones on the index — so either could be wrong and nothing
		/// would say so. A reading built with this at nought indexes its first declaration and one
		/// built with it at <see cref="int.MaxValue"/> never indexes at all, and the same texts are put
		/// through both (IndexThresholdTests). On the reading and not a static, so that two readings at
		/// once cannot change each other's answer.
		/// </para>
		/// </remarks>
		internal int Indexed = 16;

		/// <summary>Everything written down so far, put into the indexes in one pass.</summary>
		void Index()
		{
			_named   = new Dictionary<string, List<int>>(StringComparer.Ordinal);
			_byPlace = [];
			_jumps   = null;

			for (var index = 0; index < _declared!.Count; index++)
				Index(index, _declared[index].Name, _declared[index].At);
		}

		/// <summary>One declaration put into both indexes.</summary>
		void Index(int index, string name, int at)
		{
			if (!_named!.TryGetValue(name, out var places))
				_named[name] = places = [];

			// A place put in between moves every place after it, and what was passed over from
			// those places may now pass over this one as well: it is all forgotten, which costs no
			// more than the move. A place written over is the same position, so what was passed
			// over stays as it was (Find).
			if (Place(places, index, at, out var low) &&
				_jumps is not null && _jumps.TryGetValue(name, out var jumps) && low < jumps.Count)
			{
				jumps.Insert(low, default);

				for (var after = low + 1; after < jumps.Count; after++)
					jumps[after] = default;
			}

			Place(_byPlace!, index, at, out _);
		}

		/// <summary>A declaration written into an index of places, in the order the text has them.</summary>
		/// <remarks>
		/// <para>
		/// Both indexes are read by where a name is written rather than by the order the
		/// declarations were made in, and both are therefore kept in that order. Kept in it, and
		/// not sorted into it: within one reading the places only grow, so this appends.
		/// </para>
		/// <para>
		/// A place already here is the SAME declaration read a second time — a position in a
		/// text is one declaration, whatever a reading given up and begun again does with it —
		/// and the reading that stands is the last, so it is written over. That is also what keeps
		/// this from growing a middle: a body read three times would otherwise put its second and
		/// third readings in between, moving the tail each time.
		/// </para>
		/// </remarks>
		/// <returns>Whether the place was put in rather than written over, at <paramref name="low"/>.</returns>
		bool Place(List<int> places, int index, int at, out int low)
		{
			low = From(places, at);

			if (low < places.Count && Written(places[low]) == at)
			{
				places[low] = index;

				return false;
			}

			places.Insert(low, index);

			return true;
		}

		/// <summary>Where a place's declaration is written, or past the end for one that is gone.</summary>
		/// <remarks>
		/// A reading given up takes declarations off the end of the list while an index keeps its
		/// places (<see cref="_named"/>). Such a place answers with the end of the text, so that it
		/// stands last in the order and a search over it is not thrown off by it; what the place
		/// means is read where the place is read.
		/// </remarks>
		int Written(int index)
		{
			return index < (_declared?.Count ?? 0) ? _declared![index].At : int.MaxValue;
		}

		/// <summary>The first place at or after a position, in an index kept in the text's order.</summary>
		int From(List<int> places, int at)
		{
			var low  = 0;
			var high = places.Count;

			while (low < high)
			{
				var middle = low + ((high - low) >> 1);

				if (Written(places[middle]) < at)
					low = middle + 1;
				else
					high = middle;
			}

			return low;
		}

		/// <summary>How many places of these indexes a reading has looked at.</summary>
		/// <remarks>
		/// <para>
		/// Here so that the property these indexes exist for can be ASSERTED, and not only timed:
		/// a text of n blocks looks at a number of places proportional to n, and every defect
		/// these indexes were built against made it proportional to n². The four places it is
		/// counted are the four walks there are — a use looking back for its declaration, a block
		/// reading the declarations inside it, a position looking out for the block that holds it,
		/// and the order of the blocks when it has to be worked out, which counts as the blocks it
		/// reads.
		/// </para>
		/// <para>
		/// A count is the instrument a scaling gate wants. A time needs a quiet machine and says
		/// nothing without one: the time gate this replaces read 1.69 on a shared runner (CI
		/// 36230002599, Linux, 2026-09-26) for a shape whose count is flat, which is past the bound
		/// a square would have to clear. A count needs no window, no tiering switch and no margin;
		/// it is the same number on every machine.
		/// </para>
		/// <para>
		/// <b>The cost, chosen and measured.</b> Eight bytes on every reading, which ship: a reading
		/// is 240 bytes with this and 232 without (2026-09-26, allocated bytes over 100,000 of them),
		/// and four increments on paths that already do a lookup or an array read. Bought so that the
		/// scaling of a text of blocks is ASSERTED on any machine rather than timed on a quiet one,
		/// after a time gate on the same property failed on CI at 1.69 for the runner's reasons. The
		/// threshold beside it is free by measurement, the same 240 either way, since a fourth-word
		/// field lands in padding the reading already had.
		/// </para>
		/// </remarks>
		internal long Places;

		/// <summary>How many blocks are written down, for a test to count: each once, however often its text was read.</summary>
		internal int Extents => _scopes?.Count ?? 0;

		/// <summary>Every declaration by where it is written, as places in the list of them.</summary>
		/// <remarks>
		/// What a block reads to find its own, and the reason it does not read them all. Kept in
		/// the order of the text by <see cref="Place"/>, under the same rule about a reading given
		/// up as <see cref="_named"/>.
		/// </remarks>
		List<int>? _byPlace;

		/// <summary>Every declaration by the name it was written with, as places in the list above.</summary>
		/// <remarks>
		/// <para>
		/// A use of a name asks which declarations could be it. Without this the answer was read
		/// by walking every declaration in the text and comparing strings, which over a text of
		/// n declarations with n uses is n² comparisons — 400 sibling blocks each declaring a name
		/// of its own took 47 ms against 100's 1.8, and the scan was what was left of it after
		/// the blocks were worked out once.
		/// </para>
		/// <para>
		/// <b>The rule about a reading that was given up, which is the whole of what is subtle
		/// here.</b> A rollback takes declarations off the end of the list, and the places kept
		/// here are places IN that list, so some of them may no longer be there — or worse, may
		/// have been taken by a declaration written since. Rebuilding this on every rollback was
		/// measured and is not the answer: a reading is given up constantly, and every one of
		/// them paid for the whole index. So a place is checked where it is READ, in two ways
		/// that are needed together:
		/// </para>
		/// <list type="bullet">
		/// <item>a place past the end of the list is gone, and since the places are in increasing
		/// order they come off the tail;</item>
		/// <item>a place still inside the list may hold a declaration written since the rollback,
		/// and one of a different name — so the name is compared there, and a place whose
		/// declaration no longer carries this name is passed over.</item>
		/// </list>
		/// <para>
		/// Where a place was taken by a declaration of the SAME name, it is a real declaration of
		/// it and answering with it is right; it is named twice in this list and that changes no
		/// answer, since what is chosen among them is the innermost and latest.
		/// </para>
		/// </remarks>
		Dictionary<string, List<int>>? _named;

		/// <summary>The variable that name means where it is written.</summary>
		/// <remarks>
		/// <para>
		/// A declaration is visible from where it stands to the end of the block holding it,
		/// which is C#'s rule and is what these two positions decide between them. The
		/// innermost block wins, so an inner one shadows: where C# refuses that outright
		/// (CS0136) this reads the nearer name, which is the more permissive of the two and
		/// turns no valid C# into something else.
		/// </para>
		/// <para>A parameter is written outside every block and is therefore in all of them.</para>
		/// </remarks>
		internal ParameterExpression Named(string name, SourceSpan at)
		{
			return Find(name, at) ?? throw new FormatException(NothingNamed(name));
		}

		/// <summary>
		/// Whether that name means a variable where it is written — the same question
		/// <see cref="Named"/> answers, asked before anything is built of it.
		/// </summary>
		/// <remarks>
		/// A `Name` is read speculatively: `Math.Max(x, 1)` reads `Math` as one before
		/// finding out it is a type, and every compound assignment reads its target as one
		/// before finding out which operator follows. A construction that throws for a name
		/// the next alternative reads perfectly well is a construction that only works
		/// because it runs late — true of the tape and not of a carrier that builds where it
		/// reads (`CarrierKind.Immediate`), and not something a grammar should rest on
		/// either way. So the rule refuses instead, in a `when`, and what is refused is
		/// remembered here: a name nothing declares is worth saying so about, and a parse
		/// that ends there has no other way to say it.
		/// </remarks>
		internal bool Knows(string name, SourceSpan at)
		{
			if (Find(name, at) is not null)
				return true;

			Refuse(at.Start, NothingNamed(name), name);

			return false;
		}

		/// <summary>An entry after a member initializer that is not one: refused, saying so.</summary>
		/// <remarks>
		/// Braces that begin `Name =` set members, and C# refuses anything else among them
		/// (CS0747). Never true: the guard that asks is there for the message alone.
		/// </remarks>
		internal bool Strays(SourceSpan at)
		{
			Refuse(at.Start, "An initializer that sets members cannot add elements as well; every entry in it has to be 'Name = ...' or '[index] = ...'.");

			return false;
		}

		/// <summary>An assignment among the elements of a collection initializer: refused, saying so.</summary>
		/// <remarks>
		/// The mirror of <see cref="Strays"/>: braces that begin with an element add elements, and C#
		/// refuses a member initializer among them (CS0747). Never true, for the same reason.
		/// </remarks>
		internal bool Assigns(SourceSpan at)
		{
			Refuse(at.Start, "An element of a collection initializer cannot be an assignment, and members cannot be set among elements.");

			return false;
		}

		/// <summary>Why a guard refused, kept where it is the furthest refusal yet.</summary>
		/// <param name="at">Where what was refused begins.</param>
		/// <param name="why">What to say about it.</param>
		/// <param name="name">The word, where what was refused is a word as a name; null for any other refusal.</param>
		void Refuse(int at, string why, string? name = null)
		{
			if (at >= _refusedAt)
			{
				_refusedAt = at;
				_refusal   = why;

				if (name is not null)
				{
					_nameRefusal = why;
					_nameRefused = name;
				}
			}
		}

		int     _refusedAt = -1;
		string? _refusal;

		/// <summary>The last refusal of a word as a name, and the word: the refusal kept is of a name where it is this very string.</summary>
		/// <remarks>
		/// Beside the refusal rather than in the <see cref="Checkpoint"/>, which is what a test records
		/// of every refusal: a reading given up puts back a refusal of its own, which is then no
		/// longer this one and is told as it is.
		/// </remarks>
		string? _nameRefusal;
		string? _nameRefused;

		/// <summary>Where the last <c>var</c> was read as the beginning of a declaration (<see cref="Typed"/>).</summary>
		/// <remarks>
		/// A fact about the text rather than about a reading, so a reading given up takes nothing
		/// back of it. One place is enough: a declaration reads its <c>var</c> before a statement
		/// reads the same word as an expression, and what it reads between the two holds no other
		/// declaration outside the block of a lambda.
		/// </remarks>
		int _inferredAt = -1;

		/// <summary>How much a reading had written down, to go back to.</summary>
		internal readonly record struct Checkpoint(
			int Scopes, int Declared, int Unsettled, int Imports, int Aliases, int Statics,
			int RefusedAt, string? Refusal, bool Deferred);

		/// <summary>Where this reading stands now.</summary>
		/// <remarks>
		/// For a reader that builds where it reads and has to read the same text again without
		/// building, because a construction refused it: the answer the text owes is what reading
		/// alone would say, from the state it began in (§7.3). Most of what a guard writes is a
		/// fact about a position and is the same written twice; a body read before its types
		/// are known is opened by one guard and closed by another, and a reading cut off between
		/// the two leaves an extent open that would claim everything after it.
		/// </remarks>
		internal Checkpoint Mark()
		{
			return new Checkpoint(
				_scopes?.Count ?? 0, _declared?.Count ?? 0, _unsettled?.Count ?? 0, _imports.Count,
				_aliases?.Count ?? 0, _statics?.Count ?? 0, _refusedAt, _refusal, _deferred);
		}

		/// <summary>Everything written since <paramref name="at"/> taken back.</summary>
		internal void Rollback(Checkpoint at)
		{
			// The blocks that are going leave the tree one at a time, the last first, each handing
			// its place back to what was there before it. What stays is not worked out again.
			if (_scopes is not null)
			{
				for (var index = _scopes.Count - 1; index >= at.Scopes; index--)
					Ends(_scopes[index].From, _scopes[index].Before);
			}

			// What a lookup passed over was worked out from those blocks and declarations too.
			if (_scopes is not null && _scopes.Count > at.Scopes || _declared is not null && _declared.Count > at.Declared)
				_passed++;

			// The places of declarations that are going come off the tail of the index of them: a
			// reading given up takes the last of the text back, and those are the last places.
			// What a rollback leaves behind is read where it is read, never rebuilt here.
			if (_byPlace is not null)
			{
				while (_byPlace.Count > 0 && _byPlace[_byPlace.Count - 1] >= at.Declared)
					_byPlace.RemoveAt(_byPlace.Count - 1);
			}

			// The bodies that are going leave what finds them as well: the open ones by their key,
			// the waiting ones off the tail of each parameter's list, where the latest stand, and
			// the count of the ones that held a position. Bodies that stay are left as they are,
			// ended and known as a reading given up made them, as they always were.
			if (_unsettled is not null)
			{
				for (var index = _unsettled.Count - 1; index >= at.Unsettled; index--)
				{
					var one = _unsettled[index];

					if (one.To == int.MaxValue)
						_open!.Remove(one.Key);

					foreach (var place in one.Parameters)
					{
						if (_waiting!.TryGetValue(place, out var those) && those.Count > 0 && those[those.Count - 1] == one)
							those.RemoveAt(those.Count - 1);
					}

					if (!one.Known)
						Uncover(one);
				}
			}

			Truncate(_scopes,    at.Scopes);
			Truncate(_declared,  at.Declared);
			Truncate(_unsettled, at.Unsettled);
			Truncate(_imports,   at.Imports);
			Truncate(_aliases,   at.Aliases);
			Truncate(_statics,   at.Statics);

			_refusedAt = at.RefusedAt;
			_refusal   = at.Refusal;
			_deferred  = at.Deferred;

			static void Truncate<T>(List<T>? list, int count)
			{
				if (list is not null && list.Count > count)
					list.RemoveRange(count, list.Count - count);
			}
		}

		/// <summary>
		/// What to say about a parse that refused a name, or null where it refused none and
		/// the parser's own message is the one to give.
		/// </summary>
		/// <remarks>
		/// The furthest name refused, and not the one standing where the parse gave up: a
		/// refused name leaves the reading with nowhere to go, and where it stops after that
		/// is a fact about the rest of the text rather than about the mistake. `x + y` with
		/// no `y` gives up at the end of the input, four characters past the word that is
		/// the reason. A reading refused for reading its lambdas again too often says that
		/// instead, whatever else it refused: past that point, what the parse refused is the
		/// limit's doing.
		/// </remarks>
		internal string? Refused()
		{
			if (Overread is { } overread)
				return overread;

			var named = _refusal is not null && ReferenceEquals(_refusal, _nameRefusal);

			return named && Means(_nameRefused!, _refusedAt) ? null : _refusal;
		}

		/// <summary>Whether a word refused as a name means something else where it is written.</summary>
		/// <remarks>
		/// <para>
		/// A word is asked about as a name before anything else it could be: an assignment's target
		/// is read before any other expression, and a type's member after it. So a type, a namespace
		/// or a static class at the head of an expression is refused as a name first and then read
		/// as what it is, and the refusal stayed the one a refused text was answered with:
		/// `Math.Abs(xs.Select(v => v +).Sum())` was told "nothing named 'Math'", of a type, where
		/// what the text lacks is an operand after `+`. Such a word is no name nothing declares,
		/// and the parser's own answer, at the place it gave up, is the one to give.
		/// </para>
		/// <para>
		/// Asked of a refused text alone, once, of the one word its refusal is of, so nothing is
		/// asked of a text that is read. What it means is asked again here rather than noted while
		/// the text is read: the reading that took it for a type may have come before the refusal or
		/// after it, with any number of other types read between the two, and a generic type is not
		/// asked about until it is built. The number of a generic type's arguments is read off the
		/// text after the word, as <c>NamedType</c> read them: the commas inside its angle brackets
		/// and outside any bracket nested in them. A <c>var</c> means something where a declaration
		/// read it as its own.
		/// </para>
		/// </remarks>
		bool Means(string word, int at)
		{
			if (at == _inferredAt || Resolves(word) || Loaded.Has(Reach, word) || Loaded.HasInside(Reach, word))
				return true;

			for (var one = 0; one < (_statics?.Count ?? 0); one++)
				if (HasStatic(_statics![one], word, Reach) || Offers(_statics[one], word, Reach))
					return true;

			if (Text is not { } text)
				return false;

			var index = at + word.Length;

			while (index < text.Length && text[index] is ' ' or '\t' or '\r' or '\n')
				index++;

			if (index >= text.Length || text[index] != '<')
				return false;

			var depth     = 0;
			var arguments = 1;

			for (; index < text.Length; index++)
			{
				switch (text[index])
				{
					case '<' or '(' or '[':   depth++;     break;
					case '>' or ')' or ']':   depth--;     break;
					case ',' when depth == 1: arguments++; break;
				}

				if (depth == 0)
					return Resolves(word + "`" + arguments.ToString(CultureInfo.InvariantCulture));
			}

			return false;
		}

		/// <summary>Where what <see cref="Refused"/> speaks of was written.</summary>
		internal int RefusedAt => _overreadAt >= 0 ? _overreadAt : _refusedAt;

		// ── What a name written as a type means ─────────────────────────────────────

		/// <summary>The namespaces the text's `using`s named, in the order it named them.</summary>
		/// <remarks>
		/// Made at once rather than on the first directive, because <see cref="Members"/> is
		/// handed this very list and must see what is recorded into it after it was handed
		/// over: a `using` is read before the lambda, and the resolver is asked while the body
		/// is.
		/// </remarks>
		readonly List<string> _imports = [];

		/// <summary>The namespaces every text gets, where this reading gets them.</summary>
		/// <remarks>
		/// The scope's own array, pointed at and never copied, and null where the scope leaves them
		/// out (<c>WithoutDefaultImports</c>). A text's own `using`s stay in the list above: the two
		/// are walked one after the other and are PEERS, so which list a namespace is in changes no
		/// answer — what a name means is decided by counting both, which is C#'s rule for a global
		/// using against a written one.
		/// </remarks>
		readonly IReadOnlyList<string>? _defaults;

		/// <summary>A name a `using` gave to a type or a namespace, and what it names.</summary>
		readonly record struct Alias(string Name, Type? Type, string? Space);

		/// <summary>The types a `using static` named, in the order the text named them.</summary>
		/// <remarks>
		/// <para>
		/// A list for the reason <see cref="_imports"/> is one: a reading given up takes back what
		/// it wrote, and taking back a count is truncating a list.
		/// </para>
		/// <para>
		/// Made when the first directive is read and not before. Most texts write none, and a list
		/// per reading was 48 bytes of every one of them — the same shape as the 640 bytes four
		/// collections cost `(int x) => x` before 7430d16e, and felt in the same place: a host
		/// reading many small texts.
		/// </para>
		/// </remarks>
		List<Type>? _statics;

		/// <summary>A `using static`, recorded while the text is read.</summary>
		/// <returns>Whether it may stand. One type named twice is recorded once.</returns>
		internal bool Statically(Type type, SourceSpan at)
		{
			if (type is null)
				throw new ArgumentNullException(nameof(type));

			if (_statics is null)
			{
				_statics = [];

				// The resolver was handed the list that was not there yet, so it is made again now
				// that there is one. Once per text at most, and only for a text that writes the
				// directive; every reading after this one reads the list itself.
				Members = new MemberResolver(Reach, _imports, _statics, _defaults);
			}

			if (!_statics.Contains(type))
				_statics.Add(type);

			return true;
		}

		/// <summary>Whether a bare name is a method a `using static` brought into reach (§8.1).</summary>
		/// <remarks>
		/// Asked where a name is followed by arguments and is NOT a local, a parameter or anything
		/// else the text declared — that way is read first, and C# gives it the name: a local
		/// delegate called as `f(x)` is called even where a `using static` offers an `f` that would
		/// fit. So this guard runs only where the reading would otherwise have refused outright.
		/// </remarks>
		/// <summary>An `if` just read ended with a bare expression, whose `;` a statement takes.</summary>
		/// <remarks>
		/// <para>
		/// The grammar reads an `if` once whether it stands as a statement or as a value, and the
		/// two readings differ only in how it ends (`If`). What the place it stands in has to know
		/// is said here by the guard at the end of the way the `if` took, and asked by the guard
		/// right after it, before anything else is read: <see cref="Bare"/>, <see cref="Owns"/> and
		/// <see cref="Valued"/>. It is a fact about the text that ends at that position, kept with
		/// the position, so a record for another place answers nothing.
		/// </para>
		/// <para>
		/// Not a value of the rule, which would say the same thing: a guard that asks for a value
		/// has it built while the text is read, and on the tape that would build every `if` before
		/// the parse has accepted.
		/// </para>
		/// </remarks>
		internal bool Trails(SourceSpan span)
		{
			_ending = new Ending(span.End, Bare: true, Owned: false, Statement: false);

			return true;
		}

		/// <summary>An `if` just read ended otherwise: with a block, a loop, a statement's own `;`.</summary>
		/// <remarks>
		/// <paramref name="shadowed"/> is true where the last branch is a statement that an
		/// expression reads the beginning of (`Shadowed`): where a value is wanted, the expression
		/// would have been read there and the text would not go on, so the `if` is a statement only.
		/// </remarks>
		internal bool Closes(SourceSpan span, bool shadowed)
		{
			_ending = new Ending(span.End, Bare: false, Owned: false, Statement: shadowed);

			return true;
		}

		/// <summary>An `if` just read took the statement's way, which a value position takes as it is.</summary>
		/// <remarks>
		/// Its last branch was read as a statement's, so the `;` after a bare expression there is
		/// the `if`'s own wherever it stands.
		/// </remarks>
		internal bool Stands(SourceSpan span)
		{
			_ending = new Ending(span.End, _ending.Bare, Owned: _ending.Bare, Statement: false);

			return true;
		}

		/// <summary>Whether the `if` that ends here, standing as a statement, owns the `;` after it.</summary>
		internal bool Bare(SourceSpan span)
		{
			return _ending.At == span.End && _ending.Bare;
		}

		/// <summary>Whether the `if` that ends here, standing where a value is wanted, owns the `;` after it.</summary>
		internal bool Owns(SourceSpan span)
		{
			return _ending.At == span.End && _ending.Owned;
		}

		/// <summary>Whether the `if` that ends here is a value where one is wanted.</summary>
		internal bool Valued(SourceSpan span)
		{
			return _ending.At != span.End || !_ending.Statement;
		}

		/// <summary>How the last `if` read ended: where, and the three things said of it.</summary>
		internal readonly record struct Ending(int At, bool Bare, bool Owned, bool Statement);

		/// <summary>The record above, kept across a reading of another part of the text.</summary>
		/// <remarks>
		/// A construction may read text again — a lambda's body once its types are known, a hole of an
		/// interpolated string — and on the immediate carrier it runs between the guard that ends an
		/// `if` and the guard after it that asks: an `if` whose last branch is a lambda is built, and
		/// the body read, before the statement around it asks whether the `;` is the `if`'s. An `if`
		/// in that body may end where the outer one does, so the reading puts back what it found.
		/// </remarks>
		internal Ending Ended
		{
			get { return _ending; }
			set { _ending = value; }
		}

		Ending _ending = new(-1, Bare: false, Owned: false, Statement: false);

		/// <summary>Whether a `using static` stands at all, asked before anything is read.</summary>
		/// <remarks>
		/// A guard that reads nothing may stand first in a way, and this one is here so that a text
		/// without the directive pays a field read rather than a way tried at every name it writes.
		/// </remarks>
		internal bool Statics()
		{
			return _statics is { Count: > 0 };
		}

		internal bool Calls(string name, SourceSpan at)
		{
			if (name is null)
				throw new ArgumentNullException(nameof(name));

			for (var one = 0; one < (_statics?.Count ?? 0); one++)
				if (Offers(_statics![one], name, Reach))
					return true;

			return false;
		}

		/// <summary>The call a bare name makes, chosen among every type a `using static` named.</summary>
		internal Expression Calling(string name, Expression[] arguments)
		{
			var chosen = Members.Bare(name, arguments);

			return Expression.Call((MethodInfo)chosen.Member, chosen.Arguments);
		}

		/// <summary>The aliases a text has written, in the order it wrote them.</summary>
		/// <remarks>
		/// A list and not a table, for the reason <see cref="_imports"/> is one: a reading that is
		/// given up takes back what it wrote, and taking back a count is truncating a list. There
		/// are never many, and a use reads them by walking. Made at the first alias and not before,
		/// as <see cref="_statics"/> is: a text that writes none should not pay for a list.
		/// </remarks>
		List<Alias>? _aliases;

		/// <summary>A `using` that names a TYPE, recorded while the text is read.</summary>
		/// <returns>
		/// Whether the name may be given. C# refuses an alias whose name is a type in the global
		/// namespace (CS0576) and refuses it where the alias is WRITTEN rather than where the name
		/// is used, which is what this does. It beats a name a `using` brings in, silently, and
		/// that needs nothing here: an alias is read before the `using`s are.
		/// </returns>
		/// <remarks>
		/// The check reads the scope's assemblies and so walks the closure. That is not a hole in
		/// the lazy walk (42c6d5b0): a text that writes an alias names a type by writing it, and
		/// would have walked at that name anyway.
		/// </remarks>
		internal bool Aliases(string name, Type type, SourceSpan at)
		{
			return type is null
				? throw new ArgumentNullException(nameof(type))
				: Names(name, type, null, at);
		}

		/// <summary>A `using` that names a NAMESPACE, recorded the same way.</summary>
		/// <returns>Whether it may be given, and whether that namespace is there at all (CS0246).</returns>
		internal bool Aliases(string name, string space, SourceSpan at)
		{
			return space is null ? throw new ArgumentNullException(nameof(space)) : Names(name, null, space, at);
		}

		/// <summary>Both forms: the name is checked, and the alias written down where it is new.</summary>
		/// <remarks>
		/// The NAME is answered for before what it names is. Both ways of writing an alias come
		/// through here, and a reading that gives up one way and tries the other must refuse for
		/// the same reason either way, or the two readers of this language disagree about which
		/// refusal a text earns: `using S = System.Int32;` under a name already given said "there
		/// is no such namespace" through one and "that name means something else" through the
		/// other, which is the same text refused for two reasons.
		/// </remarks>
		bool Names(string name, Type? type, string? space, SourceSpan at)
		{
			if (name is null)
				throw new ArgumentNullException(nameof(name));

			// C#'s CS0576, in the terms this language has: a type in no namespace IS the global
			// namespace's, and an alias may not be given a name it already has.
			if (Qualified(null, name, Reach).Length > 0)
			{
				Refuse(
					at.Start,
					$"The global namespace contains a definition conflicting with the alias '{name}'.");

				return false;
			}

			for (var one = 0; one < (_aliases?.Count ?? 0); one++)
			{
				if (!string.Equals(_aliases![one].Name, name, StringComparison.Ordinal))
					continue;

				// The same directive read a second time is the same alias, which a reading given up
				// and begun again writes. A different one under the name is C#'s CS1537.
				if (_aliases[one].Type == type && string.Equals(_aliases[one].Space, space, StringComparison.Ordinal))
					return true;

				Refuse(at.Start, $"The alias '{RefusalText.Quoted(name)}' was given another meaning already.");

				return false;
			}

			// What it names, once the name itself is answered for.
			if (space is not null && !Loaded.Has(Reach, space) && !Loaded.HasInside(Reach, space))
			{
				Refuse(at.Start, $"The type or namespace name '{RefusalText.Quoted(space)}' could not be found.");

				return false;
			}

			(_aliases ??= []).Add(new Alias(name, type, space));

			return true;
		}

		/// <summary>The type an alias gives a name, where one does.</summary>
		/// <remarks>
		/// The head of the name is what an alias may give: `L` where `L` names a type, `L.Inner`
		/// where it does and `Inner` is nested in it, and `C.List` where `C` names a namespace. A
		/// namespace alias alone is no type, as it is none in C#. Through a namespace alias the
		/// name can mean two types, as it can written whole, and <paramref name="other"/> is the
		/// second.
		/// </remarks>
		Type? Aliased(string dotted, out Type? other)
		{
			other = null;

			if (_aliases is null || _aliases.Count == 0)
				return null;

			var cut  = dotted.IndexOf('.');
			var head = cut < 0 ? dotted : dotted.Substring(0, cut);
			var rest = cut < 0 ? null : dotted.Substring(cut + 1);

			for (var one = 0; one < _aliases.Count; one++)
			{
				if (!string.Equals(_aliases[one].Name, head, StringComparison.Ordinal))
					continue;

				if (_aliases[one].Space is { } space)
				{
					if (rest is null || Qualified(space, rest, Reach) is not { Length: > 0 } found)
						return null;

					other = found.Length > 1 ? found[1] : null;

					return found[0];
				}

				var type = _aliases[one].Type;

				for (var at = 0; type is not null && rest is not null;)
				{
					var next = rest.IndexOf('.', at);
					var step = next < 0 ? rest.Substring(at) : rest.Substring(at, next - at);

					type = ExpressionParser.Nested(type, step, Reach);
					rest = next < 0 ? null : rest;
					at   = next < 0 ? 0 : next + 1;
				}

				return type;
			}

			return null;
		}

		/// <summary>A `using`, recorded while the text is read (§8.1).</summary>
		/// <returns>
		/// Whether that namespace is there. One that is not is refused, as C# refuses it
		/// (CS0246), and said so about. One named twice is recorded once, which is also what
		/// a reading that reads the directive again writes.
		/// </returns>
		internal bool Imports(string @namespace, SourceSpan at)
		{
			if (@namespace is null)
				throw new ArgumentNullException(nameof(@namespace));

			if (!Loaded.Has(Reach, @namespace) && !Loaded.HasInside(Reach, @namespace))
			{
				Refuse(at.Start, $"The type or namespace name '{RefusalText.Quoted(@namespace)}' could not be found.");

				return false;
			}

			// One the text already wrote, or one it gets anyway: recorded once either way, and a
			// namespace among the defaults needs no place in this list at all.
			if (!_imports.Contains(@namespace, StringComparer.Ordinal) &&
				(_defaults is null || !_defaults.Contains(@namespace, StringComparer.Ordinal)))
			{
				_imports.Add(@namespace);
			}

			return true;
		}

		/// <summary>Whether a declaration beginning with this word declares a variable of the type it names.</summary>
		/// <remarks>
		/// What a type read where a declaration begins asks of its word (`NamedType`): that it names a
		/// type, and that no variable of that name is in reach. Asked by the forms with `var`, which
		/// stand aside where a type named `var` is what the text means, as in C#.
		/// </remarks>
		internal bool Typed(string name, SourceSpan at)
		{
			// Asked only of `var`, and from where the declaration begins, which is the word in a
			// declaration (and `foreach` in a loop, which no name is refused at).
			_inferredAt = at.Start;

			return !Binds(name, at) && Resolves(name);
		}

		/// <summary>Whether a dotted name read so far names a type a member may be read of.</summary>
		/// <remarks>
		/// What `NamedType` asks of a name with no type arguments where `Primary` reads a type before a
		/// member — that its head is no variable, and that it is a type — asked of the text the name was
		/// read as, whose parts may have spaces about their dots.
		/// </remarks>
		internal bool TypeAhead(string text, SourceSpan at)
		{
			if (text is null)
				throw new ArgumentNullException(nameof(text));

			var parts = text.Split('.');

			for (var index = 0; index < parts.Length; index++)
				parts[index] = parts[index].Trim();

			return !Binds(parts[0], at) && Resolves(string.Join(".", parts));
		}

		/// <summary>Whether this name is a type here, asked while the text is read (§8.1).</summary>
		/// <remarks>
		/// This is what tells `(Foo)x` from `(foo)`, which C# needs a rule of its own for: a
		/// parenthesized name is a cast where the name is a type and an expression where it is
		/// not, and the guard answering no is what sends the parse to the other reading. A
		/// name two `using`s both give is a type as well — an ambiguous one, which
		/// <see cref="TypeNamed"/> refuses where it is built.
		/// </remarks>
		internal bool Resolves(string name)
		{
			return Meanings(name, out _, out _) > 0;
		}

		/// <summary>Whether the dotted name read so far, to the end of this part, could still be a type here.</summary>
		/// <remarks>
		/// <para>
		/// Asked of every part <c>NamedType</c> reads, so that a name longer than any type's is not
		/// taken apart again one part at a time (<see cref="Loaded.Depth"/>). A name of a few parts
		/// never asks the scope: listing its types costs once, and only a long name repays it.
		/// </para>
		/// <para>
		/// Counted from where the parts end rather than from the parts, because the parts are a value
		/// the reader would gather into an array for every one of them asked about: a few dozen bytes a
		/// part on every dotted name every text writes, for a question only a long one needs answered.
		/// The count is right because of the order the parts are asked in. The repetition reads them
		/// from the first, one after another, and nothing between two of its turns reads another
		/// dotted name; every reading of the name, a shorter one after a part was given back or the
		/// one that records a refusal, starts again from the first part, whose end is never past the
		/// end of a part asked about before it. So a part ending further on than the last one asked
		/// about is the next, and one that does not is the first of a reading begun again.
		/// </para>
		/// </remarks>
		internal bool Nests(SourceSpan read)
		{
			if (read.Start != _dottedFrom)
			{
				_dottedFrom  = read.Start;
				_dottedParts = 0;
				_dottedEnd   = -1;
				_cutAfter    = -1;
				_cutAt       = -1;
				_headAsked   = false;
			}

			_dottedParts = read.End > _dottedEnd ? _dottedParts + 1 : 1;

			var before = _dottedEnd;

			_dottedEnd = read.End;

			// A head the text declared is no type whatever follows it, so a long name on one is cut
			// where the scope would first be asked, and the scope is not asked: a text that names no
			// type must not walk the closure (ResolutionScope.Around), and a member chain on a
			// parameter names none.
			if (_dottedParts <= Shallow || !HeadBinds(read) && Admits(_dottedParts))
				return true;

			// Where the name stopped being read part by part: after the part before this one, and
			// before this one ends. Every reading of the name stops there.
			_cutAfter = before;
			_cutAt    = read.End;

			return false;
		}

		/// <summary>Whether the head of the dotted name this span begins with is a name the text declared.</summary>
		/// <remarks>
		/// Read off the text, up to where a word must end, because the head is a capture the reader would build
		/// a string for at every part asked about; asked once a name, and only of a long one. Where
		/// the reading did not say what its text is, the answer is no, and the scope is asked.
		/// </remarks>
		bool HeadBinds(SourceSpan read)
		{
			if (_headAsked)
				return _headBinds;

			_headAsked = true;
			_headBinds = false;

			if (Text is { } text && read.Start < text.Length)
			{
				// Where the head ends, found without asking what a letter is. The runtime's answer is
				// its own Unicode version's, and the grammar's `Word` is the generator's, compiled into
				// the parser: on .NET 8 or .NET Framework a letter new in Unicode 16 ended the head
				// early here, `DꟋ` read as `D`, and a declared `D` cut a type the text names. Nothing
				// needs asking: the head is a word, and what follows a word here is trivia (a space, a
				// tab or a line break; the grammar has no comments) or the `.` of the next part, none of
				// which a word can hold.
				var end = text.IndexOfAny(HeadEnds, read.Start);

				if (end < 0)
					end = text.Length;

				_headBinds = end > read.Start && Binds(text.Substring(read.Start, end - read.Start), read);
			}

			return _headBinds;
		}

		/// <summary>What may follow the head of a dotted name: the grammar's trivia and the dot of a part.</summary>
		static readonly char[] HeadEnds = ['.', ' ', '\t', '\r', '\n'];

		/// <summary>Whether the parts read before this span's last `.` are as many as <see cref="Nests"/> lets a name take.</summary>
		/// <remarks>
		/// Where they are, the rest of the name is read whole for a generic type's arguments to
		/// follow: a generic name asks nothing while it is read, and one longer than any type in reach
		/// is still read to its arguments and refused where it is built, as it always was. They are
		/// where the `.` stands between the last part <see cref="Nests"/> let a reading take and the
		/// one it did not.
		/// </remarks>
		internal bool Deepest(SourceSpan read)
		{
			return read.Start == _dottedFrom && _cutAfter < read.End && read.End < _cutAt;
		}

		/// <summary>Whether a head and this many parts after it is no longer than a name in reach.</summary>
		bool Admits(int parts)
		{
			return parts <= Shallow || parts < Loaded.Depth(Reach);
		}

		/// <summary>As many parts as any name may have without the scope being asked how deep its types go.</summary>
		const int Shallow = 8;

		/// <summary>How many parts a dotted name has.</summary>
		static int PartsOf(string name)
		{
			var parts = 1;

			foreach (var c in name)
				if (c == '.')
					parts++;

			return parts;
		}

		/// <summary>
		/// Where the dotted name <see cref="Nests"/> counts began, how many parts the last one asked
		/// about closes and where it ends, and the two ends the repetition stopped between.
		/// </summary>
		int _dottedFrom = -1;
		int _dottedParts;
		int _dottedEnd  = -1;
		int _cutAfter   = -1;
		int _cutAt      = -1;

		/// <summary>Whether <see cref="HeadBinds"/> has been asked about the name begun at <see cref="_dottedFrom"/>, and its answer.</summary>
		bool _headAsked;
		bool _headBinds;

		/// <summary>Whether that name is a local, a parameter or something else the text declared.</summary>
		/// <remarks>
		/// <para>
		/// C#'s order: a simple name that binds to a local, a parameter or a variable of a
		/// `foreach` or a `catch` IS that, and is never looked up as a type or a namespace. So a
		/// dotted chain whose head is declared is a member access from its first identifier, and
		/// asking whether the whole chain names a type is work C# does not do.
		/// </para>
		/// <para>
		/// It was also most of the work this did. A FIX dictionary's checks are written over
		/// lambda parameters — `context.Validators.X`, `message.Y`, `entry.Z` — and each of them
		/// was asked of the type tables as a qualified name, under every `using` in the text and
		/// under none, and answered no every time. Over 571 checks that filled the cache of names
		/// that are not there and cleared it three times a pass.
		/// </para>
		/// </remarks>
		internal bool Binds(string name, SourceSpan at)
		{
			return Find(name, at) is not null;
		}

		/// <summary>The type that name means.</summary>
		/// <exception cref="FormatException">It means none.</exception>
		/// <exception cref="InvalidOperationException">It means two, which C# refuses (CS0104).</exception>
		internal Type TypeNamed(string name)
		{
			return Only(name, name);
		}

		/// <summary>The type that name and those arguments mean.</summary>
		/// <remarks>
		/// A generic type is named in metadata by its arity — <c>Func`2</c> — which is one more
		/// thing about the runtime rather than about the language, and so is here rather than
		/// in the grammar. The name looked up is the one the author wrote with the count of
		/// what they wrote it over.
		/// </remarks>
		internal Type Generic(string name, Type[] arguments)
		{
			if (arguments is null)
				throw new ArgumentNullException(nameof(arguments));

			var open = Only(
				name + "`" + arguments.Length.ToString(CultureInfo.InvariantCulture),
				name + "<" + new string(',', arguments.Length - 1) + ">");

			return open.MakeGenericType(arguments);
		}

		/// <summary>The one type a metadata name means, or why there is not one.</summary>
		/// <remarks>
		/// Two meanings of one full name are two assemblies declaring it (CS0433), and said so in
		/// C#'s words, naming both assemblies: the types alone would read the same twice.
		/// </remarks>
		Type Only(string name, string shown)
		{
			return Meanings(name, out var first, out var second) switch
			{
				0 => throw new FormatException($"The type or namespace name '{RefusalText.Quoted(shown)}' could not be found."),
				1 => first!,
				_ when string.Equals(first!.FullName, second!.FullName, StringComparison.Ordinal) =>
					throw new InvalidOperationException(
						$"The type '{Spelled(first)}' exists in both '{first.Assembly.FullName}' and '{second.Assembly.FullName}'."),
				_ => throw new InvalidOperationException(
					$"'{shown}' is an ambiguous reference between '{Spelled(first)}' and '{Spelled(second)}'."),
			};
		}

		/// <summary>
		/// How many types a name means here — written whole, or inside a namespace a `using`
		/// imported — and the first two of them.
		/// </summary>
		int Meanings(string name, out Type? first, out Type? second)
		{
			// A name longer than any type in reach means none, by any of the ways below
			// (Loaded.Depth), and is not walked: the walk asks every prefix of it of every assembly,
			// which for a generic name of n parts, refused only here, was the square of n.
			if (!Admits(PartsOf(name) - 1))
			{
				first  = null;
				second = null;

				return 0;
			}

			// C#'s order, and not a count over equals. A name is looked for in the enclosing
			// namespace first — for a text that declares none of its own, the global one — and
			// the `using`s are consulted only where it means nothing there. So a name written
			// whole, or a bare name the global namespace declares, IS the meaning, and no
			// `using` can make it ambiguous. `Qualified` reads a dotted name as C# reads one:
			// the longest prefix that is a type, then what is nested in it, so the first
			// segment is resolved in the enclosing namespace by construction.
			//
			// Written whole it may still mean two types, where two referenced assemblies declare
			// that full name (CS0433), and then it is those two.
			if (Qualified(null, name, Reach) is { Length: > 0 } written)
			{
				first  = written[0];
				second = written.Length > 1 ? written[1] : null;

				return written.Length;
			}

			// An alias next, and before the `using`s: C# lets an alias beat a name a `using` brings
			// in, with no diagnostic at all, and lets it collide only with the global namespace —
			// which is refused where the alias is written, so nothing is ambiguous here.
			if (Aliased(name, out var other) is { } given)
			{
				first  = given;
				second = other;

				return other is null ? 1 : 2;
			}

			// And a name whose LEFTMOST part is already something here is not offered to the
			// `using`s at all, which is C#'s order for a qualified name: the first identifier is
			// resolved in the enclosing namespace, and where it is found there the `using`s are
			// never consulted for that name. Roslyn, asked rather than assumed: `using A;` where
			// `A` holds a type named `System` with a nested `Math.Max` of its own, and
			// `System.Math.Max(1, 2)` written, is ACCEPTED and answers the global one.
			//
			// It is also most of what the imports cost a text that names one type whole. Before
			// this, `(int x) => System.Math.Max(x, 1)` asked the type tables eight times, five of
			// them under an import that could not hold the name, and walked nineteen prefixes
			// where three questions and four walks are the whole of the question.
			if (Rooted(name))
			{
				first  = null;
				second = null;

				return 0;
			}

			Type? one   = null;
			Type? two   = null;
			var   count = 0;

			for (var at = 0; at < _imports.Count; at++)
				TakeAll(Qualified(_imports[at], name, Reach));

			// And the ones every text gets, after the ones it wrote. They are peers, so the order
			// here decides nothing: `Take` counts what it has not counted, and two namespaces both
			// giving a name make it ambiguous whichever was walked first.
			for (var at = 0; at < (_defaults?.Count ?? 0); at++)
				TakeAll(Qualified(_defaults![at], name, Reach));

			// And what a `using static` named: its nested types are peers of the namespaces above,
			// which is C#'s answer — a nested type from one and a type from the other, both giving
			// one name, is CS0104 exactly as two namespaces are (asked of Roslyn 2026-09-26). So they
			// are counted in the same pass and the ambiguity falls out of the count.
			for (var at = 0; at < (_statics?.Count ?? 0); at++)
				Take(Within(_statics![at], name));

			// A namespace can give a name twice, where two assemblies declare it there, and both
			// count: that is an ambiguity whatever else is imported.
			void TakeAll(Type[] found)
			{
				for (var each = 0; each < found.Length; each++)
					Take(found[each]);
			}

			void Take(Type? found)
			{
				if (found is null || found == one || found == two)
					return;

				if (count++ == 0)
					one = found;
				else
					two ??= found;
			}

			first  = one;
			second = two;

			return count;
		}

		/// <summary>The type a dotted name means inside another type, where it means one.</summary>
		Type? Within(Type outer, string dotted)
		{
			var type = default(Type?);
			var at   = 0;

			while (at <= dotted.Length)
			{
				var next = dotted.IndexOf('.', at);
				var step = next < 0 ? dotted.Substring(at) : dotted.Substring(at, next - at);

				type = ExpressionParser.Nested(type ?? outer, step, Reach);

				if (type is null || next < 0)
					return type;

				at = next + 1;
			}

			return type;
		}

		/// <summary>Whether a bare name is a static member a `using static` brought into reach.</summary>
		/// <remarks>
		/// Not where the text declared the name, which is C#'s order: a local of the name wins.
		/// This way stands after the one that reads a declared name, which settles it everywhere
		/// but before a `[`, where that way stops so that `Postfix` reads the element whole; a
		/// declared `a` whose index is never closed would otherwise be read again here as a static
		/// `a`, index and all.
		/// </remarks>
		internal bool Reads(string name, SourceSpan at)
		{
			if (name is null)
				throw new ArgumentNullException(nameof(name));

			if (Find(name, at) is not null)
				return false;

			for (var one = 0; one < (_statics?.Count ?? 0); one++)
				if (HasStatic(_statics![one], name, Reach))
					return true;

			return false;
		}

		/// <summary>The static member a bare name reads, or why the name means two things.</summary>
		/// <remarks>
		/// C# refuses a bare name that is both a member a `using static` gives and a TYPE in scope,
		/// where a value is wanted (CS0229), and refuses one that two `using static`s both give the
		/// same way. It is not the ambiguity a reference has (CS0104): the two questions are asked
		/// of different things, and only a value can meet this one. Both were asked of Roslyn.
		/// </remarks>
		internal Expression Read(string name)
		{
			var found = default(Type?);

			for (var one = 0; one < (_statics?.Count ?? 0); one++)
			{
				if (!HasStatic(_statics![one], name, Reach))
					continue;

				if (found is not null)
					throw new InvalidOperationException(
						$"'{name}' is an ambiguous reference between '{found.Name}.{name}' and '{_statics[one].Name}.{name}'.");

				found = _statics[one];
			}

			if (found is null)
				throw new FormatException(NothingNamed(name));

			if (Meanings(name, out var written, out _) > 0)
				throw new InvalidOperationException(
					$"'{name}' is an ambiguous reference between '{found.Name}.{name}' and '{written!.Name}'.");

			return StaticMember(found, name, Reach);
		}

		/// <summary>Whether a dotted name's first part is a namespace or a type this scope has.</summary>
		/// <remarks>
		/// The question C# asks of a qualified name before any `using` is consulted. A simple name
		/// is never rooted: the `using`s are the only place it can be found.
		/// </remarks>
		bool Rooted(string dotted)
		{
			var cut = dotted.IndexOf('.');

			if (cut < 0)
				return false;

			var head = dotted.Substring(0, cut);

			return Loaded.Has(Reach, head) || Loaded.HasInside(Reach, head) ||
				Qualified(null, head, Reach).Length > 0;
		}

		static string NothingNamed(string name)
		{
			return $"nothing named '{RefusalText.Quoted(name)}' is declared here.";
		}

		/// <summary>The variable a name means where it is used, or none.</summary>
		/// <remarks>
		/// <para>
		/// Read from the LAST declaration of the name backwards, and the first one visible where
		/// the name is used is the answer. That it is the right one is an argument rather than a
		/// convenience: of two declarations both visible at one place, the blocks holding them
		/// both hold that place, so one is inside the other — and the inner block begins later,
		/// so its declaration was written later. The later of the two is therefore the innermost,
		/// and the first met going backwards. It is also the rule for one place read twice, where
		/// the reading that stands is the last.
		/// </para>
		/// <para>
		/// Reading them all forwards and keeping the innermost gave the same answer and cost the
		/// declarations of that name, at every use of it: a text of 200 blocks each declaring one
		/// `i` walked 200,608 declarations where 50 walked 12,658.
		/// </para>
		/// </remarks>
		ParameterExpression? Find(string name, SourceSpan at)
		{
			var use = at.Start;

			if (_byPlace is null)
				return Nearest(name, use);

			if (!_named!.TryGetValue(name, out var places))
				return null;

			// What a reading that was given up left behind. The rule is written where the list
			// is declared; both halves of it are here.

			while (places.Count > 0 && places[places.Count - 1] >= (_declared?.Count ?? 0))
				places.RemoveAt(places.Count - 1);

			List<Jump>? jumps = null;

			if (_jumps is not null && _jumps.TryGetValue(name, out jumps) && jumps.Count > places.Count)
				jumps.RemoveRange(places.Count, jumps.Count - places.Count);

			// From the use backwards, and not from the end of the text backwards. The places are in
			// the order the text writes them, so everything declared after the use lies past this
			// point and none of it has to be read: over 200 blocks each declaring the same name it
			// was 199,400 places passed over of the 204,230 read, which is the text squared.
			var top   = From(places, use + 1) - 1;
			var index = top;
			var ends  = int.MinValue;
			var found = default(ParameterExpression);

			while (index >= 0)
			{
				// Passed over before, by a lookup from here, and every place it passed over ends
				// before this use: none of them is in scope here either.
				if (jumps is not null && index < jumps.Count && jumps[index].Passed == _passed && jumps[index].Ends <= use)
				{
					var jump = jumps[index];

					ends  = Math.Max(ends, jump.Ends);
					index = jump.To;

					continue;
				}

				Places++;

				var declaration = _declared![places[index]];

				if (declaration.At > use ||
					!string.Equals(declaration.Name, name, StringComparison.Ordinal))
				{
					ends = int.MaxValue;
					index--;

					continue;
				}

				// Declared in a block this use is not inside: the other branch of the same
				// choice, the block before this one. Not a shadow and not an error — simply
				// not a name that is in scope here.
				if (Holding(declaration.At) is { } held && (held.From > use || held.To <= use))
				{
					ends = Math.Max(ends, held.From > use ? int.MaxValue : held.To);
					index--;

					continue;
				}

				found = Bound(declaration);

				break;
			}

			// What this lookup passed over, kept at the place it began from, so that the next one
			// from there or after goes past all of it in one step: a name declared in each of n
			// lambdas side by side was otherwise looked back over n times n.
			if (index < top && ends < int.MaxValue)
			{
				if (jumps is null)
					(_jumps ??= new Dictionary<string, List<Jump>>(StringComparer.Ordinal))[name] = jumps = [];

				while (jumps.Count <= top)
					jumps.Add(default);

				jumps[top] = new Jump(index, ends, _passed);
			}

			return found;
		}

		/// <summary>
		/// Places a lookup passed over: from the place it began at down to <paramref name="To"/>,
		/// not including it, every declaration stood in a block ending at <paramref name="Ends"/> or before.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A place passed over is one whose innermost block ends at or before the use, and that stays
		/// so for any later use: a block recorded later holds the place from outside the one found,
		/// which is then still its innermost, or from inside it, and then ends no later than it did
		/// (<see cref="Holding"/>). A place written over is the same position and so the same block.
		/// What does change it is a reading given up, which takes blocks and declarations back, or a
		/// block read again to another end, and that is what <paramref name="Passed"/> is
		/// for: a jump from before the last of those is not read (<see cref="_passed"/>). A place
		/// put in between moves the places after it, and their jumps are forgotten where it is put.
		/// </para>
		/// <para>
		/// A place whose declaration is not of this name, or written after the use, is passed over
		/// as the walk always did, but a jump over it ends nowhere, so it is never taken: such a place
		/// is one a reading given up left behind, and what it will hold next is not known.
		/// </para>
		/// </remarks>
		readonly record struct Jump(int To, int Ends, int Passed);

		/// <summary>The jumps of each name, beside its places in <see cref="_named"/>.</summary>
		Dictionary<string, List<Jump>>? _jumps;

		/// <summary>How many readings given up have taken blocks or declarations back; a jump is good only within one.</summary>
		int _passed = 1;

		/// <summary>The nearest declaration of a name before a use, by reading what is written down.</summary>
		/// <remarks>
		/// What <see cref="Find"/> does where a reading has written too little to index
		/// (<see cref="Indexed"/>), and it answers the same: the declaration nearest BEFORE the use
		/// whose block the use stands in, and the later of two written at one place. Reading them all
		/// is bounded by that number and so cannot grow with the text.
		/// </remarks>
		ParameterExpression? Nearest(string name, int use)
		{
			var declared = _declared;

			if (declared is null)
				return null;

			var found = default(ParameterExpression);
			var wrote = int.MinValue;

			for (var index = 0; index < declared.Count; index++)
			{
				Places++;

				var declaration = declared[index];

				if (declaration.At > use || declaration.At < wrote ||
					!string.Equals(declaration.Name, name, StringComparison.Ordinal))
					continue;

				if (Holding(declaration.At) is { } held && (held.From > use || held.To <= use))
					continue;

				found = Bound(declaration);
				wrote = declaration.At;
			}

			return found;
		}

		/// <summary>The innermost block a position stands in, or none for the lambda itself.</summary>
		/// <remarks>
		/// <para>
		/// Asked for every declaration a name could mean, at every use of that name, and for every
		/// declaration a block might hold (<see cref="Block"/>).
		/// </para>
		/// <para>
		/// It is the block beginning last at or before the position, of those that reach past it:
		/// blocks nest or stand apart, never overlap, so one that begins later and still holds the
		/// position is inside every other that does. <see cref="_ends"/> is kept for that question.
		/// The stretches at and before the position are read nearest first, each as wide as it can
		/// be, until one holds a block reaching past the position; then down into it, to the right
		/// wherever the right half holds such a block. Either way is the height of the tree, with no
		/// walk back over the blocks that closed before the position and nothing kept from one
		/// answer for the next.
		/// </para>
		/// <para>
		/// The answer is the innermost block RECORDED, and a block is recorded when it closes. Of
		/// two blocks holding a position the inner closes first, so a block found is the innermost
		/// the position will have, and none found may only mean that its block has not closed yet.
		/// </para>
		/// <para>
		/// No blocks at all is the common case and stays as cheap as it was, which is measured:
		/// a text that declares nothing inside a block asks this thousands of times for nothing.
		/// </para>
		/// </remarks>
		Scope? Holding(int position)
		{
			if (_ends is not { } ends)
				return null;

			// Outside every block there is, which no walk can change. The lambda's own parameters
			// stand before the first block and are asked about at every use of them.
			if (position < _opened || position >= _closed)
				return null;

			var wide = ends.Wide;
			var node = position + wide;

			while (ends[node] <= position)
			{
				Places++;

				// The stretch before this one, as wide as a stretch ending there can be.
				while ((node & 1) == 0)
					node >>= 1;

				if (node == 1)
					return null;

				node--;
			}

			while (node < wide)
			{
				Places++;

				node = ends[2 * node + 1] > position ? 2 * node + 1 : 2 * node;
			}

			return new Scope(node - wide, ends[node]);
		}

		/// <summary>The innermost of these extents holding a position, or none.</summary>
		Scope? Innermost(List<Scope>? among, int position)
		{
			var innermost = default(Scope?);

			foreach (var scope in among ?? [])
				if (scope.From <= position && position < scope.To &&
					(innermost is not { } known || scope.From > known.From))
					innermost = scope;

			return innermost;
		}

		// ── Where a jump goes ───────────────────────────────────────────────────────
		//
		// A loop, a switch and a lambda each stand over what is read inside them as a mark
		// (§7.8): `Reading.Loop`, `Reading.Switch`, `Reading.Lambda`. A jump is built under the
		// marks of everything it is written in, and what it leaves is the nearest one of the
		// kind it may leave — a `break` a loop or a switch, a `continue` a loop, a `return` a
		// lambda — and never one outside the lambda it is in. Which one that is, is where it
		// was placed (`parserMarks`): the construct stands under its own mark, so it finds the
		// same place its jumps find, and the label is made by whichever of them asks first.
		//
		// Nothing here is written while the text is read, so nothing is left behind by a
		// reading that is given up: the marks of an abandoned reading are abandoned with it.

		/// <summary>Every label made, by what it is for, what the mark it belongs to says, and where that mark was placed.</summary>
		Dictionary<(string Label, Reading Kind, int At), LabelTarget>? _labels;

		/// <summary>Where a <c>break</c> written under these marks goes.</summary>
		internal LabelTarget Exit(ReadOnlySpan<Reading> state, ReadOnlySpan<int> marks)
		{
			var of = Nearest(state, marks, Reading.Loop, Reading.Switch) ??
				throw new FormatException("a 'break' here is inside no loop and no switch.");

			return Labelled("break", of, null);
		}

		/// <summary>Where a <c>continue</c> written under these marks goes.</summary>
		internal LabelTarget Again(ReadOnlySpan<Reading> state, ReadOnlySpan<int> marks)
		{
			var of = Nearest(state, marks, Reading.Loop, Reading.Loop) ??
				throw new FormatException("a 'continue' here is inside no loop.");

			return Labelled("continue", of, null);
		}

		/// <summary>Whether what is read under these marks stands in the outermost lambda.</summary>
		/// <remarks>
		/// One lambda mark and no more: the outermost is the first of them, so anything standing
		/// under exactly one is inside it and inside no other.
		/// </remarks>
		static bool Outermost(ReadOnlySpan<Reading> state)
		{
			var lambdas = 0;

			for (var at = 0; at < state.Length; at++)
				if (state[at] == Reading.Lambda && ++lambdas > 1)
					return false;

			return lambdas == 1;
		}

		/// <summary>The nearest mark of either kind, or none where a lambda stands nearer.</summary>
		/// <remarks>
		/// A lambda is where a jump's reach ends: a <c>break</c> in a lambda written inside a
		/// loop leaves nothing, as in C#, and a <c>return</c> leaves that lambda and not the
		/// one around it. A mark of another concern — <c>checked</c> — is walked past.
		/// </remarks>
		static (Reading Kind, int At)? Nearest(ReadOnlySpan<Reading> state, ReadOnlySpan<int> marks, Reading one, Reading other)
		{
			for (var at = state.Length - 1; at >= 0; at--)
			{
				if (state[at] == one || state[at] == other)
					return (state[at], marks[at]);

				if (state[at] == Reading.Lambda)
					return null;
			}

			return null;
		}

		/// <summary>One label per purpose and mark, made the first time anything asks for it.</summary>
		LabelTarget Labelled(string label, (Reading Kind, int At) of, Type? type)
		{
			var key = (label, of.Kind, of.At);

			if (!(_labels ??= []).TryGetValue(key, out var target))
				_labels[key] = target = type is null ? Expression.Label(label) : Expression.Label(type, label);

			return target;
		}

		/// <summary>A jump to the label of the lambda this is written in.</summary>
		/// <remarks>
		/// The first <c>return</c> in a lambda is what makes its label, and what it yields is
		/// what the label carries — so a later one converts to that, as every later one already
		/// did when there was a single label for the text.
		/// </remarks>
		internal Expression Return(Expression value, ReadOnlySpan<Reading> state, ReadOnlySpan<int> marks)
		{
			if (value is null)
				throw new ArgumentNullException(nameof(value));

			var of = Nearest(state, marks, Reading.Lambda, Reading.Lambda) ??
				throw new FormatException("a 'return' here is inside no lambda.");

			// A `return` in the OUTERMOST lambda gives back what the delegate gives back, so a
			// switch with no natural type, or a `new(…)` with no type written, is typed by that.
			// One inside a lambda written within it gives back what that lambda is handed to,
			// which this knows nothing about, and is left to be refused if nothing else types it.
			if (value is Targetless targetless && Target is not null && Outermost(state))
				value = targetless.Built(Target);

			var target = Labelled("return", of, value.Type);

			return Expression.Return(target, Converted(value, target.Type));
		}

		/// <summary>A call on a value: its own method, or an extension where it has none.</summary>
		/// <remarks>
		/// C#'s order, and C#'s reason for it. An extension method is looked for only where
		/// nothing of the receiver's own fits, so a `using` can never take a method away from
		/// the type that declares one — bringing a namespace into a text changes what names
		/// mean, and must not change what a type does.
		/// </remarks>
		internal Expression Calling(Expression target, string name, Expression[] arguments)
		{
			var chosen = Members.Method(target, name, arguments);

			// An extension method is a static one with the receiver standing first among the
			// arguments — which is what an extension method is — so the member says which of
			// the two forms was chosen and nothing here has to remember.
			return chosen.Member is MethodInfo { IsStatic: true } extension
				? Expression.Call(extension, chosen.Arguments)
				: Expression.Call(target, (MethodInfo)chosen.Member, chosen.Arguments);
		}

		/// <summary>A lambda that says no types, as what builds it once the call knows them.</summary>
		/// <remarks>
		/// <para>
		/// Built as often as it is asked for with different types — a candidate weighed, and
		/// then the one chosen — and <see cref="Unbuilt"/> keeps each. Every build gives the
		/// parameters their types, forgets the label an earlier build made for its
		/// <c>return</c>s, and reads the body again over its own text with
		/// <paramref name="read"/>, which is this reading's own publication of the body, given the limits
		/// the readings around it left (<see cref="NestedLimits"/>).
		/// </para>
		/// <para>
		/// The body has to be read whole: a reading that stops short of where the first one
		/// ended read a different body, and says so.
		/// </para>
		/// </remarks>
		/// <remarks>
		/// The body is read again as a publication of its own, so no mark placed around the
		/// lambda stands over it there: the publication places the lambda's own, at the body's
		/// beginning, and that is where the label its returns go to is kept.
		/// </remarks>
		internal Expression Deferred(
			Awaited[] parameters, Held body, Func<ParserLimits?, string, int, int, State, Match<Expression>> read)
		{
			if (parameters is null)
				throw new ArgumentNullException(nameof(parameters));

			if (read is null)
				throw new ArgumentNullException(nameof(read));

			var text = Text ?? throw new InvalidOperationException(
				"A lambda whose parameters say no types is read again once they have one, " +
				"and this reading was not given its text.");

			_deferred = true;

			return new Unbuilt(parameters.Length, types =>
			{
				var taken = new ParameterExpression[types.Length];

				for (var index = 0; index < types.Length; index++)
					Rebind(parameters[index], taken[index] = Expression.Parameter(types[index], parameters[index].Name));

				var own = (Reading.Lambda, body.At);

				_labels?.Remove(("return", own.Lambda, own.At));

				Reread(body.At, body.Length, text.Length);

				// The body is a level of the nesting, which the reading that stepped over it never
				// counted (EnterInner).
				var ended = Ended;
				Match<Expression> match;

				EnterInner();

				try
				{
					match = read(NestedLimits(), text, body.At, body.Length, this);
				}
				catch (InsufficientExecutionStackException refusal) when (IsDepthRefusal(refusal))
				{
					throw Restated(refusal);
				}
				finally
				{
					LeaveInner();
					Ended = ended;
				}

				// A body refused because a lambda inside it went past the limit says so, and not
				// what the parse saw after the build that refused.
				if (!match.IsSuccess)
					throw new FormatException(Overread ?? match.Error + " at " + match.Position.ToString(CultureInfo.InvariantCulture));

				if (match.Length != body.Length)
					throw new FormatException(
						"Expected the end of the lambda at " +
						(body.At + match.Length).ToString(CultureInfo.InvariantCulture));

				return Lambda(null, Returned(match.Value!, own), taken, text);
			});
		}

		/// <summary>
		/// One more reading of <paramref name="read"/> characters of the text that have been read
		/// before, refused once there are more of them than a text of <paramref name="length"/>
		/// characters allows.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A lambda whose parameters say no types is read again for every type a call could give
		/// them, and a lambda inside its body is read again for every reading of the body around
		/// it. Where each call has one type to give, that is one reading a lambda; where calls
		/// have two and the lambdas nest, it is two readings of the innermost for every level
		/// above it, which C# itself pays as well. The readings are counted here and the text
		/// is refused past a quarter of its length and 32 more, which nothing written by hand
		/// comes near: every reading is a lambda's, and a lambda with the call that takes it
		/// is longer than four characters.
		/// </para>
		/// <para>
		/// An interpolated string reads its holes where it is built, and a string inside a hole
		/// is built again for every reading of the hole, so a build of a string with holes is
		/// counted as one reading as well — one for the whole string, however many holes it has.
		/// </para>
		/// <para>
		/// A reading costs what it reads, so the characters of the bodies read again are counted
		/// as well, and refused past 128 times the text's length: a few readings of a long body
		/// cost as much as many of a short one. A lambda read once is read again only by the lambdas around
		/// it, so a nest of such lambdas reads about half the text again for every level of it,
		/// and one of 64 levels, two lambdas a level, stays at half of that.
		/// </para>
		/// <para>
		/// Counted over the whole reading, nested ones included, and never taken back by
		/// <see cref="Rollback"/>: it counts work done, which a reading given up has done all
		/// the same. Once refused, every reading after it is refused before it begins, so what
		/// is left of the parse costs what a parse with no lambdas would.
		/// </para>
		/// </remarks>
		internal void Reread(int at, int read, int length)
		{
			if (_overreadAt < 0)
			{
				_rereads++;
				_reread += read;

				if (_rereads <= length / 4 + 32 && _reread <= 128L * length)
					return;

				_overreadAt = at;
			}

			throw new FormatException(TooManyRereads);
		}

		/// <summary>What to say of a reading refused by <see cref="Reread"/>, or null where none was.</summary>
		internal string? Overread => _overreadAt < 0 ? null : TooManyRereads;

		const string TooManyRereads =
			"A lambda whose parameters say no types is read again for each type a call could give them and for each " +
			"reading of a lambda around it, and the lambdas in this text would be read again more often than a text this " +
			"long allows. Give their parameters their types: '(int x) => ...' rather than 'x => ...'.";

		/// <summary>How many times a piece of the text was read again, nested readings included.</summary>
		int _rereads;

		/// <summary>How many characters those readings read, nested readings included.</summary>
		long _reread;

		/// <summary>Where the reading that went past the limit would have begun, or -1 while none has.</summary>
		int _overreadAt = -1;

		/// <summary>Whether this reading made a lambda that waits for its types.</summary>
		bool _deferred;

		/// <summary>Whether this reading made a switch that waits for a target type.</summary>
		bool _untargeted;

		/// <summary>The delegate the outermost lambda is being compiled to, where there is one.</summary>
		/// <remarks>
		/// What lets a lambda leave its parameter types out. <c>Compile</c> is handed the
		/// delegate type and so knows them before the text is read; <c>Parse</c> is handed
		/// nothing, and a text that leaves them out is refused there, as C# refuses a lambda
		/// with nothing to convert it to.
		/// </remarks>
		internal Type? Delegated { get; init; }

		/// <summary>Where the construction now being built was written, or -1 before any is.</summary>
		int _where = -1;

		/// <summary>Where the construction now being built was written.</summary>
		/// <remarks>
		/// A refusal from a factory says what is wrong and not where: the factory is handed a
		/// tree and the members it names, and none of those knows what it was read from. So the
		/// construction says it, by recording before it builds — <c>context.Here(parserSpan)</c>
		/// stands where <c>context</c> already stood in the argument list, and C# evaluates
		/// arguments left to right, so it runs first and the factory throws second.
		///
		/// It has to be written INTO the construction and not into a guard beside it. A guard
		/// runs while the text is read; on the tape a construction runs when the reading is
		/// chosen, which is after every guard in the text has run and recorded, so what a guard
		/// left behind would be the end of the parse rather than the place that threw.
		///
		/// What is left here when nothing threw is meaningless, and nothing reads it then.
		/// </remarks>
		internal State Here(SourceSpan at)
		{
			_where = at.Start;

			return this;
		}

		/// <summary>The same, for a refusal that has no position of its own.</summary>
		internal int Where => _where;

		/// <summary>Where the last element of a name that a `=` follows was read.</summary>
		SourceSpan _indexed = new(-1, 0);

		/// <summary>Records an element of a name, read where a `=` follows it.</summary>
		/// <remarks>
		/// Nothing takes it back when the reading is given up. All it says is that these characters
		/// read as an element of a name, which holds for as long as the declarations in scope are
		/// the ones it was read under — whether a word is a name depends on them — and a reading
		/// that asks <see cref="Writes"/> reads those characters under its own declarations, as the
		/// element again or not at all. The last one is enough, because the element before a `=` is
		/// the last thing read before it: any other recorded while it was read stands inside its
		/// brackets and ended earlier.
		/// </remarks>
		internal bool Indexes(SourceSpan at)
		{
			_indexed = at;

			return true;
		}

		/// <summary>Whether what was read there is an element of a name and nothing more.</summary>
		/// <remarks>
		/// Where it is, it is the last element recorded and spans exactly that: an element with a
		/// suffix after it, one inside brackets or an operator, or an operand after one, spans
		/// more, or begins elsewhere. What the record is worth is said at <see cref="Indexes"/>;
		/// <see cref="Written(Expression)"/> does not rest on it alone.
		/// </remarks>
		internal bool Writes(SourceSpan at)
		{
			return at.Start == _indexed.Start && at.Length == _indexed.Length;
		}

		/// <summary>The same element as a place to write rather than a value to read.</summary>
		/// <remarks>
		/// The API keeps the two apart where C# does not: <c>ArrayIndex</c> answers with a value
		/// and cannot be assigned to, <c>ArrayAccess</c> answers with the element itself. Which one
		/// `a[0]` means is decided by which side of the `=` it stands on, which the grammar knows
		/// only once it has read the element as a value (<see cref="ExpressionParser.Indexed"/>):
		/// so an array's (its <c>Get</c> call) is spelled again over the same array and indices, and
		/// an indexer's is the indexer itself; nothing else is respelled. Called on the state that
		/// <c>Here</c> answers, so that what <c>Assigned</c> refuses is placed where the assignment
		/// begins.
		/// </remarks>
		internal Expression Written(Expression element)
		{
			return element is MethodCallExpression { Object: { Type.IsArray: true } array, Method.Name: "Get" } read
				? Expression.ArrayAccess(array, read.Arguments)
				: element;
		}

		/// <summary>Whether a delegate was named, which is what makes an untyped lambda readable.</summary>
		/// <remarks>
		/// Asked before anything is read, so that where there is no delegate the way that reads
		/// one is simply not there: a text that is no lambda is then refused where it always was,
		/// rather than somewhere past a `=>` this way had begun to read.
		/// </remarks>
		internal bool Compiling()
		{
			return Delegated is not null;
		}

		/// <summary>The parameters the guard below declared, in the order they were written.</summary>
		ParameterExpression[]? _given;

		/// <summary>A lambda's parameters, typed by the delegate it is being compiled to.</summary>
		/// <remarks>
		/// A guard, because a declaration has to happen while the text is read and before the
		/// body that names them — the same moment, and the same reason, as <see cref="Takes"/>.
		/// It refuses rather than answers false: by the time it runs a delegate has been named
		/// and a `=>` has been read, so what stands here IS a lambda written for that delegate,
		/// and saying why it does not fit is worth more than letting the parse report what else
		/// it might have wanted.
		/// </remarks>
		internal bool Given(Awaited[] parameters, SourceSpan at)
		{
			if (parameters is null)
				throw new ArgumentNullException(nameof(parameters));

			// Reached only under `Compiling`, which is what says there is one.
			var delegated = Delegated!;

			var types = Unbuilt.Taken(delegated) ??
				throw new InvalidOperationException($"'{delegated.Name}' is no delegate.");

			if (types.Length != parameters.Length)
				throw new InvalidOperationException(
					$"The lambda says {parameters.Length} parameter(s) and '{delegated.Name}' takes " +
					$"{types.Length}.");

			var given = new ParameterExpression[parameters.Length];

			for (var at2 = 0; at2 < parameters.Length; at2++)
			{
				var one = parameters[at2];

				given[at2] = Expression.Parameter(types[at2], one.Name);

				Holds(given[at2], one.Name, new SourceSpan(one.At, one.Name.Length));
			}

			_given = given;

			return true;
		}

		/// <summary>The same parameters, for the lambda the construction builds.</summary>
		internal ParameterExpression[] Given()
		{
			return _given ?? [];
		}

		/// <summary>What the outermost lambda is to give back, where the scope already knows.</summary>
		/// <remarks>
		/// Set by <c>Compile</c>, which is handed the delegate type, and left unset by
		/// <c>Parse</c>, which is handed nothing to type a lambda by. It is the target of the
		/// body and of every `return` in the outermost lambda, and of nothing inside a lambda
		/// written within it — that one gives back what IT is handed to, and this says nothing
		/// about it.
		/// </remarks>
		internal Type? Target { get; init; }

		/// <summary>Said once a value with no type of its own was made, so the walk below is worth taking.</summary>
		internal void Waiting()
		{
			_untargeted = true;
		}

		/// <summary>The whole lambda, with no lambda left in it still waiting for its types.</summary>
		/// <remarks>
		/// One that was handed to a call was built there, and one put in a variable or an array of
		/// a delegate type where it was converted to it. One that was neither — kept in a
		/// <c>var</c>, returned, compared — has nothing to take its types from, and C# refuses
		/// it where this refuses it (CS8917). Asked only of a reading that made one, so a text
		/// without such a lambda is not walked at all.
		/// </remarks>
		internal LambdaExpression Finished(LambdaExpression lambda)
		{
			if (_deferred && Unbuilt.Remains(lambda ?? throw new ArgumentNullException(nameof(lambda))))
				throw new InvalidOperationException(
					"The delegate type could not be inferred: a lambda whose parameters say no types " +
					"takes them from the parameter it is handed to or the delegate it is put in, " +
					"and this one has neither.");

			if (!_untargeted)
				return lambda ?? throw new ArgumentNullException(nameof(lambda));

			// The body of `(…) => switch` is the one place a target reaches that no conversion
			// inside the text passes through: nothing converts the body, because the body is
			// what the lambda is worth.
			if (Target is not null && lambda!.Body is Targetless body)
				lambda = Lambda(null, body.Built(Target), lambda.Parameters, Text);

			// Anything still waiting had no target anywhere — refused in the words it would have
			// been refused in before a target was ever asked for.
			if (Targetless.Remains(lambda!) is { } waiting)
				throw waiting.Refusal();

			return lambda!;
		}

		/// <summary>A lambda written inside an expression, which is a value like any other.</summary>
		/// <remarks>
		/// A `return` inside one leaves it and not the lambda around it, which is what a
		/// `return` means in C#: it leaves the method it is written in. That is why the label
		/// belongs to an extent rather than to the reading — the same answer a `break` gets,
		/// and for the same reason, since both are built before the thing they leave.
		/// </remarks>
		internal Expression Nested(
			Expression body, ParameterExpression[] parameters, ReadOnlySpan<Reading> state, ReadOnlySpan<int> marks)
		{
			if (body is null)
				throw new ArgumentNullException(nameof(body));

			var returned = Returning(body, state, marks);

			// A body with no type of its own is typed by the delegate the lambda is converted to,
			// as C# types it, so the lambda waits for that delegate too.
			if (returned is Targetless waiting)
			{
				Waiting();

				return new Unreturned(waiting, parameters);
			}

			return Lambda(null, returned, parameters, Text);
		}

		/// <summary>The body with the place its returns go to, where any of them do.</summary>
		/// <remarks>
		/// One label for the lambda rather than one per block, because that is what a
		/// <c>return</c> means in C#: it leaves the whole method, from however deep in. The
		/// lambda is also the only place that can hold it — a block is built before the blocks
		/// around it, so no block knows whether it is the outermost.
		/// </remarks>
		internal Expression Returning(Expression body, ReadOnlySpan<Reading> state, ReadOnlySpan<int> marks)
		{
			if (body is null)
				throw new ArgumentNullException(nameof(body));

			// The lambda stands under its own mark, which is the nearest one of its kind.
			var own = Nearest(state, marks, Reading.Lambda, Reading.Lambda) ??
				throw new InvalidOperationException("A lambda is built under the mark of its own.");

			return Returned(body, own);
		}

		/// <summary>The same, for the lambda whose mark is that one.</summary>
		Expression Returned(Expression body, (Reading Kind, int At) own)
		{
			// The label of this lambda and of no other: one written inside it made it, and one
			// written inside a lambda nested in it made that one's instead.
			var returns = _labels is not null && _labels.TryGetValue(("return", own.Kind, own.At), out var made)
				? made
				: null;

			// Where the body is worth what a `return` is worth, the label takes it: control that
			// reaches the end of the body arrives at the label, and what the label is worth
			// there is what fell into it. Written the other way — the label after the body,
			// with a default — the body's own value is computed and thrown away, and a lambda
			// that ends in an expression answers `default` instead of it.
			//
			// Where the body is worth nothing, because every path out of it is a `return`, there
			// is nothing to fall through with and the default is the only thing to put there.
			return returns is null
				? body
				: body.Type == returns.Type
					? Expression.Label(returns, body)
					: Expression.Block(body, Expression.Label(returns, Expression.Default(returns.Type)));
		}

		/// <summary>
		/// A block: the variables it declared, its statements, and the expression it is worth.
		/// </summary>
		/// <remarks>
		/// The variables are the declarations this block holds — the ones whose innermost
		/// block is this one — and not, as they once were, whatever the statements assign to.
		/// That reading was right while a declaration was the only thing that could assign,
		/// and stopped being right the moment `a = 1;` was a statement: it collected the same
		/// variable twice and the tree said so.
		/// </remarks>
		internal Expression Block(Expression[] statements, SourceSpan at, Expression? value)
		{
			if (statements is null)
				throw new ArgumentNullException(nameof(statements));

			var variables = new List<ParameterExpression>();
			var declared  = _declared ?? [];
			var from      = at.Start;
			var to        = at.Start + at.Length;

			// What this block declares: the declarations standing inside its extent, less the ones
			// an inner block holds. Read by where they are, from the first place inside the extent
			// up to the first place outside it, and the extents are what say which block holds one.
			//
			// Walking every declaration in the text instead, once per block, is what made a text of
			// n blocks cost n² — over 200 sibling blocks it read 20,300 declarations where 50 read
			// 1,275 — and no order of building spares it: on the tape nothing is built until the
			// whole text has been read, so the first block built already sees them all.
			//
			// The blocks inside this one are stepped over whole, from where each begins to where it
			// ends, and only what stands between them is read. Reading through them as well cost the
			// same square another way: each of n blocks one inside another read every declaration
			// of all the blocks it holds, only to find that an inner block holds each of them.
			// Where a reading has written too little to index (<see cref="Indexed"/>), what a block
			// declares is found by reading them all, which that number bounds.
			if (_byPlace is null)
			{
				for (var index = 0; index < declared.Count; index++)
				{
					Places++;

					var where = declared[index].At;

					if (where < from || where >= to)
						continue;

					if (Holding(where) is { From: var holds } && holds == from && !Redeclared(declared, index))
						variables.Add(Bound(declared[index]));
				}
			}
			else if (_byPlace is { } places)
			{
				var cursor = from;
				var inner  = from + 1;

				while (cursor < to)
				{
					// The next block beginning inside this one, which is the first to begin at or
					// after where the last one ended. None is the end of this one.
					var begins = to;
					var past   = to;

					if (_ends is { } ends && inner < ends.Wide)
					{
						var wide = ends.Wide;
						var node = inner + wide;

						while (node > 0 && ends[node] == 0)
						{
							Places++;

							// The stretch after this one, as wide as a stretch beginning there can be.
							while ((node & 1) == 1)
								node >>= 1;

							if (node > 0)
								node++;
						}

						while (node > 0 && node < wide)
						{
							Places++;

							node = ends[2 * node] != 0 ? 2 * node : 2 * node + 1;
						}

						if (node > 0 && node - wide < to)
						{
							begins = node - wide;
							past   = ends[node];
						}
					}

					for (var slot = From(places, cursor); slot < places.Count; slot++)
					{
						Places++;

						var index = places[slot];

						// Gone with a reading that was given up, and sorted to the end by `Written`.
						if (index >= declared.Count)
							break;

						var where = declared[index].At;

						if (where >= begins)
							break;

						if (Holding(where) is { From: var holder } && holder == from &&
							!Redeclared(declared, index))
						{
							variables.Add(Bound(declared[index]));
						}
					}

					cursor = inner = past;
				}
			}

			var body = new List<Expression>(statements);

			if (value is not null)
				body.Add(value);

			// Nothing decides what the block is worth beyond this: `Expression.Block` is worth
			// its last expression, whatever that turns out to be. A trailing expression is one,
			// an `if` whose branches agree is one, a statement whose value nobody wanted is one
			// that nobody reads, and a block ending in a `return` never reaches its end at all.
			if (body.Count == 0)
				throw new FormatException("a block has to hold something.");

			return Expression.Block(variables, body);
		}

		/// <summary>Whether the same declaration is written down again after this one.</summary>
		/// <remarks>
		/// A declaration is read more than once where the text is: a body whose lambda had no
		/// types is read before it has them and again after. That is one variable, not one per
		/// reading — the one written last, which is the one <see cref="Find"/> hands every use of
		/// the name.
		/// </remarks>
		bool Redeclared(List<Declaration> declared, int index)
		{
			var declaration = declared[index];

			// A place holds one declaration, and the index keeps the last reading of it, so the
			// question is already answered there: this one stands if it is the one the place holds.
			if (_byPlace is { } places)
			{
				var slot = From(places, declaration.At);

				if (slot < places.Count && Written(places[slot]) == declaration.At)
					return places[slot] != index;
			}

			for (var later = index + 1; later < declared.Count; later++)
				if (declared[later].At == declaration.At &&
					string.Equals(declared[later].Name, declaration.Name, StringComparison.Ordinal))
				{
					return true;
				}

			return false;
		}
	}
}
