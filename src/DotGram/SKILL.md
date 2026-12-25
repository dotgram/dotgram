---
name: dotgram
description: Write, publish and debug .Gram grammars — the notation, its seam with C#, and what the generator's diagnostics mean. Use when a project references the DotGram package, when a file carries a [Gram] attribute or has a .gram extension, or when asked in so many words for a parser written in .Gram. Not for reading a format in C# generally: a regular expression, System.Text.Json or a hand-written reader is often the right answer, and this says nothing about them.
---

# .Gram

A source generator that compiles a grammar into a C# parser during the build. The parser
is ordinary C# in the assembly being compiled: there is no engine reading a grammar at run
time, no runtime package, and nothing to deploy beside the application.

Everything below is checkable. The full specification is [`docs/syntax.md`][syntax], every
diagnostic is [`docs/diagnostics.md`][diagnostics], whole parsers to copy are under
[`examples/`][examples], and the largest grammars written in this notation — Microsoft's
T-SQL, a grammar of over 1,000 rules; ISO SQL:2023 and SQL-92, two more, all three building
one tree of records; an expression language; a FIX message format; and RFC 3986, RFC 5646, RFC 6570 and
RFC 9651 among others — are [`DotGram.Sql`][sql], [`DotGram.ExpressionLanguage`][expressions],
[`DotGram.Finance`][finance] and [`DotGram.Web`][web] — and [`DotGram.QueryLanguage`][query], a query
language for untrusted text translated into the host's `IQueryable` (not yet published).

**Each of those five library packages ships its own `SKILL.md` beside its `README.md`** —
read the one beside the package you are using for what its parsers publish and where they
are easy to get wrong; this file is only the notation they are written in.

[syntax]:      https://github.com/dotgram/dotgram/blob/main/docs/syntax.md
[diagnostics]: https://github.com/dotgram/dotgram/blob/main/docs/diagnostics.md
[examples]:    https://github.com/dotgram/dotgram/tree/main/examples/DotGram.Examples
[web]:         https://github.com/dotgram/dotgram/tree/main/src/DotGram.Web
[expressions]: https://github.com/dotgram/dotgram/tree/main/src/DotGram.ExpressionLanguage
[sql]:         https://github.com/dotgram/dotgram/tree/main/src/DotGram.Sql
[finance]:     https://github.com/dotgram/dotgram/tree/main/src/DotGram.Finance
[query]:       https://github.com/dotgram/dotgram/tree/main/src/DotGram.QueryLanguage

## The order to do it in

1. **Settle what goes in and what comes out** before writing a rule. The result type
   decides most of the grammar, and guessing it late means writing the grammar twice.
2. **Choose the publication**: `parse` for a whole input, `find` for a scan of one.
3. **Write the smallest grammar that recognizes the input** — no result types, no `=>`.
   Compile it. A grammar that recognizes is one that can then be given values.
4. **Give it values**: captures, `: @T` for what a rule builds, `=> @(…)` where the
   construction is not by name. Reach for `@Method` only where the notation cannot say it.
5. **Compile after every step and read the `GRAM` diagnostics.** They are the language's
   own review, and each names the section that governs it.
6. **Only then** reach for specialization, a lexical split or streaming. Each answers a
   problem the plain grammar will have shown you first.
7. **Check one input that must match and one that must not.** A grammar that accepts
   everything passes every test written against what it accepts.

## Where a grammar lives

Two places, and the class it is attached to must be `partial` (`GRAM0002`):

```csharp
using DotGram;

[Gram("""
	Hex   = ['0'..'9' | 'a'..'f' | 'A'..'F']
	Color = '#' & value: Hex{6}

	parse Color
	""")]
public static partial class CssColor;
```

**The attribute is `DotGram.Gram`**, and it is emitted into the compilation rather than
referenced from an assembly — so it exists only once the package is installed, and a file
that forgets the `using` earns `CS0246` from the C# compiler rather than anything from
here. Write `[DotGram.Gram(…)]` where a `using` is unwelcome.

or in a file of its own, named after the class or given to the attribute, and listed so
the generator can see it (`GRAM0003` if it is not):

```xml
<AdditionalFiles Include="Filter.gram" />
```

The file goes to the attribute as its one positional argument, `[Gram("Filter.gram")]` — a
single-line value ending in `.gram` is a path, anything else is grammar text — or the
attribute is bare, `[Gram]`, and reads the file named after the class, `Filter.gram` for
`partial class Filter`. There is no `File =` property.

An inline grammar is a C# raw string literal, so it needs C# 11. A `.gram` file needs
C# 8, the language of the generated code: below it (C# 7.3 is the default of `netstandard2.0`
and `net472`) the build reports `GRAM0010` and generates no parser.

## What comes out

A rule on its own generates no API. A directive does:

| Directive | What it says | Generated |
| --- | --- | --- |
| `parse R` | the whole input is an `R` | `ParseR` — throws `FormatException`; `TryParseR` — a `Match<R>`, or `bool` with `out R value` for only whether |
| `find R` | there are `R`s inside other text | `FindR` — a lazy sequence of `Match<R>` |
| `parse Feed yield : @T` | a complete sequence of consecutive elements | `ParseFeed` — a lazy `IEnumerable<T>` |
| `positional parse R` | as `parse R`, and an `R` may be read where the caller says it begins | also `TryParseR(input, at)`, `TryParseR(input, at, length)` and their `bool` forms with `ref int at` |

Words before the verb are modifiers of the methods, in this order: the access (`internal`,
`private`), then `positional`. Words after the rule say what is read and returned.

Named publications accept a public result contract: `parse R : @Base` returns
`Base` / `Match<Base>` and `find R : @Base` returns `IEnumerable<Match<Base>>`.
Construction stays with the rule; incompatible contracts produce `GRAM4028`.
Use explicit `stream` for reader input on a contracted parse publication.

`yield` is independent of input: add `stream` for a buffered `TextReader`, or
`stream bytes` for a native byte `Stream`. Without `yield`, explicitly buffered
`parse` materializes its declared result. Bare `yield` infers the element type.
Currently the collection must be `Rule*` / `Rule+` through transparent wrappers;
unsafe or unsupported shapes produce `GRAM4027`. Errors occur during enumeration.

`as` names the method instead: `find Row as AllRows`.

```csharp
var value   = CssColor.ParseColor("#12aBcF").Value;      // 12aBcF
var refused = CssColor.TryParseColor("#xyz").IsSuccess;  // false
```

A `Match<T>` carries `IsSuccess`, `Value`, `Error` and `Position`.

Saying where a refusal happened and what was expected there can cost a second reading. Where the
grammar lets the parser read without recording — no `context`, or one it can put back, and no
`recover` — the first reading is quiet and a refused input is read again to describe it; the
`out` form makes no second pass. Where it does not, every reading records and the two forms cost
the same. So on input whose shape you do not control, ask `TryParseR(input, out value)` when you
only need to know: it is never dearer, and on many grammars it is half.

