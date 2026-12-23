# Writing grammars that stay fast

An accepted input is read about once. A refused one is refused only once every reading of it has been
tried, so a grammar that can read the same text in more than one way pays for each way — and where the
ways multiply, a refusal of a few dozen characters can take seconds. This page shows the shapes that do
it, the way to write each instead, and the diagnostic the build gives for each shape it can see. Silence is
no proof: the build names what it can show, and the habits below are what keeps the rest out.

## Braces around a lexeme

`{ … }` keeps what it read: once its content has matched, a later failure does not reopen it. Write every
lexeme in braces — a number, a name, the body of a string — and every `trivia`. Without them a run of
letters repeated is a run that can be cut anywhere:

```dotgram GRAM4052
Word  = ['a'..'z']+
Words = Word+ & '.'

parse Words
```

```text examples
ParseWords("abc.") → "abc."
```

`abc` is one word, or two, or three, and a long run without its `.` is tried every way before it is
refused. Braced, each run is read to its end, one way:

```dotgram
Word  = { ['a'..'z']+ }
Words = Word+ & '.'

parse Words
```

```text examples
ParseWords("abc.") → "abc."
ParseWords("abc") → refused
```

Braces are read as what they hold where that is exactly what they read — literals, classes and calls of
such rules, ending in at most one run — so a choice beside them that reads the same text is still told:

```dotgram GRAM4052
T     = { ['a'..'z']+ } | any
Items = T+ & ';'

parse Items
```

`ab` is the braced run, or `any` twice. Make the alternatives begin differently (`{ ['a'..'z']+ } |
['0'..'9']`), or brace the whole turn.

**Braces commit, so they can change what is accepted.** What a later operand needed given back stays
taken:

```dotgram
Greedy = { ['a'..'z']+ } & 'z'

parse Greedy
```

```text examples
ParseGreedy("abz") → refused
```

