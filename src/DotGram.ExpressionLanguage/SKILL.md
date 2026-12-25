---
name: dotgram-expression-language
description: Turn C#-style lambda text into System.Linq.Expressions trees or compiled delegates at run time with DotGram.ExpressionLanguage — ExpressionParser.Compile, Parse and TryParse. Use when a project references the DotGram.ExpressionLanguage package, or when asked to evaluate user-written formulas, rules or small code blocks as .NET delegates or expression trees. Not a C# compiler — one lambda per text, no classes, methods, async or query syntax — and not a sandbox.
---

# DotGram.ExpressionLanguage

Reads one lambda written in C#'s syntax — its operators at C#'s precedence, its literals,
locals, blocks and statements — and builds the `System.Linq.Expressions` tree it means, or
compiles that tree to a delegate. Everything is `ExpressionParser`, in the
`DotGram.ExpressionLanguage` namespace. There is no runtime to deploy and nothing to
configure.

The [README][readme] beside this file is the reference, and the comment at the top of
[`ExpressionParser.cs`][source] lists every place the language is not C#, with the reason
for each. This is the order to decide things in, and the mistakes that are easy to make.

[readme]: https://github.com/dotgram/dotgram/tree/main/src/DotGram.ExpressionLanguage
[source]: https://github.com/dotgram/dotgram/blob/main/src/DotGram.ExpressionLanguage/ExpressionParser.cs

## Choose the entry point

```csharp
using System;
using System.Linq.Expressions;

using DotGram.ExpressionLanguage;

// A delegate of your own type: the usual case.
var price = ExpressionParser.Compile<Func<decimal, int, decimal>>(
    "(decimal unit, int count) => unit * count * (count > 10 ? 0.9m : 1m)");

// The tree, to inspect, rewrite or hand to something that takes one.
LambdaExpression tree = ExpressionParser.Parse("(double x) => x / 2.0");

// An answer instead of an exception, for text somebody typed.
var match = ExpressionParser.TryParse("(string s) => s - 1");

if (!match.IsSuccess)
    Console.WriteLine($"{match.Position}: {match.Error}");
```

- **`Compile<TDelegate>`** checks the text's parameters against the delegate's and converts
  what the body is worth to what the delegate returns, as C# converts a lambda's body:
  `(int x) => x` compiles as a `Func<int, long>` too. A mismatch is
  `Expression.Lambda`'s `ArgumentException`.
- **`Parse`** throws `FormatException` for text that is not this language or names what is
  not there, `InvalidOperationException` for text that is and means nothing (an operator its
  operands do not have, no overload that fits), `ArgumentException` where the API calls it an
  argument, and `OverflowException` for an integer no integral type holds.
- **`TryParse`** answers for all of those. `Error` says why and `Position` where; where the
  text was read and the tree could not be built, `Position` is 0.

## Say who is calling

Every entry point has a form that takes a `ResolutionScope`, and one that takes an `Assembly`
and means `ResolutionScope.Around(it)`. The one that takes neither asks the stack which assembly
called it — a stack crawl of a few hundred nanoseconds, often more than a short parse — and that assembly
decides what the text may name: public types, and its own internal types and members.

```csharp
static readonly Assembly Caller = typeof(Rules).Assembly;

var rule = ExpressionParser.Compile<Func<Order, bool>>(
    """
    using Warehouse.Orders;

    (Order o) => o.Quantity > 10
    """,
    Caller);
```

The text names the namespace of anything outside the five default imports
(**Names**, below) — the assembly says what may be named, and the text says what is.

Pass it explicitly whenever texts are parsed in a loop, and always when the call is wrapped
in a helper that lives in another assembly: the helper's assembly is the one the stack finds.
Under Native AOT pass it always: there the stack cannot be asked, and the forms that take
neither throw. What else Native AOT and trimming cost is in the README's "Native AOT and
trimming".

## Names

- **Five namespaces are there already**, the set a new project gets: `System`,
  `System.Collections.Generic`, `System.Linq`, `System.Text` and `System.Threading.Tasks`.
  Anything else is written whole (`Warehouse.Orders.Order.Make()`) or brought in by a `using`
  at the top of the text, before the lambda. A text's `using`s are its own; the next text
  starts with the five again and nothing more.