## What a rule can say

```dotgram
Row = "R" & '|' & symbol: Text & '|' & quantity: Digit+ & eol
```

**`name:` is a capture, and it becomes a property of the type the rule generates**, Pascal-cased:
`symbol` is `Row.Symbol`. A rule with captures and no `=>` builds a type of its own, named after
the rule; inside a `=>` the capture is the plain name, `symbol`.

Everything an expression can be:

```dotgram
'x'   'x'i              a character, and one whose case does not matter
"text"   "text"i        a string, likewise — the `i` attaches to the literal alone
['a'..'z' | '_']        an element set: one item, and `|` inside it is union
[\p{Lu} | \p{Nd}]       Unicode categories, .NET's spelling, over characters
[^ '|' | '\n']          the complement: one item that is none of these
[@IsDigit]              a C# predicate, `bool M(char c)`, as a set member

a & b                   sequence — a connector is always required, there is no juxtaposition
a | b                   ordered choice: the first alternative that succeeds
( a & b )               grouping
{ a & b }               atomic: once it succeeds, choices made inside it are not reopened

X?  X*  X+              zero or one, zero or more, one or more
X{3}  X{2,4}  X{2,}     exactly, between, at least — the body must consume something

?=X                     positive lookahead: X matches here, nothing is consumed, X's
                        value is produced and may be captured
?!X                     negative lookahead: X does not match here, and nothing is produced

@M                      an external recognizer, `bool M(ParserInput<char> input, ref int pos)`
@M:+                    the same, which reads at least one item on every success: checked, and
                        a rule coming back to itself past it is no left recursion (below);
                        repeated as `@{M:+}+`; an unmarked `@M` that may be a whole turn
                        of `*`, `+` or `{n,m}` is GRAM4001, as a turn that reads nothing
name: X                 a capture
$q: X                   a binding: q is the text X matched, and no capture
$q                      the same text again (a back-reference)
X{#q}  X{#q,}  X{n,#q}  repeat X by the length of q
```

Eight rules exist without being declared, and any of them may be shadowed by declaring
one of that name:

```dotgram
any             one input item, whatever it is; fails only where there is none left
none            zero items — always succeeds, consumes nothing
eol             one line ending: "\r\n" | "\n" | "\r", CRLF first
eof             the end of input
eos             the end of a segment: a grammar that names it reads a sequence of
                strings (arguments, lines; a reader is its lines) and is published
                over sequences only
trivia          empty by default (below)
wordboundary    empty by default: what continues a word, for keyword boundaries
word            one whole word, whatever `wordboundary` says a word is
```

**Nothing else is there unqualified.** `Digits`, `Integer`, `Identifier`, `Quoted` and the
rest are the standard library's (below): write `Std.Digits`, or `using Std;` at the top of the
grammar. A bare `Digits` is `GRAM3002`.

To produce something else, say what and build it:

```dotgram
Row : @string = "R" & '|' & t: Text & eol => @(t)
```

`: @T` declares the rule's result as a C# type; `=> @(…)` is C# that builds it, with the
captures in scope by name. `: OtherRule` means "whatever that rule produces", which is
what makes substitution work. A `=>` without a declared type is `GRAM4008`, and so is a
choice where some alternatives have a `=>` and others not: give each one.

A C# type the grammar names is looked up through the grammar's own `@using` lines, not the
file's, and `System` is not among them: `@using System;` at the top of the grammar, one line a
namespace, semicolon included (`GRAM2001` without it, `GRAM3004` or `CS0246` without the line).

Captures can also be matched straight to a constructor or to `required` properties, in
which case the grammar holds no construction code at all.

**`$q: X` binds a text so that `$q` can match it again**: a raw string, a Lua long
bracket, a heredoc, a PostgreSQL `$tag$`, a Markdown fence. It is not a capture — no
property, invisible to `=>` and `when`. The reference sees a binding to its left in the
same alternative, also from inside a lookahead, and the binding has to happen on every
route to it: `($q: X)?` followed by `$q` is refused, write `$q: (X?)`, which reads `""` when
`X` did not match. A repetition of a binding (`($q: X)*`) is a binding of the run and
reads `""` after zero turns.

```dotgram
RawString = { $q: '"'{3,} } & { (?!$q & any)* } & $q & ?!'"'
```

It works over characters and over a `TextReader` or a stream; over token kinds use a guard. A terminal of a grammar cut in two
(`Lexical = true`) may bind text when its body is atomic (`{ … }`) and no other token, nor
trivia, can match a longer text that begins like it: the lexer begins it with what an
automaton can read, its own rule reads the whole token from its start, and where that rule
refuses the position is lexed again without it. Start it with a literal or a class; put
competing forms (a raw string and a plain one) in one terminal as alternatives, else
`GRAM5004` names the token in the way and the part is read over characters.
A binding inside a lookahead is refused. Not yet supported, and refused with a message
saying so: a binding over a recovery point, or in what `trivia` is made of once the grammar
is cut in two. Streamed publications read them. Counts
`{n,#q}`, `{#q,m}` and `{#q,#r}` fail at run time when the lower bound exceeds the upper.
`?!'}'{#d}` is `(?!'}'){#d}`; write `?!('}'{#d})` to look ahead for the whole count.

A guard asks C# a question in the middle of a parse — the thing a grammar cannot express:

```dotgram
Tag = '<' & open: Name & '>' & "</" & close: Name & '>' & when @(open == close)
```

**Syntactic position decides the call shape**, and the generator never inspects a
signature to guess a role:

| C# | Role | Written as |
| --- | --- | --- |
| `bool M(char c)` | element predicate | `[@M]`, inside an element set |
| `bool M(ParserInput<char> input, ref int pos)` | external recognizer; serves strings, readers and streams | bare `@M`, as an operand |
| `bool M(ParserInput<char> input, ref int pos, out T value)` | recognizer with a value | bare `@M` |
| `bool M(ReadOnlySpan<char> input, ref int pos[, out T value])` | the same over a string only, faster where nothing else is read | bare `@M` |
| any C# value | construction | `=> @M(a, b)`, `=> @(expr)` |
| any C# `bool` | guard | `when @M(a)`, `when @(expr)` |

Everything under an `@` is the consumer's own C# and is carried across as text: a name
inside it needs no `@` of its own. Outside an `@`, a bare name is the grammar's — a rule,
a capture, a parameter.

Beside the captures, a `=>` or a `when` can name what the parse worked out: `parserText`
(the matched text), `parserSpan`, `parserInput`, and in a recovery `parserOrdinal`,
`parserLine`, `parserColumn`, `parserPosition`, `parserMessage`, `parserExpected` and
`parserFailureLine`, `parserFailureColumn`, `parserFailurePosition`.

