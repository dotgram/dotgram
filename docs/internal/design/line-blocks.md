# Line blocks: `use X as …` and `blockline`

**Status.** A specification of a mechanism that is being built, piece by piece, behind the internal compiler option
`LineBlocks`, which is off by default and offered nowhere a user can reach: no attribute, MSBuild property or command
line option sets it. With the option off the generator reads, checks and generates exactly what it did before. Like
everything in this folder, nothing here is a statement about the compiler; where a part has been built, `status.md`
will say so once the feature is published, and until then the tests are the record.

Parts of it are decided and parts are **provisional**: section 6 lists every provisional choice, each with the
alternative that would replace it. Every diagnostic text in section 8 is a draft, and none has an identifier yet. The
rest — the construct's surface, its two scope forms, the word `blockline`, and that the opener commits and the body
does not — is the design the implementation follows. Where building it shows a statement here to be wrong, the
statement is corrected here, in the same change.

Words used throughout: a **block binding** is `use X as R`; X is its **opener**; R its **role**; the lines it
governs form a **block**; what the reader keeps for one open block is a **block frame**; `blockline` is the **block
line step**. ⏎ marks a line break in examples, · a space where it matters.

## 1. What it is for

Some formats carry their structure in the start of each line rather than in brackets: a Markdown quote is the lines
that begin with `>`, a list item the lines indented past its marker, a Python block the lines indented deeper than
the line that opened it. Today a grammar can read such a format only with help from the host (a pre-pass that turns
indentation into tokens, or a hand-written driver); the bindings of `syntax.md` §3.5.1 can count a width
but cannot make every later line of a nested construct begin with every prefix in force.

Two pieces of notation do it:

- `use X as R` reads X where it stands and **opens a block**: from there to the end of its scope, and in everything
  the scope calls, every new line must begin with what R says;
- `blockline` is **a new line of the same block**: a line break, then the prefix of every open block, outermost
  first. It fails where a prefix is missing — and that failure is how a block ends.

```dotgram
Quote  = use QuoteMark as prefix & kids: Blocks            // short form: the rest of this sequence
Item   = use (Marker & Gap) as indent & kids: Blocks
Doc    = "/**" & Text & blockline & use " * " as prefix in Lines & blockline & " */"   // long form: exactly Lines
Blocks = Entry & (blockline & Entry)*
```

One `Blocks` serves the top level, a quote and a list item: inside `Quote` each `blockline` of `Blocks` also reads
`>`; inside an `Item` inside a `Quote` it reads `>` and then the item's indentation. A line that does not begin with
them ends the inner `Blocks`, and the text after it is read by whatever follows the binding's scope.

`Doc` is a construct with a closer: the body `Lines` is under ` * `, the last `blockline & " */"` stands outside it,
so the closing line needs no ` * `.

A Python block (with no blank or comment-only lines; section 6.4 gives the library rules that pass those):

```dotgram
namespace Py
{
    trivia     = { ([' ' | '\t'] | Comment)* }
    Comment    = Std.LineComment("#")
    Statements = Statement & (blockline ~ Statement)*
    Block      = ':' & blockline ~ (use ' '+ as indent & Statements)
}
```

`':'` ends the line that opens the block; `blockline` steps to the next line, reading the prefixes of the blocks
already open; `use ' '+ as indent` reads the new indentation and makes its width the prefix of every later line of
`Statements`. Each `blockline` in `Statements` then demands exactly that indentation: a line indented less ends the
block, one indented more is not a `Statement` and is refused, as CPython refuses it. The line steps are glued with
`~` so that the namespace's trivia, which reads spaces, cannot eat the indentation before the grammar measures it.

## 2. The construct's grammar

In the notation of `syntax.md` (§10 gives the hand-written parser as the authority; these are the productions it
gains):

```dotgram
Choice      = Alternative & ('|' & Alternative)*
Alternative = Sequence & Bound? & ('=>' & Value)?
Sequence    = Element & ('&' & Element)*
Element     = Binding | Glued                          // new: a binding is an element of a sequence
Binding     = "use" & Glued & "as" & Role & ("in" & Glued)?
Role        = "prefix" | "indent" | '(' & Choice & ')'
Glued       = Operand & ('~' & Operand)*                // unchanged
```

Two scope forms, as C#'s two `using`s (`using var x = …;` to the end of the block, `using (…) { … }` exactly the
block):

```dotgram
use X as prefix & Rest          // short: the remaining elements of the enclosing sequence
use X as indent & Rest
use X as (P) & Rest

use X as prefix in Body         // long: exactly Body
use X as indent in Body
use X as (P) in Body
```