- They are PEERS of a written `using`, as a global using is in C#: a name a default and a
  written one both give is ambiguous where it is used, and which of the two the text wrote
  changes nothing. `ResolutionScope.DefaultImports` is the set, and
  `ResolutionScope.WithoutDefaultImports()` a scope that leaves them out — a text read through
  that one writes its own `using`s or names types whole.
- A `using` names a namespace, or gives a name to one type or one namespace:
  `using L = System.Collections.Generic.List<int>;` and `using C = System.Collections.Generic;`.
  A closed generic may be named, an open one may not, as in C#.
- **An alias beats a name a `using` brings in**, silently, as in C#; it may not take a name the
  global namespace already has, and that is refused where the alias is WRITTEN rather than where
  the name is used. One name given two meanings is refused.
- `using static System.Math;` brings that type's static methods into reach as bare names
  (`Abs(-2)`) and its extension methods into the extension search. A name the text DECLARED wins
  over one a `using static` gives — a local delegate called as `f(x)` is called even where a
  static method of that name would fit, which is C#'s answer. Two `using static`s giving one
  method is an ambiguous CALL rather than an ambiguous name, as in C# (CS0121).
- It brings in the type's static members as bare names too (`(int)PI`), and its nested types
  (`using static System.Environment; SpecialFolder.System`). A name the text declared wins over a
  member it gives. A nested type it gives is a PEER of a type a `using` gives, so both giving one
  name is ambiguous where the name is used; and a name that is both a member it gives and a type
  in scope is ambiguous where a VALUE is wanted and is the type where a type is wanted — which
  is C#'s answer, and two different diagnostics there (CS0104 and CS0229).
- `static` is a keyword here, as it is in C#, so nothing may be named it.
- **A full name two referenced assemblies declare as two different types is ambiguous** where it
  is used, written whole or through a `using`, and the refusal names both assemblies — C#'s
  CS0433. Two versions of one assembly handed in side by side are two assemblies here too. One
  type that several assemblies answer for (a facade forwarding `System.Object`) is not
  ambiguous, and a type the calling assembly declares wins over a reference's, as the
  compilation's own does in C#; C# warns there (CS0436), this is silent.
- A `using` written twice is the same `using`, and nothing is said about it. C# warns there
  (CS0105); this language has no warnings channel, so it is silent — a deliberate difference.
- **A name the global namespace declares wins over one a `using` brings in**, as in C#: a
  text declares no namespace of its own, so the global one encloses it, and the `using`s
  are read only where the name means nothing there. Two `using`s that both supply it, with
  nothing global, is ambiguous and refused — again as in C#.
- **A scope says where names are looked for**, and the default is the calling assembly and what
  it references — what a compilation of that assembly would see. Nothing is found merely because
  the process has loaded it, so the same text answers the same whatever ran before it. Hand one in
  to widen or narrow that:

  ```csharp
  var here   = typeof(ExpressionParser).Assembly;
  var plugin = typeof(string).Assembly;

  var scope = ResolutionScope.Around(here);          // the default, written out
  var wider = ResolutionScope.Of(here, plugin);      // and that assembly too
  var outer = scope.WithoutInternals();              // as another assembly sees it

  var made = ExpressionParser.Compile<Func<int, int>>("(int x) => x * 2", wider);
  ```

  `Around` gives one scope per assembly and a scope is immutable, so keep yours rather than making
  one per reading: it is what every cache inside the parser is keyed by.
- **Internal types and members answer for the calling assembly only** — not for a referenced
  assembly's, `InternalsVisibleTo` or not. That is a grant one assembly makes to a named other at
  build time, and a reading cannot claim it.
- Keyword types (`int`, `string`, …) name their static members as C# does:
  `int.Parse(s)`, `string.Concat(a, b)`.

```csharp
var total = ExpressionParser.Compile<Func<int[], int>>(
    """
    using System.Linq;

    (int[] a) => a.Where(n => n > 1).Sum()
    """);
```