**What C# throws is not a refusal.** An exception from a `=>` — `int.Parse` of too many digits,
`ParseExact` of a date that is not one, a missing key — leaves `TryParseR` as it leaves `ParseR`.
Ask first with a `when`, or read numbers with `Std.Integer`/`Std.Long`, which refuse what does
not fit; the input is then refused instead.

**A guard and a recognizer are questions.** They may be asked more than once, on readings the parse
then gives up, and a guard may not be asked at all in a reading that records no refusal, where the
token that has to follow it is not in hand. Asked again at the same position, each must answer the
same — so no cursor, counter or cache of its own that changes the answer. A guard must not change
what it is handed: the construction after it may get the same array, not a copy.

## A typed record from one line

Captures are strings unless the rule they call builds something else; the `=>` converts:

```csharp
using System;

public sealed record Visit(string Ip, DateTimeOffset At, int Status, long Bytes);

[Gram("""
	@using System;
	@using System.Globalization;

	Line : @Visit = ip: [^ ' ']+ & " [" & at: [^ ']']+ & "] "
	              & status: Std.Integer & ' ' & bytes: Std.Long
	              & when @(DateTimeOffset.TryParseExact(at, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
	             => @(new Visit(ip, DateTimeOffset.ParseExact(at, Format, CultureInfo.InvariantCulture), status, bytes))

	parse Line
	""")]
public static partial class AccessLog
{
	const string Format = "dd/MMM/yyyy:HH:mm:ss zzz";
}
```

A refusal says where in `Position`, an offset; the line and column are the caller's to count.
`Error` names what would have fit there, which can be a long list — show the place first:

```csharp
var text  = "203.0.113.7 [10/Oct/2026:13:55:36 +0000] 2x0 2326";
var match = AccessLog.TryParseLine(text);

if (!match.IsSuccess)
{
	var before = text.Substring(0, (int)match.Position);
	var line   = before.Split('\n').Length;
	var column = before.Length - before.LastIndexOf('\n');

	Console.WriteLine($"{line}:{column}: {match.Error}");   // 1:43: Expected ' '.
}
```

**A `when` that says no is named by its C#.** With the date wrong, the guard at the end of the
line refuses, and where nothing else would have fit there `Error` says so:
`when @(DateTimeOffset.TryParseExact(…)) said no.`, the guard written out whole. The answer is
`Incomplete`, as any refusal at the end of the input is. Give the guard words of its own after its
C# where a person reads the message — `when @(…) on fail "Expected a date."` — and `Error` is
those words instead, said exactly where the C# would have been.

## Rules that take arguments

A parameter is written like a capture, and what may be passed follows from whether it
names a rule or a C# type:

```dotgram
Lex(item)               : item   = trivia & item
List(item, sep)         : item[] = item & (sep & item)*
Padded(item, pad: char) : item   = pad* & value: item & pad* => value
Digits(n: int)          : @int   = ['0'..'9']{n} => @(int.Parse(parserText))
```

`item` is a recognizer and its result type comes from the call site; `item: Row` is a
recognizer obliged to produce `Row`; `n: int` and `t: @Tag` are values. There are no type
parameters: `: item` means "of whatever type `item` produces", and `: item[]` a sequence
of those.

**A rule whose body is a call does not inherit what the call produces.** With no declared
type, no `=>` and no captures, a rule is its matched extent — a `string` — whatever it
called (§4.1 case 4). Say the type to get the value:

```dotgram
Bare    = List(Number, ',')                     // string: the text it matched
Written : Number[] = Number & (',' & Number)*   // int[], if Number is `: @int`
```

**Under a declared type the type says the value** (§4.1): a string is its pieces joined — the value
of each string or `@char` rule it calls, the text of the rest — a span the bounds it matched, an array
the values of the calls of its element type, and any other type the one call of that type on each
route, or the constructor its names fill. Names change nothing in a string, a span or an array, and a
string is never built from names. So `Field : @string = QuotedField | BareField` is what the one that
matched built, and `Tag : @string = '<' & Word & '>'` keeps its brackets around what `Word` built. A
piece with no text, `Num : @int`, is `GRAM4008` with the `=>` to write:

```dotgram
Sized : @string = '<' & n: Num & '>' => @("<" + n + ">")
```

**A value that may be absent is declared `: @T?`.** An alternative that reads no call of `T` and names
nothing is then `null` — no `=> @(null!)` — and an array of `T` leaves those nulls out, where `@T?[]`
keeps them (each such place is an Information, `GRAM4067`). `@string?` stays a string: only an
alternative that reads nothing (`none`) is `null`:

```dotgram
Item  : @Model.Rule?  = Key | Range | none     // none yields null
Items : @Model.Rule[] = Item & (';' & Item)*   // no OfType<Model.Rule>() needed
```

## Namespaces

The top of a file is an implicit global namespace. A block declares another, an inner one
sees the outer, and `using` brings a namespace's names in unqualified:

```dotgram
namespace Lexical
{
	Token = ...
}

namespace Syntax
{
	using Lexical;

	Unit = Token*               // instead of Lexical.Token
}
```

Declaring a rule whose name already resolves outside is refused rather than taken as
shadowing (`GRAM3012`) — replacing a rule is what a rebinding is for:
`namespace N with (A = B) { ... }` rebinds `A` to `B` through everything the block
declares reaches.

## Whitespace

`trivia` is an ordinary rule the grammar shadows, and it is woven between operands:

```dotgram
trivia = { [' ' | '\t']* }
```

**It must accept empty input** (`GRAM4003`) — it stands between every pair of operands, so
a required match would demand whitespace everywhere. `Std.Spacing?`, not `Std.Spacing`.

**`trivia = { Std.Spacing? }` is the seam to start from**: spaces, tabs and line ends, braced. Add
comments as a braced star, `{ (Std.Spacing | Std.LineComment("//"))* }`. Unbraced, `Std.Spacing?` may
read nothing at one seam and the run at the next, so a `?!Keyword` at the start of a rule looks at the
space rather than the word and lets a keyword through as a name.

**Write it in braces.** `{ … }` makes what trivia read stay read. Without them, trivia beside
a class that reads the same characters — `trivia = ' '*` beside `Field = [^ ',' | '\n']+` —
splits every run of spaces between the two in every way it can, and a refused input is read
again for each split at each seam: exponential in the number of seams (`GRAM4051`).

## Precedence, two ways

One rule per level, where precedence is which rule calls which:

```dotgram
Sum     : @int = left: Sum     & op: ['+' | '-'] & right: Product => @(Join(op, left, right))
                | value: Product                                  => @(value)
Product : @int = left: Product & op: ['*' | '/'] & right: Value   => @(Join(op, left, right))
                | value: Value                                    => @(value)
```