The precedence, as rules a reader can apply:

1. **`use` binds looser than `~`, quantifiers, `with`, captures and look-aheads, and tighter than `&` and `|`.** X is
   one glued operand: `use ' '+ as indent`, `use m: Marker as indent`, `use QuoteMark with (…) as prefix`. A sequence
   or a choice as X is bracketed: `use (Marker & Gap) as indent`.
2. **`in` takes one glued operand.** In `use " * " as prefix in Lines & blockline & " */"` the body is `Lines` and the
   closer is outside it. `use X as prefix in A ~ B` binds `A ~ B`. A sequence or a choice as the body is bracketed:
   `use '>' as prefix in (A | B)`; `use X as prefix in A | B` binds `A`, and `B` is the enclosing choice's next
   alternative, as `|` reads everywhere.
3. **The short form ends where its sequence ends.** `use X as prefix & A | B`: the scope is `A`, and `B` is another
   alternative, unbound. `(use X as prefix & A) & C`: the scope is `A`; `C` is unbound. `use X as prefix & A => @(…)`:
   the construction is outside the scope (it reads no text). Each turn of a repetition has its own.
4. **A binding is not an operand.** It takes no quantifier, capture, `with`, `recover` or look-ahead, and stands on
   neither side of `~`. Each is refused with its fix: `(use '>' as prefix in Line)*`,
   `q: (use QuoteMark as prefix & Blocks)`, `use X as prefix in (A ~ B)`. Captures inside the scope are ordinary:
   `use QuoteMark as prefix & kids: Blocks`. A bracketed group that begins with a binding is an ordinary operand, so
   `blockline ~ (use ' '+ as indent & Statements)` is written as it reads.
5. **After a short binding only `&` follows** (or what ends the sequence: `|`, `)`, `=>`, a bound, the end of the
   body). `use X as prefix ~ Y` is refused: a binding reaches the rest of its sequence through `&`; to bind exactly
   `Y`, write `use X as prefix in Y`.
6. **No `recover` on X.** The opener is read whole (section 4.1); `recover` anywhere in a scope is a v1 limit
   (section 7).
7. **A grammar argument is a group.** In `Quoted(use X as prefix & B)` the short binding's scope is `B` and ends with
   the argument; nothing after the call is under it.

## 3. How `use` is recognised

Words in .Gram are contextual: only `true`, `false` and `null` are reserved, and `with`, `recover`, `when`, `parse`,
`find`, `namespace` and `using` are names wherever they do not stand in their own position. `use`, `in`, `as`,
`prefix` and `indent` join them on the same terms, and the rule that recognises `use` is built so that **everything it
takes for a binding is a syntax error today**: no grammar that compiles now changes its meaning.

`use` opens a binding when all of these hold:

1. `use` itself is not a rule head (`StartsRule`) and not the start of any other declaration (`StartsDeclaration`);
2. the token after it is not either: in `R = a & use` followed on the next line by `Marker = 'x'`, by
   `parse (A) as T` or by `find (A) as T`, `use` is a reference to a rule named `use` and the next line keeps its
   meaning;
3. the token after it can begin an operand (an identifier, a literal, `[`, `@`, a binding `$name:`, `?=`, `?!`, …)
   and is **not** `:` (a capture named `use`), **not** one of the suffix words that may follow a reference today
   (`with`, `recover`, `as`), **not** `(` or `{`, and, inside a `switch`'s braces, **not** `case` or `default`, which
   begin the next label there (a case's body may end without `;`: `case 0: use case 1: …`);
4. for `(` and `{` — `use(a)` and `use{2}` are a call and a count of a rule named `use` today — the bracket is scanned
   to its match, bounded as `StartsParameterizedRule` bounds its scan, and the binding is taken only if `as` follows
   the match: `use (Marker & Gap) as indent`, `use { ' '+ } as indent`.

This is the way `parse` and `find` are recognised (`AtPublication`): by what follows the word, never by the word
alone. The language's boundary rule is what makes it safe: an operand after an operand needs a connector, so `use`
followed by an operand is an error in every grammar today.

A directive's target is the one place where `use` may be followed by words that are not a connector: the directive's
own, `parse use stream`, `parse use yield`, `parse use(a) as U`. A binding is never a directive's target, so there the
question below is not asked at all and the target is read as it always was; a binding inside a bracketed target,
`parse (use QuoteMark as prefix & Blocks) as Quote`, is an element of the group and is read as one.

The same question is asked where an operand, not an element, is read — right of `~`, after a capture's `:`, under a
look-ahead, as a quantified operand: a `use` that would open a binding there is told that a binding is not an operand,
with the fix of section 2 rule 4, instead of a missing-connector error.

Once a `use` is a binding, each later mistake has its own message (section 8): `use Marker & Gap as indent` — `use`
reads one operand before `as`; `use QuoteMark prefix` — `as` expected after the opener; `use X as prefx` — a role is
`prefix`, `indent` or `(…)`.

The other words:

- **`in`** is a word only right after a role, where today nothing but `&`, `|`, `)`, `=>`, a bound or the end of a
  body can stand, and not where a rule head begins: a rule named `in` declared on the next line is that rule's head.
- **`as`, `prefix`, `indent`** are role words only right after `use X`. A rule named `prefix` or `indent` is
  unaffected elsewhere. `parse X as Name` keeps `as` as its alias; a binding is not a directive's target (a directive
  takes a quantified core, never an element), and `parse (use QuoteMark as prefix & Blocks) as Quote` reads both: `as`
  after `use X` is the role, `as` after `)` the alias.