## What a text may say

- **One lambda.** Parameters say their types: `(int x, string s) => …`, or `() => …`. With
  `Compile<TDelegate>` they may be left out and taken from the delegate, as C# takes them
  from the type a lambda is converted to: `(tag, value) => …`, and `value => …` with no
  brackets. `Parse` is handed no delegate, so there they must be written.
- **The body** is an expression, or a block. A block is worth its last expression, and
  `return` leaves the whole lambda from however deep: `{ int sum = x + y; return sum * sum; }`.
- **Locals** say their type or use `var`: `int n = 0;`, `var half = x / 2;`.
- **Statements:** `if`/`else` (also as a value: `int n = if (c) 1 else 2;`), `while`, `do`,
  `for`, `foreach`, `switch` (a label is `case 1:`, `case 1 or 2:`, or several stacked),
  `try`/`catch`/`finally`, `throw`, `break`, `continue`. Loops are worth nothing.
- **`x switch { 1 or 2 => …, _ => … }`** as a value, where C# puts it in the precedence.
  A pattern is constants joined by `or`, or `_`; no other pattern, no `when`. The arms
  share one type as the branches of `?:` do, and where they share none the switch takes
  the type of the place it stands in — the delegate's return, an argument, a variable of a
  declared type — as C# does. Without `_`, an unmatched value throws.
- **Expressions:** members, calls, indexers, `new` with object, collection and array
  initializers (an indexer set among members, `new Dictionary<int, int> { [1] = 2 }`, and empty
  braces, `new List<int> { }`, as in C#), generic types, casts, `is`, `as`, `?.`, `??`, `?:`,
  `checked(…)` and `unchecked(…)`, `typeof(T)`, `default(T)`, `nameof(…)`.
- **`T?`:** the nullable value type `System.Nullable<T>`, read anywhere a type is — a cast, a
  declaration, a generic argument, `typeof`, `default`, `is`, `as`, an array element or the
  array itself (`int?[]`, `string[]?`, stacked any number of times, `string?[]?[]`) — as C#
  reads it, erasing the mark where it falls on a reference type the way C# erases it at run
  time. `is`, `as`, `typeof` and `new` refuse that erasure instead (CS8650/CS8651/CS8639/
  CS8628): `x as string?` is refused the way `x as string` is not. `is` and `as` are also the
  one place `?` is also the conditional operator, so there a bare `?` is read as nullable only
  where what follows it could not be the start of a new expression: `x is int ? 1 : 2` is
  `(x is int) ? 1 : 2`, not `x is (int?)` with nothing after it, exactly as C# reads it.
- **`x with { A = 1 }`:** a copy of a record or a struct with those members set, as in C#;
  `with` stays a name everywhere else.
- **Tuples:** `(a, b)`, of any number of elements and nested, which is a `ValueTuple` as it
  is in C#. Read back by position: `(a, b).Item1`.
- **Literals:** every number form (`0x`, `0b`, `_`, suffixes), strings and characters with
  C#'s escapes, verbatim, interpolated (`$"{x,5:D3}"`) and raw strings (`"""…"""`,
  `$$"""{{x}}"""`).
- **Lambdas inside:** `(int y) => y * 2` anywhere a value is wanted; `n => n * 2` with its
  types left out only where it is handed to a call, which gives it the types of the
  overload it chooses — LINQ's methods through `using System.Linq;` read as they do in C#.
- Conversions, operators and overload resolution follow C#'s rules: `x + 1.5` over an `int`
  is a `double`, and `Math.Sqrt(x)` finds the `double` overload.

## Where it is not C#

- A method is never called with its type arguments written (`M<int>(x)`); they are inferred
  or it is refused. No argument is passed by `ref`, `out` or name.
- A constant is folded only across a minus: `byte b = 1;` and `sbyte s = -1;` fit, and
  `byte b = 1 + 1;` is refused where C# would fold it.
- `++`, `--` and compound assignments write to a name or one member of a name, not to an
  element and not to a longer chain.