Brace a lexeme, the trivia, and a construct no later operand reads into. Where one may, write the
repetition so that each text has one reading instead ([composition](03-composition.md#a-run-that-can-be-cut-two-ways)).

## Lists

A separated list is the first item and then turns that each begin with the separator. Every text has one
reading:

```dotgram
trivia = { ' '* }

Item = { ['a'..'z']+ }
List = Item & (',' & Item)* & ','?

parse List
```

```text examples
ParseList("a, b, c") → "a, b, c"
ParseList("a, b,") → "a, b,"
ParseList("a,, b") → refused
```

What goes wrong is something optional on both sides of the repeated part. A space that may end a turn and
may begin the next is read by either:

```dotgram GRAM4052
Space = { ' '+ }
Word  = { ['a'..'z']+ }
Words = (Space? & Word & Space?)+ & '.'

parse Words
```

Keep the optional on one side, and say the other once outside:

```dotgram
Space = { ' '+ }
Word  = { ['a'..'z']+ }
Words = Space? & (Word & Space?)+ & '.'

parse Words
```

```text examples
ParseWords(" a b .") → " a b ."
```

A line end beside an empty line is the same shape: `eol` reads a CRLF as one line end or as `\r`, an
empty line and `\n`. Write `{ eol }`.

## Operators

Say precedence with a rule per level, or with binding powers in one rule
([rules](04-rules.md#levels-as-rules)). An operand that is the expression again, on both sides of an
operator, is refused (`GRAM4002`): written as `E & '+' & E`, or reached through a rule the alternative ends
with that may be nothing but the expression:

```dotgram GRAM4002
E = 'n' | E & '+' & O
O = E | 'x'

parse E
```

It would group to the right what is written to the left, and read a refused input in every grouping.
Call the next level down:

```dotgram
E = O | E & '+' & O
O = 'n' | 'x'

parse E
```

```text examples
ParseE("n+x+n") → "n+x+n"
ParseE("n+") → refused
```

A rule that always reads something of its own before calling the expression again — a bracket, a prefix,
`'let' & E` — is not refused. Where such a construct runs to the right and stands inside a loop of
operators, `let` and a prefix weaker than the operators around it above all, brace the call it ends
with: the inner expression then takes what follows it, as it would first, and the loop around it does
not try it again in every other grouping.

```dotgram
trivia = { ' '* }

Num  = { ['0'..'9']+ }
Sum  = Sum & '+' & Atom | Atom
Atom = "let" & { Sum } | Num

parse Sum
```

```text examples
ParseSum("let 1 + let 2 + 3") → "let 1 + let 2 + 3"
ParseSum("let let let 1 +") → refused
```

Publish an expression in braces too, `Whole = { e: Expr }`: the first reading of an expression is the only
one that can be the whole text, and a text with something left over is refused once.

## Keywords

A keyword is a literal, and a choice of literals is decided by the characters in hand, so keywords cost
nothing. What they need is a boundary: declare `wordboundary`, and `"in"` no longer matches the start of
`inside`; an identifier is a name that is no keyword ([trivia and words](05-trivia-and-words.md#wordboundary)).

```dotgram
trivia       = { ' '* }
wordboundary = ['a'..'z']

Name    = { ['a'..'z']+ }
Keyword = "let" | "in"
Ident   = ?!Keyword & Name
Let     = "let" & Ident & "in" & Ident

parse Let
```

```text examples
ParseLet("let inside in letter") → "let inside in letter"
ParseLet("let in in x") → refused
```

The trivia has to be braced for that. Unbraced trivia gives back what it read, and a seam that may read
nothing lets the next one read the space: `?!Keyword` at the start of `Ident` then looks at the space
rather than the word, and a keyword passes as a name. The grammar below shows that wrong form.

```dotgram
trivia       = Std.Spacing?
wordboundary = ['a'..'z']

Name    = { ['a'..'z']+ }
Keyword = "let" | "in"
Ident   = ?!Keyword & Name
Let     = "let" & Ident

parse Let
```

```text examples
ParseLet("let in") → "let in"
```

`trivia = { Std.Spacing? }` refuses it.

## A hook in a rule that comes back to itself

A recognizer of the host may succeed without moving. A rule that comes back to itself past such a hook,
where it already stands, and is read as written — a guard or a `context` keeps it from being read as a
left recursion — has its entries at one position counted, and compiles only where its cycle is a chain
whose readings cannot multiply. Anything else is an error (`GRAM5021`) that names the condition, the rule,
the call back and the fixes. Here the operand holds the expression again in brackets:

```dotgram GRAM5021
D : @int = n: { ['0'..'9']+ } => @(int.Parse(n)) | '(' & g: G & ')' => @(g)
G : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)

parse G
```

```csharp
partial class Grammar
{
	static bool Ws(System.ReadOnlySpan<char> input, ref int pos)
	{
		while (pos < input.Length && input[pos] == ' ')
			pos++;

		return true;
	}
}
```

Move the hook after the call back, and the rule is ordinary left recursion, brackets and all:

```dotgram
D : @int = n: { ['0'..'9']+ } => @(int.Parse(n)) | '(' & g: G & ')' => @(g)
G : @int = g: G & @Ws & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)

parse G
```

```csharp
partial class Grammar
{
	static bool Ws(System.ReadOnlySpan<char> input, ref int pos)
	{
		while (pos < input.Length && input[pos] == ' ')
			pos++;

		return true;
	}
}
```

```text examples
ParseG("1 +(2 +3)") → 6
ParseG("1 +") → refused
```

For a hook that reads white space, braced `trivia` in its place does the same. A hook that reads
something on every success says so at its site, `@Op:+`, and a rule that comes back past it is then no
recursion where it stands at all ([the seam with C#](14-csharp-seam.md#a-hooks-read-length-m)).

## All of it at once

A small language written in these shapes — braced lexemes and trivia, a rule per level, a separated list
of arguments, keywords behind a boundary, `let` braced at its end, the expression published braced:

```dotgram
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
```

```text examples
ParseWhole("let x = 2 in max(x, 3) * (x + 1)") → "let x = 2 in max(x, 3) * (x + 1)"
ParseWhole("letx + 1") → "letx + 1"
ParseWhole("let in = 1 in in") → refused
ParseWhole("f(1,, 2)") → refused
```

## What the build tells

| Shape | Diagnostic | Write instead |
| --- | --- | --- |
| a repetition that reads a text in two ways | `GRAM4052`, warning | one reading per text; braces where no turn needs giving back |
| `trivia` without braces beside a class that reads its characters | `GRAM4051`, warning | `trivia = { … }` |
| two alternatives that begin with the same operand that leads back to the rule | `GRAM4016`, warning | an optional tail: `A & ('^' & B)?` |
| an alternative recursive on both sides, directly or through the rule it ends with | `GRAM4002`, error | the operand at the next level down, or binding powers |
| two alternatives that read a nested instance of their recursion before either is refused | `GRAM4054`, information | factor the shared prefix, or read it once and decide after |
| a rule coming back to itself past a hook, no chain | `GRAM5021`, error | the hook after the call back, braced `trivia`, or `@Op:+` |

The analysis behind `GRAM4054` has a budget; a grammar that reaches it is told so (`GRAM4068`,
a warning), and the parser is correct either way. A refusal that is still slow on a grammar the build
says nothing about is worth a trace build: `GramProfile` counts each rule
([`syntax.md` §6.9](../../syntax.md#69-tracing-a-grammar)).
