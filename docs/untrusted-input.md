# Untrusted input

What a generated parser bounds when the text comes from someone else, what it does not bound
today, and what to do about the difference. Nothing here is a sandbox: a parser runs the C# the
grammar names (`=>`, `when`, recognizers of the host) with the caller's rights, and only that code.

## What holds

- **Positions do not wrap.** A position fits an `int`, compaction of a buffer included, and an input
  that would pass it is a resource error rather than a wrong position
  ([§6.3](syntax.md#63-the-input-type-picks-the-execution-mode)).
- **Deep nesting does not overflow the stack.** A rule a cycle re-enters checks the stack as it
  begins, and where the margin is gone the reading goes on, from that rule, on a stack of its own.
  The class's `Limits.MaxExtraStacks` says how many such stacks a reading may take; past that it
  fails with `InsufficientExecutionStackException`
  ([§6.5](syntax.md#65-maxextrastacks-how-deep-a-reading-may-go)). A reading over a window — a
  `TextReader` or a `Stream` — cannot move to another stack, and fails where the stack runs low.
- **So do the packages' own walks of what was read.** What moves is the generated reader; the C# around
  it — an action that walks what it was handed, a walk of the finished value — recurses on whatever
  stack it is called on, and a stack overflow ends the process. DotGram.Sql, DotGram.ExpressionLanguage
  and DotGram.QueryLanguage carry each such walk onto a stack of their own where the one it is on runs
  low, as the reader does, and a test of each package fails on a cycle of its calls that does not check
  first. Those stacks are not counted by `MaxExtraStacks`; what bounds them is the depth the reader let
  through. The expression language also makes its lambdas on a stack with room for their types: the
  runtime binds a delegate by recursing in native code over the nesting of its signature's types, and
  `(x, (x, …))` nests a tuple as deep as the text. That is the only one of the runtime's own recursions
  over a type that the packages carry; see below for the ones they do not.
- **A grammar can bound its nesting in levels.** `MaxDepth` on `[Gram]` asks the reader to count how
  deep it nests — a bracket, a parenthesis, a prefix operator is a level; a repetition and left recursion
  are none — and the call one level past the limit fails with `InsufficientExecutionStackException`
  before it is made ([§6.5](syntax.md#maxdepth-how-deep-the-input-may-nest)). A grammar that does not write
  it counts nothing and pays nothing. The expression language and the query language count;
  `ExpressionParser.Limits.WithMaxDepth(n)` sets the expression language's limit, which it also holds
  every type a text makes to, made in a loop or from a list as much as by nesting: a rank of `int[][]…[]`,
  a step of a chain such as `.Select(x => new[] { x })`, what an operator gives back, and the elements of a
  tuple or an array — a flat tuple's type nests a level for every seven elements. A hole of an interpolated
  string and the body of a lambda read again once its parameters have types are read by readings of their
  own: each is a level, refused past `n` of them inside one another, and the one `k` deep is read with
  `n − k + 1` levels, so the text as a whole nests at most `n × (n + 3) / 2` levels — `n` where it has
  no such reading. Refusing a text of nested holes costs about `n` re-reads of it, Θ(length × n): at 128, a
  megabyte of holes in holes takes 20 to 25 seconds to refuse here, where with no limit the cost is the
  square of the length. Bound the text's length against the time. The query language holds its parse to
  four levels of the grammar for each level of `QueryOptions.MaxSyntaxDepth`, so a text nested far past
  that bound is refused before it is read whole. The readings by the engine (the buffered `TextReader`
  and `Stream` forms of a recursive grammar) do not count.
- **A `stream` publication can bound what it holds.** The buffered `TextReader` and `Stream` forms take
  `maxBufferedInputLength` per call, with the class's `Limits.MaxBufferedInputLength` as the default; input held
  past it throws `IOException`, apart from a mismatch of the grammar
  ([§6.3](syntax.md#63-the-input-type-picks-the-execution-mode)). It bounds the input retained, not
  the parser's whole memory.
- **The limits are the program's to set.** Every generated class holds them in a static `Limits`,
  an immutable `ParserLimits` that starts as what `[Gram]` wrote (`MaxExtraStacks`,
  `MaxBufferedInputLength`) and that a program changes while it runs:
  `MyParser.Limits = MyParser.Limits.WithMaxExtraStacks(4)`. A parse reads it once, as it begins,
  so setting it while other threads parse is safe, and a call's own `maxBufferedInputLength` still wins
  ([§6.5](syntax.md#limits-at-run-time)). The packages say so in their own words:
  `SqlParserOptions.Limits` in `DotGram.Sql`, which a parser is made with and keeps,
  `ExpressionParser.Limits`, and `WebParsers.Limits` for every parser of `DotGram.Web`.
- **What a streamed parse holds is what it cannot yet let go of.** Where the generator gives a reader
  overload, it has proved that the parse needs nothing a window has moved past: in a well-formed feed
  that is about one record. The values the caller keeps of the records are the caller's.
- **A refusal's text is bounded, whatever the input.** A generated parser's `Error` names at most
  100 of the things that would have fit and counts the rest
  ([§7.5](syntax.md#75-recognition-outcomes)), and where a package's own message quotes the input —
  `CookieDate.Parse`, a name the expression or query language does not know, a JSON Patch's paths and
  values, a script's variable or file name — it quotes at most 80 characters of it, the last an
  ellipsis where it is cut. A refusal of a megabyte of junk is a message of a few hundred characters,
  and the position it carries is exact.
- **Time.** The generator warns of the shapes it knows to read a refused input more than a linear
  number of times: `GRAM4051` and `GRAM4052` (exponential), `GRAM4016` and `GRAM4054` (a power of
  the nesting depth), `GRAM5016` (memory quadratic in a list's length), `GRAM5022` and `GRAM5023`
  (time quadratic in the length of a run refused at its end, in a file where a publication is not read
  by methods, or that names `eos`; nothing is said where the author's own options — `Direct = false`,
  `Lexical = true`, the buffered options, a grammar that recovers — leave no copies to drop), and
  `GRAM5021` (a rule read as it is written past a recognizer that may not move: it compiles only where
  its cycle is a chain, [§7.2](syntax.md#72-what-the-c-side-must-guarantee) — each rule of it comes
  back from one place, read past one way, followed round the cycle by nothing or by something that
  always reads, reading no text two ways, which the build shows by following everything the cycle reads and refuses
  where it cannot, and calling nothing else that comes back to a rule that
  counts — and its count then adds at most the square of the input left to what a refusal costs
  without it, the cube for a `find` over a text of refused starts; what the grammar costs without
  the count, the warnings above, stays what it is; any other such rule is an error). Read from a string by methods,
  such a refusal goes as deep as the input is long, a level of the stack a character: with `MaxExtraStacks` set, a
  long refused input ends in `InsufficientExecutionStackException` once those stacks are used, and with none set it
  is refused on as many stacks as it takes. Read by the engine — with `Direct = false`, and in every form the build
  reads by the engine whatever that option says, such as the buffered `TextReader` and `Stream` forms of a recursive
  grammar ([`GRAM5014`](diagnostics.md#gram5014)) — the levels are entries in memory and not on the stack: the input
  is refused whatever `MaxExtraStacks` says, and what bounds the reading is the length of the input. Silence
  is not a proof, as those messages say themselves ([diagnostics](diagnostics.md)): no option or check promises linear
  time for a grammar of yours, so test it on the refused inputs you expect.
- **The packages.** `DotGram.Finance` reads a FIX stream a message at a time, each at most the
  context's `MaxMessageLength`, 16 MiB by default, and one field at most `MaxRetained`, also 16 MiB.
  `DotGram.ExpressionLanguage` is [not a sandbox](https://github.com/dotgram/dotgram/blob/main/src/DotGram.ExpressionLanguage/README.md#it-is-not-a-sandbox):
  a text it reads names types and members, and reading it can already run code. A lambda there that
  says no types is read once for each type a call could give it, and nested ones multiply: past a
  limit on lambdas read again, a text is refused and asked to write the types.
  `DotGram.QueryLanguage` is the closed alternative for queries: a text can name only the entities
  and fields the host declared, each only where the host allowed it ([the query language](query-language.md)).

## What does not

Plainly, as of this version:

- **No default limit on anything.** `MaxBufferedInputLength` is `int.MaxValue` and `MaxExtraStacks`
  is `int.MaxValue`, no limit, unless the grammar or the program says otherwise, and `MaxDepth` is counted only
  where a grammar writes it; the packages ship with no limit set, apart from the expression language's limit on
  lambdas read again, above, and the query language's bounds on a text, which it has by default. A string input is in memory before the parse
  begins, and a parse into memory builds the whole result.
- **The `TextReader` overload of a plain `parse` has no bound on a record.** Its window doubles until
  the longest record fits, and there is no `maxBufferedInputLength` on it: a file of one line without a line end
  is held whole. A grammar over segments reads its lines through the same window. Only the `stream`
  forms take `maxBufferedInputLength`.
- **JSON has no depth limit by default.** `DotGram.Web` reads nesting as deep as the input goes, on as
  many stacks as it takes (a test reads 100,000 levels), and the memory of the tree grows with it.
  RFC 8259 §9 lets a parser set a limit; this one leaves it to the caller. `WebParsers.Limits` bounds
  the stacks, which bounds depth coarsely — a stack holds some thousands of levels, how many depending
  on the runtime — and not in levels.
- **Code the parse calls may run on another thread.** A host's code that a reading or a walk calls — an
  action of your grammar, a user-defined operator the expression language folds — runs on whichever
  stack the reading is on at the time, which may be one of those threads. The caller's execution context
  (every `AsyncLocal`) and cultures go with it; its thread-static state does not, and a lock the calling
  thread holds is not held there, so such code waiting for that lock waits for ever.
- **Without `MaxDepth`, a deeply nested type can end the process while the text is read.** The
  expression language lets the runtime refuse what the runtime refuses — an operator or a conversion its
  types have not, `+` on an array, `==` on two tuples — in the runtime's own words, and the runtime names
  the types in those words by recursing over their nesting, in native code, several hundred bytes a level.
  A text that builds a type a few hundred levels deep and is then refused there ends the process with a
  stack overflow: `default(int[][]…[]) + 1` at 400 levels (an 800-character text) on a 256 KiB stack, at
  1,600 on 1 MiB. An array of a value tuple nested about ten thousand deep, `new[] { (x, (x, …)) }`, is
  the same: making its type is the runtime's recursion. With `ExpressionParser.Limits.WithMaxDepth(n)` set,
  no such type is made: each of these is refused with `InsufficientExecutionStackException` as its type
  passes `n` levels.
- **Without `MaxDepth`, compiling a deep result is the runtime's recursion.** The runtime recurses over a
  type's nesting outside the packages' walks: compiling an expression tree — `ExpressionParser.Compile`, or
  `LambdaExpression.Compile` on what `Parse` gave — or naming its type (`Type.FullName`, `ToString`) can
  overflow on a type nested a few thousand deep anywhere in the tree (between two and four thousand on a
  1 MiB stack), and running a compiled lambda that builds a value type nested as deep — `(x, (x, …))` —
  takes stack that grows with the square of the nesting: on a 1 MiB stack it ends the process somewhere
  between 256 and 512 levels, on 256 KiB between 192 and 256. A flat tuple is the same, a level for every
  seven elements and wider at each: on 256 KiB, running one of 700 elements ends the process. With the
  limit set at 128, every such text the tests know is read and compiled on a thread of 256 KiB, and one
  level more is refused while it is read; each runs there too, except a flat tuple at the limit (896
  elements), which runs on 1 MiB. At 64, every one of these shapes runs on 256 KiB. That is said of depth only:
  `MaxDepth` bounds neither how large a value is nor how long a run of `&&` is (below).
- **`MaxDepth` bounds how deep the text nests, not how deep a tree its value is.** Left recursion is a
  loop and no level, so `x + x + … + x` of a hundred thousand terms is read under any limit, and the
  expression language builds a tree a hundred thousand deep from it. The packages' own walks check their
  stack; `Expression.ToString()` (the runtime's `ExpressionStringBuilder`), compiling a run of `&&` or `||`
  (below), and a visitor or a printer of
  yours that recurses over the tree, do not, and overflow on such a tree long after the parse. Bounding the
  text's length bounds the tree, a character a level at least.
- **`MaxDepth` does not bound how large a value is.** `.Select(a => (a, a))` fifteen times (330 characters)
  makes a value type of 128 KB, which a compiled lambda holds in its own frame, and running it ends the
  process on a 256 KiB stack (seventeen times on 1 MiB); one size below, the runtime refuses it with a
  `TypeLoadException`, and a wider chain takes over a minute to compile. The type nests only as deep as the
  chain is long, so no depth limit sees it. A text from a stranger that is run needs a bound on its length
  and a stack far larger than the one documented here, or should not be run.
- **A long run of `&&` or `||` overflows the runtime's compiler.** The run is left recursion, so it is no
  level, and the tree is as deep as the run is long. `LambdaExpression.Compile` — and so
  `ExpressionParser.Compile` — recurses over it with no check of the stack, and with dynamic code ends the
  process at about 1,800 operands (9 KB of text) on a 256 KiB stack and 8,000 (40 KB) on 1 MiB, whatever
  the limit is; this is the runtime's own limit, the same without `MaxDepth`. Bound the text's length, or
  compile on a thread with a stack large enough for it (16 MiB holds over 120,000 operands). Another
  refusal at compile time is catchable: a run of 100,000 `?.` links throws `InvalidProgramException`.
- **No timeout and no cancellation.** A parse runs until it accepts or refuses.
- **A FIX stream stops at the first thing that is not a message.** `ReadMessages` throws
  `FormatException` there: it does not look for the next `8=` and go on.

## What to do

- **Bound the length before the parse.** For text in memory, check its length; for a request body,
  its declared and actual size. That bounds the time and the memory of every grammar the generator
  did not warn about, and JSON's depth with it: a level takes a character at least.
- **Read a stream with `stream` and pass `maxBufferedInputLength`** where a single record could be arbitrarily
  long, or put a counting `TextReader` in front of the reader overload that refuses past a size.
- **Set `Limits.MaxExtraStacks`** — or `MaxExtraStacks` on `[Gram]` for a grammar of your own — on a
  recursive grammar that faces input it did not write, so a nest past what any real input holds fails
  rather than taking stacks for as long as there is memory. For the packages: `WebParsers.Limits`, set once
  at start-up, and the `SqlParserOptions.Limits` a SQL parser is made with.
- **Set `MaxDepth`** on a grammar of your own that faces such input, at what real input holds with room to
  spare, so that a nest past it fails in levels, before the stacks are taken; and on the expression language before it reads a stranger's text, once at start-up:
  `ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(128)`. That bounds the types the text
  makes too: at 128, what it makes compiles on a 256 KiB stack and runs on 1 MiB, the default of a thread
  on Windows; 64 runs on 256 KiB, and a larger stack takes a larger limit. That is about depth: the limit
  bounds neither the size of a value nor a run of `&&`, which the bullets above say.
- **Give a recursive walk of your own the same check.** Where code of yours recurses over what a
  grammar read — an action that walks its operands, a printer or a visitor over the result — ask
  `RuntimeHelpers.TryEnsureSufficientExecutionStack()` at every level and, where it says no, go on
  on a thread of your own with a larger stack and wait for it, or refuse the input. Without that, the
  depth the parser accepts on extra stacks is a depth your walk overflows on — and with `MaxDepth` set too,
  since a run of a left-recursive operator builds a tree as deep as it is long. Do not call
  `Expression.ToString()`, or compile, a tree from a stranger's text without a bound on the text's length.
- **Treat every `GRAM4051`, `GRAM4052`, `GRAM4016`, `GRAM4054`, `GRAM5022` and `GRAM5023`** in a grammar that reads untrusted
  text as a defect to fix, not a warning to silence.
- **Keep business checks out of the parser.** What it accepts is what is *written* correctly; whether
  a date exists, a total adds up or an operation is allowed is the program's
  ([Feeds](feeds.md#what-the-parser-checks-and-what-it-leaves-to-you)).
- **Run a text that is code — `DotGram.ExpressionLanguage` — where it can do no harm**: a process of
  its own, with rights you are willing to lose.