- `new` may leave its parentheses out before an initializer, as C# may: `new List<int> { 1, 2 }`
  and `new List<int>() { 1, 2 }` both read. `new T` with neither tail is refused. An array is
  `new int[3]`, `new int[] { 1, 2 }` or `new[] { 1, 2 }`, the last of its elements' best common
  type as in C# (`new[] { 1, 2L }` is a `long[]`). The type may be left out where the place
  says it, as in C#: `List<int> list = new();`, `Next = new() { … }`, `M(new(1))`, a `return`.
  So may a `?:` whose branches meet in no type (`Box b = c ? new() : null;`), and a cast or a
  `throw` says it too: `(Box)new()`, `throw new();`.
- An initializer that sets an indexer, `{ [1] = 2 }`, or has braces of a member's own,
  `Items = { 1 }` or `Inner = { N = 1 }`, is built as a block of assignments and `Add` calls
  rather than a `MemberInit`: the API has no binding for an indexer, and C# reads such a member
  again for each entry inside its braces where `MemberBind`/`ListBind` read it once. It runs as
  C# runs it; a visitor that looks for `MemberInit` finds statements there. Only `Name = value`
  entries keep the `MemberInit`.
- An indexer that returns a reference (`ref int this[int i]`) cannot be set in an initializer:
  an expression tree has no node that assigns through one. C# allows it.
- `default` needs its type: `default(int)`, never a bare `default`.
- `nameof` answers with the name as written and checks nothing.
- A tuple element cannot be named: write `(true, x)`, not `(Valid: true, Value: x)`. In C# a
  name is metadata beside the type and is erased from the value, and a compiled expression
  tree carries the type alone — so a name here could be read by nothing that runs.
- A lambda written INSIDE a text that says no types takes them from what it is put in: the
  parameter of a call, or a variable, an array element or an array of a delegate type
  (`Func<int, int> f = y => y * 2;`). Put in nothing that names a delegate type (an `object`, a
  `Delegate`, `var`), it is refused, as C# refuses it (CS8917). The outermost one is different:
  `Compile<TDelegate>` types it.
- An inner block may declare a name an outer one already has; the nearer one wins.

## Mistakes to avoid

1. Expecting a namespace beyond the five defaults (`System`, `System.Collections.Generic`,
   `System.Linq`, `System.Text`, `System.Threading.Tasks`) to be there. Write its `using` or the
   full name.
2. Parsing in a loop through the forms that ask the stack. Pass the `Assembly`.
3. Wrapping `Parse` in a shared helper library and wondering why the caller's internal types
   are not found. The helper is the caller; pass the assembly through.
4. Catching only `FormatException` around `Parse`. A text that reads and means nothing
   throws `InvalidOperationException` or `ArgumentException`; use `TryParse` for text you do
   not control.
5. Treating the text as sandboxed. It can call any public member of any type its scope
   reaches — file system, process, reflection. Parse only text you would run as code.
6. Reading a text from outside with no depth limit. A few hundred levels of nesting, or of a type
   the text makes (`default(int[][]…[])`, a tuple inside a tuple), can end the process with a stack
   overflow in the runtime's own code. Set the limit once, at start-up:
   `ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(128);` — past it, `Parse`,
   `TryParse` and `Compile` throw `InsufficientExecutionStackException`, which `TryParse` does not
   turn into a failed match. At 128 the types a text makes nest in a way that runs on a 1 MiB stack; take 64 on 256 KiB.
   The limit bounds nesting, not the tree or the size of a value: `x + x + … + x` is read under any
   limit and builds a tree as deep as it is long, and a long run of `&&` or `||` overflows the
   runtime's own `Compile` (about 1,800 operands on 256 KiB), so bound the text's length too before
   `Expression.ToString()`, `Compile` or a recursive walk of your own; `.Select(a => (a, a))` fifteen
   times makes a value that ends the process when it runs on 256 KiB.

## Cold start

- Cold start: the first parse in a process is mostly JIT (tens of milliseconds for the SQL parsers). If that matters,
  publish the application with `<PublishReadyToRun>true</PublishReadyToRun>`; it cuts the first call 3-5 times.
