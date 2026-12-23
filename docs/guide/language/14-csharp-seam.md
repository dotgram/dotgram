# The seam with C#

A grammar describes structure; C# describes meaning, and some recognition too. This page covers every
place C# enters a grammar, what shape each expects, and what the C# side must guarantee. The
specification is [`syntax.md` §7](../../syntax.md#7-the-bond-with-c).

**Position decides the role.** The generator never inspects a method's signature to choose what the author
meant; where `@M` is written says it:

| Written | Role | C# shape |
| --- | --- | --- |
| `[@M]` | element predicate | `bool M(char c)` |
| `@M` as an operand | external recognizer — the form to write | `bool M(ParserInput<char> input, ref int pos[, out T value][, Context context])` |
| `@M` as an operand | external recognizer over a string only, faster | `bool M(ReadOnlySpan<char> input, ref int pos[, out T value])` |
| `=> @M(a, b)`, `=> @(expr)` | construction | any C# value |
| `when @M(a)`, `when @(expr)` | guard | any C# `bool` |

## Element predicates: `[@M]`

Inside an element set, `@M` is a method of the host asked about one character. It joins the set like any
item: unions and complements work as for characters.

```dotgram
Vowel     = [@IsVowel]
Consonant = [^ @IsVowel | ' ']
Word      = (Vowel | Consonant)+

parse Word
parse Consonant
```

```csharp
partial class Grammar
{
	static bool IsVowel(char c)
	{
		return "aeiou".IndexOf(c) >= 0;
	}
}
```

```text examples
ParseWord("banana") → "banana"
ParseConsonant("b") → "b"
ParseConsonant("a") → refused
ParseConsonant(" ") → refused
```

A predicate is never asked about the end of input: a set fails there before asking.

## External recognizers: `@M` as an operand

A bare `@M` hands the input and the position to the host, which moves the position past what it read and
answers whether it read anything. Write it over `ParserInput<char>`, a view of the input the generator writes
into the host: one method then serves every publication of the grammar — a string, a `TextReader`, a stream
(a `ParserInput<byte>` overload beside it serves `stream bytes`).
`TryAdvance(ref position, length)`, `Ensure(position, length)`, `Peek(position, out value)` and
`Slice(position, length)` read more of the input as they need it:

```dotgram
Record : @string = v: @Fixed & '\n' => v
Records : @string[] = { Record* }

parse Records stream
```

```csharp
partial class Grammar
{
	static bool Fixed(ParserInput<char> input, ref int position)
	{
		return input.TryAdvance(ref position, 4);
	}
}
```

```text examples
ParseRecords("abcd\nefgh\n") → ["abcd", "efgh"]
ParseRecords(reader("abcd\nefgh\n")) → ["abcd", "efgh"]
TryParseRecords(reader("abc\n")) → refused
```

**Over a string only, a span is faster.** Where the grammar reads nothing but strings, the recognizer may
take the input as a `ReadOnlySpan<char>` instead. It cannot tell the end of a buffer from the end of the
input, so a publication that reads a `TextReader` or a stream does not accept it:

```dotgram
Hex = "0x" & @HexRun

parse Hex
```

```csharp
partial class Grammar
{
	static bool HexRun(System.ReadOnlySpan<char> input, ref int pos)
	{
		var at = pos;

		while (at < input.Length && System.Uri.IsHexDigit(input[at]))
			at++;

		if (at == pos)
			return false;

		pos = at;

		return true;
	}
}
```

```text examples
ParseHex("0x1F") → "0x1F"
ParseHex("0x") → refused
ParseHex("0x1G") → refused
```

Its value is the text it covered, like any rule that captures nothing. A recognizer with an `out T` builds a
value, and a capture of it holds that value:

```dotgram
@using System;

Id : @Guid = '{' & g: @ReadGuid & '}' => g

parse Id
```

```csharp
using System;

partial class Grammar
{
	static bool ReadGuid(ReadOnlySpan<char> input, ref int pos, out Guid value)
	{
		if (input.Length - pos >= 36 && Guid.TryParse(input.Slice(pos, 36), out value))
		{
			pos += 36;

			return true;
		}

		value = default;

		return false;
	}
}
```

```text examples
ParseId("{0f8fad5b-d9cb-469f-a165-70867728950e}") → 0f8fad5b-d9cb-469f-a165-70867728950e
ParseId("{0f8fad5b}") → refused
```

The same name may be a predicate and a recognizer, by overloads: `[@Foo]` calls `bool Foo(char)`, `@Foo`
calls the recognizer overload.

**A recognizer is trusted.** The `ref` is the method saying it moves the position; nothing copies
it away or checks it afterwards. Move it backwards or past the end and the rest of the grammar reads
nonsense, undiagnosed. On failure it must leave `pos` where it was. The one check is the one a site asks
for, below.

### A hook's read length: `@M:+`

A recognizer may succeed without moving, and the grammar takes it so. Where it reads at least one item on
every success, say so at the site with a mark glued to it, `@M:+`. A rule that comes back to itself past
such a site is then no left recursion: Polish notation over a host's table of operators reads as written,
where unmarked it is refused (`GRAM5021`), the rule coming back to itself on both sides of the operator.

```dotgram
E : @string = n: ['0'..'9'] => @(n.ToString()) | @Op:+ & l: E & r: E => @("(" + l + " " + r + ")")

parse E
```

```csharp
partial class Grammar
{
	static bool Op(System.ReadOnlySpan<char> input, ref int pos)
	{
		if (pos < input.Length && "+-*/".IndexOf(input[pos]) >= 0)
		{
			pos++;

			return true;
		}

		return false;
	}
}
```

```text examples
ParseE("+1*23") → "(1 (2 3))"
ParseE("+1") → refused
```

The mark is checked: where the method says yes and reads nothing, the parse throws
`InvalidOperationException` — `@Op read 0 items, against its mark ':+'` — in every reading. A marked hook that
is repeated is braced, the quantifier outside, `@{Op:+}+`; `@{Op:*}` says aloud what an unmarked hook says,
that it may read nothing. `@Op:++`, `@Op:*` and `@{Op}` are refused (`GRAM2027`), each with the spelling it
was taken for ([syntax §3.3](../../syntax.md#33-quantifiers--postfix-as-in-regular-expressions)).

Notes:

- Where no method of the role's shape is in reach of the host — in it, around it, in what it derives from,
  in an included grammar's class or a `global using static` — that is said on the grammar (`GRAM4025`)
  rather than by the C# compiler in a generated file.
- Two `out T` overloads of one name with different `T` are a tie, reported rather than guessed (`GRAM4015`).
- A recognizer over the input view may take the grammar's `context` as its last parameter, after an `out T`:
  `bool M(ParserInput<char> input, ref int pos, out T value, Names context)`
  ([context and state](15-context-and-state.md#context--t)).
- In a grammar split into tokens, a terminal that is nothing but `@M` has no beginning the lexer can stop on,
  so the host is asked at every token (`GRAM5011`, a warning); write a regular beginning in front of it.

```dotgram GRAM4025
Number = @NoSuchMethod

parse Number
```

## C# in constructions and guards

After `=>` and `when`, everything under the `@` is the consumer's C#, handed to the compiler as written: a
name, a dotted name, a call, a generic name, or a parenthesized expression. The generator does not parse it;
for `@(…)` it finds the closing parenthesis with C#'s own tokenizer, so a `)` inside a string or a comment is
no end.

```dotgram
@using System;
@using System.Globalization;

Word    : @string = w: { ['a'..'z']+ } => @(w + ")")
Number  : int     = d: { ['0'..'9']+ } => @int.Parse(d, CultureInfo.InvariantCulture)
Color   : @ConsoleColor = c: { ['A'..'Z'] & ['a'..'z']+ } => @Enum.Parse<ConsoleColor>(c)

parse Word
parse Number
parse Color
```

```text examples
ParseWord("ab") → "ab)"
ParseNumber("042") → 42
ParseColor("Red") → Red
```

Notes:

- Captures and the [supplied names](07-values.md#names-the-parser-supplies) are local variables there.
  `=> @M(a, b)` and `=> @(M(a, b))` are one construction.
- A C# mistake is a C# error, reported against the grammar's line through `#line`: a misspelt method
  surfaces where the grammar wrote it.
- `@(` is written together; there is no block form `@{ … }`: code belongs in the host, where there is a
  debugger.

## What the C# side must guarantee

- **Constructions, guards, selectors and recognizers may run more than once**, and for a reading the parse
  then gives up: ordered choice and lookahead try them on the path being read. Keep them free of effects that
  would need undoing ([values](07-values.md#when-a-construction-runs)).
- **Their answers depend on their arguments and the text only.** A reader over tokens remembers where a rule
  failed and answers the next entry there without reading again; a guard that reads a static field which
  changes during the parse may be answered from before the change. State that changes belongs in `context`,
  which the generator can see ([context and state](15-context-and-state.md)). So a hook asked again at the
  same position answers the same — the same verdict and, for a recognizer, the same end and value — from
  whichever rule it is asked; the check that a counted cycle is a chain (below) counts on it.
- **A guard is a question, and may not be asked.** In a quiet reading — a parse that keeps no record of
  what it refused — a guard may be left uncalled where the token in hand cannot begin the turn the guard stands in,
  since the path fails whatever it would answer. A reading that says what it refused calls it where it is
  written, so a refusal's words do not depend on this. Count neither on how often a guard is called nor on
  its being called.
- **A guard does not change what it is handed.** The construction after it may be handed the same
  instance, an array of a run above all, not a copy: a guard that sorts the list it was given changes what
  is built from it, and so does one that keeps the value to change later.
- **A recognizer restores the position on failure**, and may succeed without moving it, unless its site is
  marked `@M:+`, where a success that stood throws. So inside a repetition not bounded at one turn
  (`*`, `+`, `{n,m}`, the steps of a left recursion) an unmarked recognizer that can be the whole of a turn is `GRAM4001`, as `('a'?)*` is: mark
  the site, `@{M:+}*`, where it always moves, or read it outside the repetition, `@Ws & ('a' & @Ws)*`. A rule that comes back to itself
  through such a recognizer, `Frames = @ReadFrame & Frames | eof`, compiles (`GRAM5021` says so), and an entry
  of it where it already stands is cut as an alternative that did not match. Where something is read after
  the call back, as in `Sum = Num | @Ws & Sum & '+' & Num`, the rule is read, where `@Ws` does not move at its
  entry, as the left recursion it is without it, `Sum = Num | Sum & '+' & Num`: as many steps as what follows
  accepts, given back one at a time from the end (`GRAM5021` says so, and why where the rule
  without `@Ws` is no left recursion the language folds). A rule that has to be read as it is written there
  compiles only where its cycle is a chain — it comes back from one place, read past one way, and what follows
  the call back reads nothing or always reads something — and is an error (`GRAM5021`) otherwise
  ([syntax §7.2](../../syntax.md#72-what-the-c-side-must-guarantee)). The repetition over a marked site,
  `Frames = @{ReadFrame:+}* & eof`, needs no check at all.
- **Nothing is caught.** An exception from the C# leaves the parse, from `TryParse…` too.

## Names the generated code keeps

- The generated code gives every name of its own a `_DotGram` in it, so nothing the host declares can hide
  the author's method. A name the grammar writes may not contain it (`GRAM1012`), and the host's members whose
  names do are reserved.
- Every supplied name begins with `parser`: a capture or a parameter may not take one (`GRAM4012`), and using
  one in C# where it is not handed over — `parserInput` in a `when`, a method or a type of that name — is
  `GRAM4053`.

```dotgram GRAM1012
Row_DotGram = 'a'

parse Row_DotGram
```