Or one rule whose alternatives say their own strength (§4.3.1):

```dotgram
Expr : @int = left: Expr & '+' & right: Expr  << 1 => @(left + right)
            | left: Expr & '^' & right: Expr  >> 3 => @(Raise(left, right))
            | '-' & operand: Expr             >> 3 => @(-operand)
            | value: Value                         => @(value)
```

`<< n` reads the operand on the right one strength tighter, so the operator groups to the
left; `>> n` reads it at `n`, so it groups to the right. Higher binds tighter. A rule uses
one convention or the other, never both (`GRAM4009`).

## The standard library

`Std` travels inside the generator; name it in full or open it with `using Std;`.

| | |
| --- | --- |
| one character | `Digit` `HexDigit` `Letter` `Space` `Whitespace` |
| runs of them | `Digits` `HexDigits` `Blank` `Spacing` `Identifier` |
| numbers, as values | `Integer` `Long` `Decimal` `Double` |
| comments | `LineComment(start)` `BlockComment(open, close)` `Nested(open, close)` — nests to any depth; two literals that begin differently |
| quoted text | `Quoted(quote)` — doubled, as SQL and CSV do; `Escaped(quote, escape)` |

The numbers are unsigned: whether `-` belongs to a number or is an operator in front of
one is a question about the calling grammar. Whatever is not called is not compiled.
`Quoted` and `Escaped` give back the text as written, quotes and escapes included: undoing
them is a `=>`'s.

## One grammar, several parsers

`with` substitutes a rule through everything a publication reaches, and the result type
follows the substitution:

```dotgram
parse Expr with (Value = IntNumber)     as EvaluateInt
parse Expr with (Value = DecimalNumber) as EvaluateDecimal
```

The `=>` bodies do not change: `left + right` is C#, so what it means is whichever type
arrived. Give the result type its own operators and the same arithmetic builds a tree.

## Grammars as libraries

A grammar can be written on top of another, across a project reference. What crosses is
the grammar, not a parser: the including assembly generates its own.

```csharp
[Gram("""
	Word   = ['a'..'z']+
	Digits = ['0'..'9']+
	""")]
public static partial class Lexemes;

[GramInclude(typeof(Lexemes), Alias = "Lex")]
[Gram("""
	trivia = { ' '* }

	Setting : @string = key: Lex.Word & '=' & value: Lex.Digits => @(key + " is " + value)

	parse Setting
	""")]
public static partial class Settings;
```

Each include lands in a namespace of its own, so `Lex.Word` and a `Word` of your own
cannot collide. Two includes under one name is `GRAM0008`.

## Somewhere to put what the reading works out

A `=>` runs after the match and a `when` that writes to a static field has made it global.
A grammar that needs a table of names, a scope, a label — anything the reading works out
and the API has nowhere to keep — declares one:

```dotgram
context : @Names
state   : @int
```

The type is a C# name this notation never resolves. The caller makes one and hands it
over, and every publication takes it: `Grammar.ParseLambda(text, names)`. `context` is
then a name a `=>` or a `when` may use — and a hook that does not name it is not passed
it, so declaring one and never using it costs nothing and adds no argument.

```dotgram
context : @Dictionary<string, double>

Value : @double = n: Std.Double                                         => @(n)
                | name: Std.Identifier & when @(context.ContainsKey(name)) => @(context[name])
```

Inside an `@(…)` it is a C# variable of the declared type. Where constructions read it, name
`Carrier = GramCarrier.Deferred` on the attribute from the start: the default carrier runs them
on readings the parse gives up, and on many such grammars the build says `GRAM5016`, an error
under warnings-as-errors. A missing key throws out of `TryParse…` (above); the `when` refuses it.

`state` is the other half: a value a parse carries and may set for part of itself,
`X with state @(1)`, which is how a grammar reads something differently inside a region
it entered.