- **`indent` inside `as (P)`** is the width (section 4.3). Where a rule or a grammar parameter named `indent` is in
  view from the pattern — in its namespace, an enclosing one or an import, or among the rule's parameters — a bare
  `indent` inside `as (P)` could mean either, and is refused with a message asking to rename the rule or the
  parameter — never silently read as either. A rule named `indent` in another namespace is reached qualified
  (`Ns.indent`), which is never the width.
- **`blockline`** (and `lazyline`, section 6.2) are built-in rules, beside `eol` and `eof`: a rule of the same name
  shadows the built-in, as every built-in can be shadowed, and keeps working.
- **`use` and `using`** never meet: `using X;` imports at file level, `use` binds inside a rule body.

Editors colour `use` as a keyword wherever it opens a binding. `as`, `in`, `prefix` and `indent` are coloured only in
their positions, by the language service's semantic classification, not by a fixed word list, so a user rule named
`in` is never coloured as a keyword.

## 4. Semantics

### 4.1 The opener commits; the body does not

- **X is read atomically**, as `{ X }` reads it, in both forms. A width or a prefix is a measurement: read two ways it
  would accept what the format refuses. Without the commit, `use ' '+ as indent` could give a space back to trivia and
  re-measure: `a:⏎····b⏎···c` would be accepted where CPython reports an indentation error. With it that input,
  `a:⏎····b⏎··c` and a deeper line are all refused, and the correct inputs accepted.
- **The body is not committed** — `Body` in the long form, `Rest` in the short one. `use '>' as prefix in (A | B)`
  keeps its ways back between `A` and `B`; an author who wants a commit writes `{ }`. On accepted inputs this changes
  no answer; it costs memory linear in the uncommitted text on the engine (records until an enclosing commit releases
  them), not more.

### 4.2 Frames and scope

- **A frame** is made where X succeeds: its parent frame; its prefix — the site of X (as a prefix or inside `(P)`),
  or, for `indent`, the width in columns; where X began and where it ended; and its kind, **marker** (`as prefix`, a
  `(P)` without `indent`) or **indentation** (`as indent`, a `(P)` with `indent`).
- In the compiled grammar each binding is a block with a number of its own, its site; a copy of a rule's body (a
  specialisation, a copy made by a rewrite) is another site. A site is the identity of that one block and nothing
  more: two copies of one binding read the same prefix, and what is kept per prefix and per frame is keyed by the
  recognizer's shape, so that copies share frames and kept answers.
- Frames are **persistent** — never changed once made — and **interned by content**: a replay that makes the same
  binding at the same place gets the same frame.
- **Scope.** The new frame is the current one for the binding's scope and for everything that scope calls; at the
  scope's end, whether it succeeded or failed, the current frame returns to the parent. The short form's scope is the
  remaining elements of the innermost enclosing `&` sequence (a group ends it, an alternative ends it, each turn of a
  repetition has its own); the long form's is the `in` operand and nothing else.
- **A way back restores the current frame.** It is part of the reading state, as the position is. The reader by
  methods replays a rule from its start when it comes back into it, so the binding is made again and interning hands
  back the same frame. The engine writes one record at the binding (holding the previous frame) and one at the
  scope's end (so that a way back into the scope restores the inner frame), as `with state` does.
- **The seam after X.** Between X and the first element of its scope stands an ordinary `&` seam: the trivia of the
  namespace the binding is written in, as anywhere else. A binding adds no seam and removes none.
- **What a binding is not.** It gives the scope no text of its own: `eol`, `eof`, `any`, classes and literals read the
  input as it stands, so `(?!eof & any)*` inside a quote reads the next line's `>` and beyond. A capture across lines
  holds the prefixes it read over. Only `blockline` (and `lazyline`) read prefixes.

### 4.3 The three roles

What every `blockline` in the scope reads for this frame, after the prefixes of the frames outside it:

- **`as prefix`** — X again: the recognizer, not the text it read the first time. `use '>'+ as prefix` lets
  `>>> a⏎> b` continue.
- **`as indent`** — as many columns of white space as the frame's width (the width is provisional, section 6.1: from
  the start of the line's content to the end of X). A width of 0 makes no frame.
- **`as (P)`** — P, where `indent` inside P stands for the width as `as indent` measures it:
  `use (Marker & Gap) as (BlankRest | indent)`. `indent` may appear alone or as the last alternative of P's choice.

**Blank lines under `indent`.** Part of the role's definition, and not provisional: under `indent` — as the role, or
inside `(P)` — a line that holds only spaces (and tabs, as the column policy of section 6.3 counts them) up to its
line break, or up to the end of the input, satisfies the frame, which reads min(its width, the spaces the line has).
A marker prefix is never passed this way: a line without `>` ends a quote, blank or not.