Indentation has no layout layer yet. Parse flat (every line's indent as text) and build the tree
after parsing, as `examples/DotGram.Examples/Formats/YamlExample.cs` does; keep structure in the
`context` only where recognition depends on it, bound to a position, written from a `when` and safely
re-writable, never a push/pop stack and never from a `=>`. The guide's page on context and state says why.

## Threads

A generated parser's static methods may be called from any number of threads at once,
nested calls included — a guard or an action that parses again while the outer parse is
still running gets its own working state rather than sharing or waiting for the outer
call's. Nothing written in the notation itself can break this.

What can: a `=>`, a `when`, a recovery hook or an external recognizer that reads or
writes static state of its own. That is why the line above says a `when` that writes a
plain static field has made it global — make any such state thread-safe yourself, the
same as you would in any other C# called from more than one thread.

One exception to running on the thread that called: a parse from memory that goes deep
enough hands the rest of that depth to a fresh thread (`Limits.MaxExtraStacks` bounds how many) while the
calling thread waits. An action or guard reached past that point is not on the thread the
call came from — write nothing in them that assumes it is.

## What the attribute can be told

```csharp
[Gram("…",
	Lexical               = true,                 // compile over tokens, not characters
	LocationType          = typeof(ISqlSpan),     // offer every rule the range it matched
	Carrier               = GramCarrier.Deferred, // run no construction for a parse that fails (§3.7)
	ConstructionsMayThrow = true,                 // on Immediate, throw only what Deferred would; ignored by Deferred (§7.5)
	MaxExtraStacks        = 4,                    // how many stacks a deep reading may take; int.MaxValue (the default) is no limit, 0 is none
	MaxDepth              = 256,                  // how many levels a reading may nest; written, it is counted (int.MaxValue: no limit); left out, nothing is
	TargetMethodPartSize  = 120,                  // target size of a divided recognizer's parts, in estimated basic blocks; 0 is the measured default
	DefaultAlias          = "Lex",                // the name an including grammar gets without `Alias`
	ExportGrammar         = false,                // do not carry the grammar text in the assembly
	Trace                 = true)]                // a trace build: report what is read to a sink (below)
```

`Carrier` left unset (`GramCarrier.Auto`) is `Immediate`: every construction runs where its
alternative is read, also for readings the parse then gives up and for the prefix of a refused
input, and no number of runs or identity of the built values is promised. A part of the grammar that carrier cannot carry is compiled deferred, which is slower, and the build says so, `GRAM5024`, information naming what stands in the way — most often a recognizer that keeps a value (`out T value`); one that only moves the position keeps `Immediate`. Where the carrier
changes what the grammar answers the build warns, `GRAM5016`: constructions share `context` with a
`when`, a `switch` selector or a recognizer (what is accepted and what is built differ with the
carrier, and the message says what each does), or a refused input can rebuild a list on every turn
given back, for which `Deferred` is the safer. `GRAM5012`, information, names the other
constructions that can run for text read another way or a second time. Answer either by naming
the carrier: `Deferred` holds every construction until the parse is accepted (constructions that
count, log, throw or share `context` with guards want it); `Immediate` says you have checked, and
silences both, now and for every reason found later. Name the carrier rather than suppress
`GRAM5016`: the name is where the decision lives. Constructions that only throw (`int.Parse`, a
division, a lookup) can stay immediate with `ConstructionsMayThrow = true`: what one throws is
held and thrown only where the deferred carrier would have thrown it, so a reading given up or a refused
parse throws nothing. It costs every construction a little; leave it off where none throws.

`MaxDepth` counts the calls that go back into a rule the reading is still inside — a bracket, a
parenthesis, a prefix operator — and not a repetition or left recursion; the call past it throws
`InsufficientExecutionStackException`, as `MaxExtraStacks` does. Only a grammar that writes it counts,
and its `ParserLimits` then has `MaxDepth` and `WithMaxDepth`. Write it on a grammar that reads a
stranger's text. The engine does not count (`GRAM5026` says where it reads what nests), and an action
that reads a positional publication again passes the limits on itself. It bounds how deep the reading
nests, not the tree: a run of a left-recursive operator builds a tree as deep as it is long, so a walk of
yours over the value checks its stack, and the text's length is bounded before the parse.

`MaxExtraStacks`, `MaxBufferedInputLength` and `MaxDepth` are only where the limits start. Every generated
class has a static `Limits` holding an immutable `ParserLimits`, which a program facing input it
did not write sets once, at start-up (`Brackets.Limits = …` from outside the class):

```csharp
[Gram("""
	Nest = '(' & Nest & ')' | 'x'

	parse Nest
	""", MaxExtraStacks = 8)]
public static partial class Brackets
{
	public static void Harden()
	{
		Limits = Limits.WithMaxExtraStacks(4);
	}
}
```

A parse reads it once, as it begins, so setting it while other threads parse is safe: a parse
already running keeps what it began with. Only a class with a buffered reading (a `TextReader`, a
`Stream`) has `Limits.MaxBufferedInputLength` and `WithMaxBufferedInputLength`; a buffered call's own
`maxBufferedInputLength` still wins over it. It is the process's setting, one per grammar class: a test that
changes it must not run beside tests that parse with that class. Do not name a publication, a
rule's type or the class `Limits` or `ParserLimits`, nor declare either in it yourself
(`GRAM5018`).

`[GramParserVariant]` may be written as many times as there are further readings wanted, each
naming the nested class it goes into:

```csharp
[Gram("Sql.gram", Lexical = true)]
[GramParserVariant("Deferred", Carrier = GramCarrier.Deferred)]
public static partial class Sql;
```

`Sql.ParseQuery` is the first and `Sql.Deferred.ParseQuery` the second — the same
grammar, compiled the other way, side by side.

## Input that does not fit in memory

Where the generator can prove input may be released as the parse goes, it emits overloads
taking a `TextReader` and an `IEnumerable<string>` beside the ordinary ones. The window is
bounded and reused, so memory does not grow with the file. Where it cannot prove it,
`GRAM5001` says which reason applied.

A repetition can be told where to pick itself up after a bad record:

```dotgram
Feed : @string[] = Row* recover eol => @(parserText)
```

The `=>` says what to make of what was rejected — here the text of the bad line, which
arrives in the sequence beside the good ones. It can as well build a record of its own
carrying `parserLine` and `parserMessage`, or go to a `partial void` hook and stay out of
the result. `parserLine` and `parserColumn` are where the bad record begins;
`parserFailureLine` and `parserFailureColumn` are where reading it stopped, and
`parserExpected` is what would have fit there (`'.'`, `Amount or '#'`). `parserMessage`
says both: `Expected '.' at 3:17.`

What follows `recover` is an expression, not a keyword: the parser skips past its next match
and reads the next element there. `recover eol` picks up on the next line; records of several
lines with a blank line between pick up after the blank line, `recover ({ eol } & { eol })` —
braced, or a CRLF reads as the two line ends.

**Reach for this whenever the records were written by a person** — a price list, an order
sheet, a logbook, a CSV somebody edited by hand: a file that is right nearly everywhere and
wrong somewhere. Do not split it into lines and parse each one, and do not let one bad line
fail the file. Write the record rule, mark its repetition `recover eol`, and publish it
`stream yield` for a lazy `IEnumerable<T>` over a `TextReader` — or a plain `parse` of the
sequence rule when header lines are to arrive in the same sequence. Then either give the
`recover` a `=>` that builds a rejection of the same element type from `parserLine`,
`parserText` and `parserMessage` (`parserFailureColumn` says where in the line reading
stopped, which names the field), or leave it off and implement `OnRecovered`, below. A whole
feed, header to trailer, is [the next section](#a-feed-whole); the tour's
[Feeds written by people](https://github.com/dotgram/dotgram/blob/main/docs/tour.md#feeds-written-by-people)
has two more, and [docs/feeds.md](https://github.com/dotgram/dotgram/blob/main/docs/feeds.md)
the rest: trading feeds in CSV and fixed width, files kept by hand, and a feed of ten million
records bulk-loaded into a database.

`OnRecovered` is a `static partial void` of the host, one for every grammar of the class, called
as the bad element is read — during the enumeration, on its thread. To hand a caller its own
reports, set a `[ThreadStatic]` field around the loop:

```csharp
[Gram("""
	Pair   = key: ['a'..'z']+ & '=' & value: [^ '\r' | '\n']* & ({ eol } | eof)
	Record : Pair[]   = Pair+ & ({ eol+ } | eof)
	Feed   : Record[] = Record* recover ({ eol } & { eol })

	parse Feed stream yield
	""")]
public static partial class KeyValueFeed
{
	[ThreadStatic]
	public static Action<int, string>? Rejected;   // the line a bad record begins on, and why

	static partial void OnRecovered(string rule, string text, long position, int line, int column, int ordinal, string message)
	{
		Rejected?.Invoke(line, message);
	}
}
```

```csharp
KeyValueFeed.Rejected = (line, why) => Console.Error.WriteLine($"line {line}: {why}");

foreach (var record in KeyValueFeed.ParseFeed(Console.In))   // the good records, a Pair[] each
	Console.WriteLine(record.Length);
```

`Lexical = true` on the attribute compiles the grammar over tokens instead of characters:
a lexical half makes them, and the half above decides each choice by the token in front of
it and does not revisit it. It needs `trivia` in braces and a lexical namespace whose own
`trivia` is `none`; where the grammar cannot be cut in two, `GRAM5004` says so and the
parser is the one it would have been. Publishing a rule of that lexical namespace is fine —
it reads one token and, like over characters, no trivia around it — except one that builds
a value, or a helper that is only part of a token: those keep the grammar over characters. **A token parse reads from memory only** — there are
no reader overloads over kinds.

**A terminal of the lexical half is not a bare `@M`** (`GRAM5011`): the lexer has no
beginning to stop on and asks the host at the start of every token. Write what the terminal
begins with first — `Blob = '<' & @ReadBlob` — and the host is asked only where that stands.

## A feed, whole

The first trading feed of [docs/feeds.md](https://github.com/dotgram/dotgram/blob/main/docs/feeds.md),
as it is there and in `examples/DotGram.Examples/Feeds/EodTradesExample.cs`: one record to a line,
the fields between pipes and the record type first — `H` the header, `D` a trade, `T` the trailer
with the number of trades. `trades.txt`:

```text
H|EOD-TRADES|2026-10-02|NORTHBRIDGE SECURITIES
D|T-0101|2026-10-02|2026-10-05|US0378331005|BUY|1200|227.52|USD
D|T-0102|2026-10-02|2026-10-06|DE0007164600|SELL|350|212.40|EUR
D|T-0103|2026-10-02|2026-10-06|GB0002634946|BUY|1,500|7.384|GBP
D|T-0104|2026-10-02|2026-10-05|US5949181045|SELL|800|USD
D|T-0105|2026-1O-02|2026-10-06|NL0010273215|BUY|40|612.10|EUR
D|T-0106|2026-10-02|2026-10-05|US88160R1014|BUY|600|243.85|USD
D|T-0107|2026-10-02|2026-10-05|US0378331005|HOLD|100|227.60|USD
D|T-0108|2026-10-02|2026-10-05|US0231351067|SELL|250|186.20|USD
T|8|4840
```

Four of the eight trades are wrong: a quantity with a thousands separator, a trade whose price
was left out, a letter O typed for a zero in a date, and a side the file does not know.

```csharp
using System;
using System.Globalization;
using System.IO;

using DotGram;

public abstract record EodLine;

public sealed record EodHeader(string Feed, string BusinessDate, string Sender) : EodLine;

public sealed record EodTrade(
	string Id, string TradeDate, string SettlementDate, string Isin,
	Side Side, long Quantity, decimal Price, string Currency) : EodLine;

public sealed record EodTrailer(long Count, long Quantity) : EodLine;

public sealed record EodReject(int Line, int Column, string Field, string Text, string Message) : EodLine;

public enum Side
{
	Buy,
	Sell,
}

[Gram("""
	EodFile : @EodLine[] = Header
	                     & Trade* recover eos
	                         => @(new EodReject(parserLine, parserFailureColumn, FieldAt(parserText, parserFailureColumn), parserText, parserMessage))
	                     & Trailer & eof

	Header  : @EodLine = "H|" & feed: Text & '|' & day: Date & '|' & sender: Text & eos
	                  => @(new EodHeader(feed, day, sender))

	Trade   : @EodLine = "D|" & id: Text & '|' & traded: Date & '|' & settles: Date & '|' & isin: Isin
	                   & '|' & side: BuySell & '|' & quantity: Quantity & '|' & price: Price & '|' & currency: Currency & eos
	                  => @(new EodTrade(id, traded, settles, isin, side, quantity, price, currency))

	Trailer : @EodLine = "T|" & count: Quantity & '|' & total: Quantity & eos
	                  => @(new EodTrailer(count, total))

	BuySell  : @Side     = "BUY" => @(Side.Buy) | "SELL" => @(Side.Sell)
	Quantity : @long     = Digit{1,15} => @(Number(parserText))
	Price    : @decimal  = Digit{1,12} & ('.' & Digit{1,6})? => @(Amount(parserText))

	Date     = Digit{4} & '-' & Digit{2} & '-' & Digit{2}
	Isin     = ['A'..'Z']{2} & ['A'..'Z' | '0'..'9']{9} & Digit
	Currency = ['A'..'Z']{3}
	Text     = [^ '|']+
	Digit    = ['0'..'9']

	parse EodFile as Read
	""")]
public static partial class EodTrades
{
	static readonly string[] Fields =
		["Record", "Id", "TradeDate", "SettlementDate", "Isin", "Side", "Quantity", "Price", "Currency"];

	static long Number(string digits)
	{
		return long.Parse(digits, CultureInfo.InvariantCulture);
	}

	static decimal Amount(string text)
	{
		return decimal.Parse(text, CultureInfo.InvariantCulture);
	}

	public static string FieldAt(string line, int column)
	{
		var pipes = 0;

		for (var at = 0; at < column - 1 && at < line.Length; at++)
			if (line[at] == '|')
				pipes++;

		// A pipe where the line should have ended: one field more than a trade has.
		if (pipes == Fields.Length - 1 && column - 1 < line.Length && line[column - 1] == '|')
			return "(extra)";

		return pipes < Fields.Length ? Fields[pipes] : "(extra)";
	}
}
```

```csharp
using var feed = File.OpenText("trades.txt");

var trades   = 0;
var rejected = 0;

foreach (var line in EodTrades.Read(feed))
{
	switch (line)
	{
		case EodHeader header:
			Console.WriteLine($"{header.Feed} {header.BusinessDate} from {header.Sender}");
			break;

		case EodTrade trade:
			trades++;
			Console.WriteLine($"{trade.Id} {trade.Side} {trade.Quantity} {trade.Isin} at {trade.Price} {trade.Currency}");
			break;

		case EodReject reject:
			rejected++;
			Console.WriteLine($"line {reject.Line}, {reject.Field}: {reject.Message}");
			break;

		case EodTrailer trailer:
			var check = trades + rejected == trailer.Count ? "OK" : "MISMATCH";
			Console.WriteLine($"read {trades}, rejected {rejected}; trailer: expected {trailer.Count} — {check}");
			break;
	}
}
```

```text
EOD-TRADES 2026-10-02 from NORTHBRIDGE SECURITIES
T-0101 Buy 1200 US0378331005 at 227.52 USD
T-0102 Sell 350 DE0007164600 at 212.40 EUR
line 4, Quantity: Expected '|' at 4:50.
line 5, Price: Expected Digit at 5:54.
line 6, TradeDate: Expected Digit at 6:16.
T-0106 Buy 600 US88160R1014 at 243.85 USD
line 8, Side: Expected "BUY" or "SELL" at 8:45.
T-0108 Sell 250 US0231351067 at 186.20 USD
read 4, rejected 4; trailer: expected 8 — OK
```

`Read` hands the lines over as the loop asks for them, so what the parse holds is the line in hand
and not the file. A bad trade comes back in its place as an `EodReject`, built by the `=>` after
`recover` from what the parser fills in: `parserLine`, `parserFailureColumn` (where reading
stopped — `FieldAt` counts the pipes before it to name the field), `parserText` and
`parserMessage`. `H|`, `D|` and `T|` are what a line is known by, so `Trailer & eof` is never read
as a bad trade, and the trailer's count is held against the good lines and the bad ones together.
A date, a quantity and a price are checked for their shape only: whether a 31st of November is a
day is the program's question, not the grammar's.

## When a parse refuses and the message is not enough

`<DotGramTrace>true</DotGramTrace>` makes every grammar of a project a trace build — usually in a
Debug build only — and `Trace = true` on the attribute one grammar; the class then carries
`GramWhy`, `GramTraceLog` and `GramProfile` beside the parser:

```xml
<PropertyGroup>
  <DotGramTrace Condition="'$(Configuration)' == 'Debug'">true</DotGramTrace>
</PropertyGroup>
```

```csharp
using System;
using DotGram;

[Gram("""
	Value : @int = '(' & inner: Value & ')' => @(inner) | digits: ['0'..'9']+ => @(int.Parse(digits))

	parse Value
	""")]
public static partial class Nested;
```

```csharp
var why = new Nested.GramWhy();

using (Nested.Tracing(why))
	Nested.TryParseValue("((1");

Console.WriteLine(why);
// Expected ')' at 1:4.
// The rules below were reading there, each wanting what it names.
//   wanted ')' in Value 1:1 > Value 1:2
```

The message is the match's own; under it are the rules that were open where the input was
followed furthest, each with what it wanted there, or the guard that said no. `GramTraceLog`
writes every rule entered and left to a `TextWriter`; `GramProfile` counts and times each rule,
quiet readings apart from recording ones. Every reading is traced, whatever it was compiled to —
methods, the engine, one flat method, a reader or a stream; the engine, which can go back into a
rule that has returned, tells such a rule `Retracted`. A trace build answers what the parser
answers, and without the option nothing of it is generated. `docs/syntax.md` §6.9 has the events, for a sink of
your own.

A sink is your own code, as a guard or a construction is: what it throws — `GramTraceLog`'s writer
disposed under it, say — goes out of the parse call, valid input or not. Whatever leaves a reading
by an exception, the sink is still told every rule it entered is left (`Exit` with
`GramTrace.Thrown` for the end) and the reading ended, so its stream stays balanced. The ready-made
sinks never throw on their own account.

## Recipes

**A separated list as a value.** Declare the result as a sequence of the element *rule*, and
every one the body reads is collected, the first and those after the separator alike:

```dotgram
Record : Field[]  = Field & (',' & Field)*
Rows   : Record[] = Record & ({ eol } & ?!eof & Record)* & { eol }? & eof
```

**Line ends.** Where a line may be empty, `eol` can read a CRLF as one line end or as `\r`, an
empty line and `\n` (`GRAM4052`); `{ eol }` keeps the CRLF it read. `Rows` takes a last line
with or without its line end; lines that each end in `eol` would refuse the one without.

**One line at a time, or a file.** Lines a host already holds one by one — a log being tailed,
a message per line — are each a `TryParseLine`, with no `eol` in the grammar. A file is one
`parse … stream yield` over a `TextReader`, with `recover` so that a bad line is reported by
its number and the rest are still read (below).

## Writing it so that a refusal stays cheap

An accepted input is read about once. A refused one is refused only after every reading of it has been
tried, so wherever the grammar can read one text in two ways, a refusal pays for both — and where the
ways multiply, a few dozen refused characters take seconds. Untrusted input is mostly refused input.
Write these shapes from the start:

- **Every lexeme and the trivia in braces.** `Name = { ['a'..'z']+ }`: a run read to its end, once.
  `Name = ['a'..'z']+` repeated, `Name+`, reads `abc` as one name or three (`GRAM4052`). Braces commit,
  so do not brace what a later operand may need given back.
- **A list is the first item and turns that begin with the separator**: `Item & (',' & Item)*`. Never
  something optional on both sides of the repeated part, `(Space? & Word & Space?)+`: write
  `Space? & (Word & Space?)+`.
- **Operators: one rule per level, or binding powers.** The operand at the end of an alternative is the
  next level down, never the expression again — `E & '+' & E`, or `E & '+' & O` over `O = E | 'x'`, is
  `GRAM4002`. A right-associative level is an optional tail, `Power = Atom & ('^' & Power)?` (`GRAM4016`).
- **A construct that runs to the right inside a loop of operators** — `let … in E`, a prefix weaker than
  the operators around it — braces the call it ends with, `"in" & { Sum }`. Publish an expression
  braced too, `Whole = { Sum }`.
- **Keywords**: declare `wordboundary`, and an identifier is `?!Keyword & Name`.
- **A hook in a rule that comes back to itself** goes after the call back, `g: G & @Ws & '+' & d: D`,
  not before it; where it cannot, and it always reads, mark it `@Op:+`. A rule that comes back past an
  unmarked hook, and is held to be read as written by a guard or a `context`, compiles only where its
  cycle is a chain whose readings cannot multiply; anything else is `GRAM5021`, an error naming the fix.

```csharp
[Gram("""
	trivia       = { Std.Spacing? }
	wordboundary = ['a'..'z' | '0'..'9']

	Name    = { ['a'..'z']+ }
	Number  = { ['0'..'9']+ }
	Keyword = "let" | "in"
	Ident   = ?!Keyword & Name

	Sum   = Sum & ['+' | '-'] & Term | Term
	Term  = Term & ['*' | '/'] & Atom | Atom
	Atom  = "let" & Ident & '=' & Sum & "in" & { Sum }
	      | '(' & Sum & ')'
	      | Call
	      | Number
	Call  = Ident & ('(' & Args? & ')')?
	Args  = Sum & (',' & Sum)*
	Whole = { Sum }

	parse Whole
	""")]
public static partial class Formula;
```

The build names what it can see — `GRAM4052`, `GRAM4051`, `GRAM4016`, `GRAM4002`, `GRAM5021`, and
`GRAM4054` (information) for two alternatives that read a nested instance of their recursion before
either is refused — but silence is no proof. The language guide's
[Writing grammars that stay fast](https://github.com/dotgram/dotgram/blob/main/docs/guide/language/18-fast-grammars.md)
runs each shape, refused and rewritten, and this grammar.

## Diagnostics worth knowing before you meet them

| | |
| --- | --- |
| `GRAM0002` | the host class is not `partial` |
| `GRAM0003` | no grammar file: add it to `<AdditionalFiles>`, and name it `[Gram("X.gram")]` or call it after the class |
| `GRAM2001` | the grammar does not read as the notation — often `@using Ns` without its `;` |
| `GRAM2027` | a hook's read-length mark misspelt or misplaced: `@Op:+` is the one mark, `@{Op:+}+` when repeated |
| `GRAM3002` | a name that is no rule, parameter or capture — often a standard rule without `Std.` |
| `GRAM3004` | a `@Type` the grammar names is not in view — add `@using Ns;` inside the grammar, which is separate from the file's |
| `GRAM4001` | a repetition's body can match nothing (an empty row): make each turn read something, `?!eof` before an optional part; an unmarked hook counts as reading nothing: `@{M:+}*` where it always moves, else read it outside the repetition, `@Ws & ('a' & @Ws)*` |
| `GRAM4002` | recursion the parser cannot read: an alternative recursive on both sides (`E & '+' & E`, or through the rule it ends with), or left recursion through a rule that does something of its own |
| `GRAM4003` | `trivia` must accept empty input |
| `GRAM4008` | a `=>` on a rule that does not say what type it builds, or on some alternatives only; a string with a piece that has no text (a number, a span); a type no route builds or names the constructor of |
| `GRAM4018` | a rule nothing reaches, and so nothing compiled — publish it or delete it |
| `GRAM4051` | `trivia` without braces beside a class that reads its characters: write `trivia = { … }` |
| `GRAM4052` | a repetition reads some text two ways, exponential on refusal — usually `eol` beside an empty line: `{ eol }`; braces count only where they read one way |
| `GRAM4068` | warning: the analysis behind `GRAM4054` stopped at its budget; the parser is correct, nothing to do |
| `GRAM5001` | a publication got no reader overload, and why |
| `GRAM5002` | a repetition can begin with the same input as what follows it |
| `GRAM5004` | `Lexical = true` asked for and the grammar cannot be cut in two: it is read over characters, correct and slower; the message names what stood in the way |
| `GRAM5016` | constructions that share `context` with guards, on the default carrier: name the order meant, `Carrier = GramCarrier.Immediate` or `Deferred` |
| `GRAM5021` | a rule comes back to itself past a hook that may not move: information where it is read safely, an error with the fixes where its cycle is no chain |
| `GRAM5024` | the default carrier fell back to the slower `Deferred`, and why — often a recognizer with an `out` value: drop the value, or name `Carrier = GramCarrier.Deferred` |
| `GRAM5026` | `MaxDepth` is written and the engine reads a publication that nests: the limit holds nothing there; read it by methods |

The message names the section of `docs/syntax.md` that settles the question. Read it
rather than guessing at the notation.

A warning that is wrong about a grammar that is right is silenced at the rule, in the grammar, with
the reason beside it — never with a project-wide `NoWarn`, which silences it for the next grammar too:

```dotgram
#pragma warning disable once GRAM4052   // fixed-width records: a run of 'x' is never long
Runs = ('x'+)* & 'b'
```

`disable once` covers the rule after it; `#pragma warning disable GRAMnnnn` … `#pragma warning restore
GRAMnnnn` covers the lines between (`docs/syntax.md` §1.1). Read the warning first: most are right, and
the cure is in their message. An error is not silenced (`GRAM4076`), and a malformed line is
`GRAM2030`.

## Generating outside the build

For a grammar of hundreds of rules whose generation shows in cold builds, `DotGram.Cli` writes the
same parsers ahead of time (`dotnet tool install DotGram.Cli`, then `dotnet dotgram generate
<project.csproj> -o <dir>`) and the project compiles the files and drops its `DotGram` reference —
never both, or every parser is generated twice. `dotnet dotgram --skill` prints that tool's guide.

## What is deliberately not there

- **No repair of a broken document.** Recovery is scoped to one repetition, for a feed
  (`recover`). Finding the edit an author most likely meant is a different engine.
- **Alternatives are never reordered.** `|` is ordered choice, including where one
  literal is a prefix of another. Over characters backtracking makes a later alternative
  reachable; over tokens the first that matches is the one.
- **No type parameters**, and no way to say a rule is generic: a parameter's name in type
  position is what covers it.
- **No juxtaposition.** Two expressions never sit side by side; `&` or `|` between them.

## What is not there yet

The section above is by design. This is the other kind, and it moves — which is why the
repository keeps [`docs/status.md`][status], the record of what this version compiles held
against the specification rule by rule. **`docs/syntax.md` is written in the present tense
whether or not the compiler has caught up**, so a construct read there and not met here may
not build. Check `status.md` before promising one.

The traps, in the order they are usually met:

- **Left recursion is direct.** A rule calling itself leftmost is rewritten, and so is one
  reaching itself through rules that do nothing but forward. Anything else is `GRAM4002`,
  so every postfix step belongs in **one** rule whose tail is a choice of the steps —
  `Member`, `Index` and `Apply` as three rules recurse through each other and are refused.
  So is an alternative recursive on both sides, written in it (`E & '+' & E`) or reached
  through a rule at its end that may be read as nothing but the rule (`E & '+' & O` over
  `O = E | 'x'`): call the next level of precedence down there.
- **A value parameter takes a value, not a reading.** `Digits(4)` and a literal of the
  parameter's type work; handing one something the parse produced does not.
- **A capture may not sit inside a lookahead** (`GRAM4006`). Capture the lookahead itself:
  `n: ?=Number` is a value, and `?=(n: Number)` is refused.
- **A token parse reads from memory.** `Lexical = true` and the reader overloads do not
  combine; the overloads are simply not emitted.
- **Recovery is one repetition's.** There is no repair of a document, and no outcome at
  all for a failure past a commit point.

[status]: https://github.com/dotgram/dotgram/blob/main/docs/status.md

## Working rules

- **Write the grammar from the specification**, not from another parser's source. A
  transcription cannot disagree with what it was transcribed from, so it proves nothing.
- **Publish something.** A rule nothing reaches is not compiled at all (`GRAM4018`).
- **Read what was generated** when a parse surprises you:

  ```xml
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)GeneratedFiles</CompilerGeneratedFilesOutputPath>
  ```

- **Ask a trace build why** an input is refused rather than guessing from the message (above).
- **Let C# do what C# is better at.** A guard, a constructor, an operator on the result
  type — the grammar says what the syntax is, and what a thing means is the C#'s.
- **A parser older than its grammar?** The compiler server keeps the parsers it compiled and
  takes one again when nothing the compile reads has changed, which is what makes a rebuild after
  an edit to C# alone quick. If one ever looks stale, `dotnet build-server shutdown` empties it, and
  `<DotGramNoCache>true</DotGramNoCache>` stops it keeping any; a build report that says `cached`
  in place of a time is one that took a kept parser.
- **On `netstandard2.0` and `net472`** add a `System.Memory` reference: the generated
  methods take `ReadOnlySpan<char>`, which those frameworks do not carry.
- **The generated code is yours to license.** What the generator writes into your compilation
  may be shipped under your own terms without the MIT notice; `licenses/LICENSE-GENERATED-CODE`
  in this package has the exact words.