An indented code chunk (CommonMark's four-space code) whose blank line is wider than the indentation:

```dotgram
Code = use "    " as indent & lines: CodeLines
```

On `····a⏎······⏎····b` the second line has six spaces: the frame reads four, and the two that remain are the line's
content — the code keeps them, as CommonMark requires. A line of two spaces would satisfy the frame too, reading two.

A list item over indented code: `use (Marker & Gap) as indent` on `-·` makes a frame of width 2; inside it a code
chunk's frame of width 4. On a blank line of three spaces the item's frame reads two (its width), the code's frame
reads the one that is left, and neither ends; on a blank line of seven spaces they read two and four, and one space is
content. Each frame takes its own width, up to what the line has.

### 4.4 `blockline`

`blockline` reads a line break (as `eol` does), then the prefix of every frame in force, from the outermost inward. It
fails where a prefix is missing, and where nothing follows the break (section 4.7). That is all it reads: what the
line holds after the prefixes is the grammar's. A `blockline` refused for a missing prefix says nothing — a block's end
is not an error; if the parse then fails, the refusal is the next expected element's.

In a grammar with no binding `blockline` is a line break with something after it, and generates nothing more.

A line step has one answer: at a given position under given frames it either fails or ends at one place. The break is
the longest of `\r\n`, `\n` and `\r` and is never read again shorter, and each prefix is read once.

The answer of a frame's prefix is read once per (line break, frame) and kept: the same frame asked at the same break
again — by another alternative, by a replay — gets the same answer without reading. So a prefix, like X, commits for
that line: on a blank line both alternatives of `(?=IgnoredLine(C) | indent)` succeed, and the first one taken is the
answer.

### 4.5 Nesting

Frames stack outermost first, and `blockline` reads them from the root.

| Written | Lines of `A` begin with | Lines of `B` begin with |
| --- | --- | --- |
| `use '>' as prefix & A & use '>' as prefix & B` | `>` | `> >` (the second binding is in the first's scope) |
| `use '>' as prefix in A & use '>' as prefix in B` | `>` | `>` (siblings) |
| `use '>' as prefix in (A & use '>' as prefix & B)` | `>` | `> >` |
| `use '>' as prefix & (A \| use '>' as prefix & B)` | `>` | `> >` |
| recursion: `Quote = use QuoteMark as prefix & Blocks`, with `Blocks` reaching `Quote` | — | one frame per level |

Two alternatives that bind at the same place each have their own stack after it.

### 4.6 Factoring through a rule with a grammar parameter

The short form's scope never crosses a rule's boundary: `Open = use QuoteMark as prefix` followed by
`Quote = Open & Blocks` binds nothing, and is refused (a binding that governs nothing), not silently accepted. The way
to name the construct is a rule with a grammar parameter (`syntax.md` §4.2: an argument may be a piece of grammar):

```dotgram
Quoted(body) = use QuoteMark as prefix in body
Quote        = Quoted(Blocks)
```

### 4.7 End of input

`eof` is the end of the input, never the end of a block. A scope ends before the line break it cannot continue, and
whatever follows the scope reads that break.

| Input | `blockline` at the marked break | What reads the rest |
| --- | --- | --- |
| `a⏎` — the last break, nothing after it | fails: no line follows | the grammar's own end, `eol? & eof` (or `LineDocument`, section 6.4) |
| `a⏎⏎` | the first break: succeeds onto an empty line where no frame is open or every frame is an indentation frame; fails under a marker prefix. The second: fails | as above |
| `a⏎··` — spaces, no final break | succeeds: a line of spaces follows (an indentation frame is satisfied by it, a marker frame is not) | the grammar |
| any of these inside a scope | the scope ends before the break it cannot continue | whatever follows the scope |

## 5. What X and P may be

X as a prefix (`as prefix`, read again at every line step) and P (read only there) are **prefix recognizers**:

- of bounded reach, except for a run of one class written in place — a class or a single-character literal
  (`' '+`, `'>'+`, `[^ '\r' | '\n']*`); a run of a rule call or of a choice is refused even where it reads one
  character, so write the class inline: `['>' | '<']+`, not `('>' | '<')+` or `Mark+`;
- with no capture, guard, host call or binding inside, and not reaching `blockline`, `lazyline`, a binding or
  themselves;
- reading no line break; a look within the line is allowed in P (`?=IgnoredLine(C)`), and stops at the line's end.

A prefix is read once per (line break, frame) and its answer kept (section 4.4).

The check runs on the rule as compiled: a parameterized call is specialised into an ordinary rule before it is
checked, and what it finds wrong is reported at the call the author wrote, since the author cannot edit a library
rule. `IgnoredLine(BlockComment("/*", "*/"))` as a prefix reaches past the line break and is refused there.

Blank lines under `indent` are part of the role (section 4.3), not something P has to say.

An opener of `as indent` or `as (P)` is read once, where it stands, and is an operand like any other: it may capture
and bind text (`use m: Marker as indent`). Only what is read again at line steps is held to the rules above.

## 6. Provisional parts

Each of these is a choice the implementation takes now and confines to one place, so that another answer is a local
change. None is final until the feature is published.

### 6.1 The width of `as indent` — provisional

The width is **the columns from the start of the line's content to the end of X**. The start of the content is where
the line stood after the prefixes in force or, where an enclosing frame was opened on the same line, the end of that
frame's X. So `- - a` is two items of width 2; `use (' '{0,3} & Marker & Gap) as indent` on `···- foo` gives 5;
`"f = " & use ("let" & trivia) as indent` on `f = let x = 1` gives the column of `x` (8), which is what a
Haskell-style block needs; `Marker & use Gap as indent` on `- a` gives the item's width, 2.

*Alternative:* only the columns X itself read (4 for the `let` line, 1 for `Marker & use Gap`).

### 6.2 `lazyline` — provisional

A second line step for Markdown's lazy continuation: a line break after which the frames need not all be continued;
it reads the prefixes that are there. No binding may be reached after a `lazyline` before the next `blockline`. A
grammar that never says `lazyline` carries no state for it.

```dotgram
Para = Line & ((blockline & ?!Stops | lazyline & ?!LazyStops) & Line)*
```

*Alternative:* another name, or no such step (Markdown's lazy lines then not read exactly).

### 6.3 Tabs — provisional

A declaration `tabstop = n` that only the block operations use: `as indent` measures in columns, and later lines'
indentation is read as columns of spaces and tabs; a width that ends inside a tab fails — no tab is split. Python's
rule (tabs to multiples of 8) is expressible; CommonMark's few examples that split a tab are not, and leave the tab's
spreading to the host. **Until it is built, a tab is one column.**

*Alternative:* spaces only; or tabs split, with the columns of a tab already read kept in the reading state.

### 6.4 The standard library's "Lines" rules — provisional

The core has no namespace-wide line policy: no declaration says which lines do not count or what the start of a line
reads. Those are ordinary rules of `Std`, a reader can open them, and they stand where they act. Their names are
working names:

```dotgram
// A line that does not count: spaces and tabs, maybe a comment, up to its line break or the end.
IgnoredLine(comment) = { Space* & comment? } & ?=(eol | eof)

// The rest of this line, a line break with the prefixes in force, then past every line
// that does not count. Ends at the first character of the next line that counts.
NextLine(comment) = { Space* & comment? } & blockline & (IgnoredLine(comment) & blockline)*

// Lines of one kind; the value is the list of them.
LinesOf(line, comment) : line[] = line & (NextLine(comment) & line)*

// A block indented deeper than the line that opens it: begins with the line break, ends where a
// line is indented less; a line that does not count passes at any indentation.
IndentedBlock(line, comment) : line[] =
    NextLine(comment) & use Space+ as (?=IgnoredLine(comment) | indent) & lines: LinesOf(line, comment) => lines

// A body of lines inside whatever holds it: lines that do not count before and after it belong
// to it, up to where the prefixes in force stop.
LinesIn(body, comment) : body =
    (IgnoredLine(comment) & blockline)* & value: body & { Space* & comment? } & (blockline & IgnoredLine(comment))* => value

// A whole input of such lines.
LineDocument(body, comment) : body = value: LinesIn(body, comment) & eol? & eof => value
```

`Std` has no trivia, so nothing is woven inside these rules: a line read after `NextLine` starts exactly where the
prefixes in force leave it. `IndentedBlock` keeps its look even though a blank line already satisfies `indent`: a
comment-only line must pass at any indentation too. Until the feature is published they exist only with the option on
(they say `blockline`, and a user rule of one of these names under `using Std;` would otherwise collide).

Python:

```dotgram
using Std;

namespace Py
{
    trivia    = { ([' ' | '\t'] | Comment)* }
    Comment   = LineComment("#")
    Module    : Statement[] = LinesOf(Statement, Comment)
    Statement = Compound | Simple
    Compound  = "if" & Expression & ':' & Suite
                  & (NextLine(Comment) ~ "elif" & Expression & ':' & Suite)*
                  & (NextLine(Comment) ~ "else" & ':' & Suite)?
              | …
    Suite     = IndentedBlock(Statement, Comment) | Simple        // `if x: y` keeps its suite on the line
}

// Published from the top level, whose trivia is empty, so that the first line's indentation
// is not eaten before the grammar reads it.
File = LineDocument(Py.Module?, Py.Comment)
```

Same-level continuations (`elif`, `else`, `except`, `finally`, a decorator before `def`) are a second line at the
same level inside one statement; the author writes `NextLine(Comment) ~ "else"`. Written with `&`, trivia would eat
the indentation and `if a:⏎····b⏎··else:` would be accepted; a warning catches that (section 8).

Markdown uses none of them (its blank lines count). A Python body inside a quote:
`Quote = use QuoteMark as prefix & Std.LinesIn(Py.Module, Py.Comment)` — `LinesIn` keeps a trailing comment line
`> # c` inside the quote rather than leaving it to be read as a new quote.

*Alternative:* two declarations per namespace, one for what the start of a line reads and one for which lines do not
count, applied by the generator as it applies `trivia`.

### 6.5 The closer warning — provisional

The short form makes one mistake easy: `Doc = "/**" & Text & blockline & use " * " as prefix & Lines & blockline &
" */"` never closes, because the closing `blockline` is inside the scope, asks for ` * `, and ` */` does not begin
with it. The warning: in a short binding's own sequence, take the last element that can take line steps repeatedly
(a repetition that reaches `blockline` or `lazyline`, directly or through calls — `Lines`, `Blocks`, `Statements`);
warn if any element after it reaches a line step, directly, inside a group, or through a call. It fires on the doc
comment above, on the closer factored into a rule (`End = blockline & " */"`), on the closer grouped
(`(blockline & " */")`) and on a heredoc (`"<<" & use ' '+ as indent & Lines & blockline & "END"`); it is silent on
`Quote`, `Item`, `Code` and the Python block, on `use '>' as prefix & Para & blockline & Para`, and on a fenced block
inside a list item. It cannot tell a closer from a last body line, so a fixed last line that belongs to the block
(`use '>' as prefix & Para & blockline & Footer`) is warned of too; the cure keeps the meaning:
`use '>' as prefix in (Para & blockline & Footer)`.

*Alternative:* no warning, the long form documented as the way to write a closer; or an error on any `blockline`
written directly in a short form's sequence.

## 7. v1 limits

- No `recover` under a block: on X, or anywhere a binding's scope reaches — and a scope runs through every call, so a
  grammar with `recover` anywhere under a block is refused.
- Not over tokens: a grammar with a binding is read over characters; asked to be cut into a lexer and a parser, it is
  refused with the reason.
- No streamed forms for a grammar with a binding: a publication that reaches a line block is not handed over in parts
  (`yield`), read through a buffer, read from a position the caller names (`positional`) or hunted for with `find` —
  a reading that begins inside a line knows no block open there. Each is refused where it was asked; the window a
  `find` is offered beside it unasked is left out instead. A look over a rule that reaches a binding (`?=Quote`) is
  read as any look is: the scope it opens ends with the look, and nothing is kept for it by position.
- Not lowered flat on the engine.
- No answer kept by position for a rule that reaches a line step or a binding: its answer at a position depends on the
  frames open there, so a cell keyed by the position alone would be a silently wrong parse. This exclusion is on trial:
  if the counted ladders show it is not linear, such rules get cells keyed by the position and the interned frame.
- No binding, capture, guard or host call in a prefix (section 5).
- A refusal says nothing about blocks unless `on fail` is written.
- A block that closes where the next token would not parse (Haskell's rule) is not expressible.

## 8. Diagnostics

Ids are assigned when each one is implemented. Until the feature is published they are reported by the code only —
neither catalogued nor listed in `diagnostics.md` — and every text below is a draft.

| When | Level | What the message says |
| --- | --- | --- |
| A malformed binding: a sequence or choice as X without brackets (`use A & B as …`); no `as`; an unknown role; `in` with no operand | Error | each its own: `use` reads one operand before `as` — write `use (A & B) as …`; `as` expected after the opener; a role is `prefix`, `indent` or `(…)`; the body expected after `in` |
| A binding where an operand stands: under a quantifier, a capture, `with`, `recover`, a look-ahead, either side of `~`; `use X as prefix ~ Y` | Error | a binding is not an operand, with the fix for the case: `(use … in Line)*`, `q: (use … & Blocks)`, `use … in (A ~ B)` |
| A short binding that governs nothing: last in its sequence, alone in a group or a rule | Error | write `use … in Body`, put it in the sequence it governs, or use a rule with a grammar parameter |
| `recover` on X, or anywhere a binding's scope reaches | Error | a limit of this version, said as one |
| X or P holds what a prefix may not: a capture, guard, host call, binding or back-reference; reaches itself, a line step or a binding; a look that can pass the line's end; an unbounded reach other than a run of one class written in place. Reported at the call site for a specialised library rule | Error | what a prefix may hold, and which part of this one is not |
| `indent` used wrongly inside `as (P)`: not alone or last in P's choice; a rule or a parameter named `indent` in view, which the width would hide (outside `as (P)` the word is an ordinary name) | Error | per case |
| `blockline` or `lazyline` inside `trivia` | Error | a line step is the grammar's, not trivia's |
| A grammar with a binding asked to be read over tokens, asked for a streamed form, or asked to be lowered flat on the engine | Error | a limit of this version, with the reason |
| A binding reachable after `lazyline` before the next `blockline` | Error | a lazy line continues the blocks it found; it cannot open one |
| Nothing in a binding's scope reaches a line step | Warning | the binding can never be read |
| The closer of section 6.5 | Warning | this line break is inside `use … as …` and asks for its prefix; if it ends the block, write `use … in Body` |
| A seam whose trivia can read a space or a tab can stand right after a line step (through calls and optional tails) in a grammar that binds `as indent` or `as (P)`; a published rule reaching a line step from a namespace whose trivia reads spaces | Warning | the indentation is eaten before it is measured; glue with `~`, or write `~ trivia ~` where the space is meant |
| `blockline` in a rule whose trivia can read a line break | Warning | the break may be gone before the step is asked |
| While it is being built, with the option on: a grammar with a binding reaches a stage that does not compile it yet | Error, temporary | line blocks are not compiled yet |

Every warning has a rewrite as its cure, because a warning in a `.gram` file can be suppressed only for a whole
project. A `blockline` in a grammar with no binding needs no diagnostic.

## 9. Cost

**Per line step.** A `blockline` (or `lazyline`) on a line of length L under D frames costs the characters its
prefixes read, plus, where frames have prefixes that read nothing, K² · log D for K distinct prefix kinds: such frames
are passed together, a binary search per kind, not one by one. A prefix with a look within the line (section 6.4)
costs O(L) once per (position, rule) — the look's answer is kept, since it reads text only — and O(1) for every further
frame asking it at that position. Frames whose prefix is the same look-carrying rule are passed together, as frames
whose prefixes read nothing are.

**Over a parse.** That, summed over the line-step calls. How many calls one line break sees is the grammar's own
backtracking there and is not bounded by the mechanism; the mechanism adds no more than one prefix reading per
(line break, frame), because that answer is kept. A run of b lines that do not count before a dedent of d levels is
re-read once per closed level: O(b · d) with the kept look answers and the grouping, and d ≤ D bounds it. Without
them an adversarial staircase is quadratic; the counted ladders of section 10 are what holds the bound.

**Kept per (line break, frame):** whether the frame's prefix is there, and where it ends. One entry per distinct pair
asked; frames themselves are interned, so a replay adds none.

## 10. Acceptance

The behaviours the implementation must show, each as a test:

1. **A non-atomic body:** `use '>' as prefix in (A | B) & '!'`, `A = "ab!"`, `B = "ab"`, on `>ab!`: `A` reads all,
   `'!'` fails, `B` is taken; with `{ (A | B) }` the input is refused. The same with the short form inside a group.
2. **Nesting:** the five rows of section 4.5; two alternatives binding at one place, each with its own stack.
3. **Empty and dead scope:** `(use QuoteMark as prefix) & Blocks`, `Open = use QuoteMark as prefix`, a binding last in
   an alternative — the error; a scope with no line step reachable, in both forms — the warning; `Quoted(Blocks)`
   (section 4.6) accepted.
4. **Misaligned dedent:** with `':' & blockline ~ (use ' '+ as indent & Statements)`, `a:⏎····b⏎···c`,
   `a:⏎····b⏎··c` and `a:⏎····b⏎·····c` refused; `a:⏎····b⏎c` and the aligned case accepted; nested blocks.
5. **One position under two frames:** one rule asked at one position under two different frames; the kept answers
   show no cross-talk, and a replay finds the interned frame.
6. **Widths:** `- - a`, `···- foo`, `Marker & use Gap as indent`, a mid-line `let`-style opener (section 6.1); blank
   lines under `indent`: a code chunk with a blank line wider than its indentation, and a list item over indented code
   (section 4.3).
7. **End of input:** every row of section 4.7, in every reading.
8. **Parsing the construct:** `use X with (…) as prefix` accepted; `use X recover S as prefix` refused;
   `use Marker & Gap as indent`, `use QuoteMark prefix`, `use X as prefx` refused, each with its own message;
   `use X as prefix ~ Y` and `A ~ use X as prefix & B` refused as "not an operand"; `use X as prefix in A & B` and
   `use X as prefix in A | B` bind `A` only; `Quoted(use X as prefix & B)` ends the scope with the argument;
   `parse X as Name` and `parse (use X as prefix & B) as Name` read as section 3 says; with a top-level rule named
   `indent`, a bare `indent` inside `as (P)` refused.
9. **`use` as a name:** a rule named `use` declared, referenced and called (`use(a)`, `use{2}`, `use with (…)`) as
   today; a capture `use:`; `parse use as U`; a body ending in `& use` followed on the next line by `parse (A) as T`,
   `find (A) as T` or a rule head, each keeping today's meaning; a rule named `in` declared on the line after a
   binding; a capture `in:`; a user rule named `blockline` shadowing the built-in.
10. **Four readings equal** — by methods with the immediate carrier, by methods on the tape, and on the engine with
    each — on every test above.
11. **CommonMark's block examples** read by a grammar written with these words, as block structure, against the
    specification's expected output.
12. **A Python corpus against CPython:** the line and depth of every statement of a corpus of real sources, as
    CPython's tokenizer reports them.
13. **Counted ladders:** inputs that double in nesting depth, in alternating line breaks, in blank runs before a deep
    dedent, and in nested bodies that are given back at every level, on accepted and refused inputs: every count
    (prefixes read, lines worked out, internal steps) doubles with the input and no more.
14. **The option off:** the generator's output for every grammar in the repository byte-identical to its output
    without this mechanism; and a grammar without a binding generates the same text with the option on.

## Open points

Questions found while writing this text that the design does not settle yet. Each is to be decided, here, by the part
of the implementation that meets it.

1. **The kind of a `(P)` frame that has both a marker and `indent`.** Section 4.2 gives a frame one kind, marker or
   indentation, and calls a `(P)` with `indent` an indentation frame. A P such as `(BlankRest | indent)` is both: its
   first alternative is a marker, its last a width. Nothing built so far depends on the kind; a later construct that
   treats the two kinds differently (suspending indentation inside brackets while a quote's marker stays) would, and
   must decide it.
2. **A blank line under a look-carrying frame.** Under `as (?=IgnoredLine(C) | indent)` (section 6.4) the look is the
   first alternative and succeeds at zero width on a blank or comment-only line, so the frame reads none of that
   line's spaces, where a plain `indent` frame would read min(its width, the spaces). A frame nested inside then reads
   from column 0 of that line. Harmless while everything inside such a frame is the same language (no known format puts
   a foreign marker frame inside an indentation frame); stated so that the tests of `as (P)` hold it.
