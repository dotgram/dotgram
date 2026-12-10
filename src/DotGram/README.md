<!--
  Agents: the skill for this package is SKILL.md, beside this file in the package
  directory — the notation, its seam with C#, and what the generator's diagnostics mean.
  Read it before writing a grammar. In a restored package that is
  ~/.nuget/packages/dotgram/<version>/SKILL.md.
-->

# .Gram

[![NuGet](https://img.shields.io/nuget/v/DotGram?logo=nuget)](https://www.nuget.org/packages/DotGram)
[![build](https://img.shields.io/github/actions/workflow/status/dotgram/dotgram/build.yml?branch=main&label=build)](https://github.com/dotgram/dotgram/actions/workflows/build.yml)
[![.NET Standard 2.0](https://img.shields.io/badge/.NET%20Standard-2.0-512BD4?logo=dotnet)](https://github.com/dotgram/dotgram#compatibility)
[![Roslyn 4.14+](https://img.shields.io/badge/Roslyn-4.14%2B-512BD4)](https://github.com/dotgram/dotgram#compatibility)
[![Runtime dependencies: none](https://img.shields.io/badge/runtime%20dependencies-none-brightgreen)](https://github.com/dotgram/dotgram#no-runtime-parser-library)
[![License: MIT](https://img.shields.io/github/license/dotgram/dotgram)](https://github.com/dotgram/dotgram/blob/main/LICENSE)

.Gram is a source generator that compiles grammars into strongly typed C# parsers, from
single-character rules and hand-written feeds to the SQL standard.

The grammar is known at compile time. The generated parser is ordinary C# in your own
assembly — there is no parser engine, grammar graph, or runtime library to interpret, and
nothing to deploy beside your application.

A grammar is read in one of two modes. **Character-level** parsing has no separate tokenizer: rules match characters directly, and bytes are the same mode over bytes. **Lexical** parsing (`Lexical = true`) cuts the grammar in two: a lexer makes tokens and the syntax above it reads them. The input is chosen at the call site, and the generator offers an overload only where it provably works.

| Input | Types | Character-level | Lexical |
| ----- | ----- | --------------- | ------- |
| **Text in memory** | `string` (whole or a slice by start and length) | regex-like matching and search, configs, expressions, formats, queries | SQL and languages with keywords and trivia |
| **Text stream** | `TextReader` | feed and log files, sockets — read through a window that holds what the parse cannot yet let go of, about a record in a well-formed feed: memory follows the longest record, not the size of the file | — memory only |
| **Bytes** | `byte[]`, `ReadOnlyMemory<byte>`, `Stream` | byte formats with a fixed layout or delimiters, FIX on the wire with its binary data fields, byte feeds of any size | — memory only |
| **Segments** | `IEnumerable<string>`, `IReadOnlyList<string>`, `TextReader` (as lines) | feed files line by line, CSV, argv; a reader over a file or socket is read a line at a time, each line end a segment boundary | — |

## Getting started

```xml
<PackageReference Include="DotGram" Version="0.3.0"
                  PrivateAssets="all" ExcludeAssets="runtime" />
```

The generator runs in the C# compiler of .NET SDK 9.0.300 or newer (Roslyn 4.14; Visual Studio 17.14).
The project may still target `net8.0` or older, but an SDK 8 build skips the generator with warning
CS9057 and generates no parser, so the code that calls it does not compile.

A grammar lives in the `[Gram]` attribute of the class the parser is generated into, or in
a `.gram` file listed as `<AdditionalFiles Include="Name.gram" />`. An inline grammar is a
raw string literal, so it needs C# 11; a `.gram` file needs C# 8, which `netstandard2.0` and
`net472` do not default to (Compatibility, below).

*The API is not stable yet: we are still shaping it, and any 0.x release may contain breaking changes. They are listed under BREAKING in the release notes. Compatibility is promised from 1.0.*

*A grammar that does not say `stream` still gets reader forms in 0.4.0; they are removed in 0.5.0. From then a grammar is read from a reader only through `stream`, and lazily only through `yield`.*

## Generation summary in Build Output

Enable a per-parser build message in the consuming project:

```xml
<PropertyGroup>
  <DotGramReportGeneration>summary</DotGramReportGeneration>
</PropertyGroup>
```

Or run `dotnet build -p:DotGramReportGeneration=summary`. The NuGet package imports
its MSBuild target automatically; direct analyzer references need to import
`build/DotGram.targets` from the source project.

The property takes three values. `none` is the default and says nothing at all.
`summary` prints one line per parser, at an importance a minimal build shows: the host
(and named variant), the normalized rule count, the generated C# size in UTF-8 bytes,
and the generation time — or `cached`, where the compiler server had compiled the same input
in an earlier build and the parser was taken from there (`DotGramNoCache=true` turns that off; see
[the notation](https://github.com/dotgram/dotgram/blob/main/docs/syntax.md#dotgramnocache)).
`full` prints, beside each of those, the actual lexical/character mode, the requested
strategy options and the carrier of every machine in the grammar — at an importance `-v:normal` and above show, so a quiet build stays
quiet whichever is set. `true` and `false` are also accepted, as `full` and `none`. Any other value is read as `none` and reported once, as warning GRAM0013.

Rule counts include normalized specializations and library rules. Individual
publications may fall back from the requested options; their existing diagnostics remain
authoritative.

Time measures grammar compilation and emission, excluding C# compilation, host
discovery and symbol queries. A cached generator result retains its original timing.
A build that skips compilation prints no summary. Design-time builds do not report.

Anything above `none` enables compiler-generated files on disk and adds a comment-only
report file; `full` also costs the analysis that decides the carriers, which is worked
out for the report and for nothing else. Keep the default for reproducible artifacts.
No value changes parser behavior or turns messages into warnings.

## Large grammars and build time

A project either references the `DotGram` package and generates in its build, or has its parsers
generated by `DotGram.Cli` and committed — never both: the build would generate the same types again
(CS0102/CS0111 on every member).

A grammar of hundreds of rules takes seconds to generate, and a cold build or a CI run pays that every
time. Keep a large grammar in a project of its own first, so that only the projects that change it pay.
When that is not enough, the same generator can run outside the build:

```shell
dotnet new tool-manifest
dotnet tool install DotGram.Cli
dotnet dotgram generate src/Grammars/Grammars.csproj -o src/Grammars/Generated
```

The project then compiles the files in `Generated/` like any other C# and drops its `DotGram` reference.
A single grammar needs no project: `dotnet dotgram generate calc.gram -o out --namespace Demo --option Lexical=true`
writes the host class from the options, the `[Gram]` properties being `--option Name=value`.
In a cold build of DotGram.Sql, generating its three grammars is a large part of the compiler's time; with the files committed, the build compiles them and skips the generation.

**What it promises.** `generate` writes the files DotGram would generate in `dotnet build` of the project
(configuration Release unless `--configuration` says otherwise), byte for byte, in the encoding the compiler
writes them (UTF-8 with a byte order mark), with the tool's DotGram, for a restored project, built with the
same SDK, whose own targets do not change the compiler's inputs outside the IDE's design-time pass. A
difference on a project inside that condition, which every ordinary SDK-style project is, is a defect in
the tool: report it. Two differences are by design: `#line` paths are relative to the output folder
(`--line-paths absolute` gives the build's text), and the generation report files
(`DotGramReportGeneration`) are not written. The `EmbeddedAttribute` definition is the compiler's text and
may differ in line endings from your SDK's. The diagnostics of DotGram itself are shown at the severities the
build gives them, and an error among them stops the run.

**What it does not do.** It does not compile your project and does not tell you whether it builds: errors in
grammar actions, in the generated parser or anywhere else in the project show when your build compiles the
files. It reports the errors in your own sources that it sees, at the compiler's default severities, and does
not check the project as a whole. It runs what an IDE runs when it opens the project — MSBuild's `Compile`
target with the compiler skipped, as a design-time build — so a custom target that does not skip
design-time builds runs too, and one that follows the compiler finds no new assembly. It does not restore:
after changing package references, run `dotnet restore` first. When this is not good enough, build with
`EmitCompilerGeneratedFiles=true` and copy the generated files.
It reads a project with .NET SDK 8.0.100 or newer, and generates only where that SDK's compiler
can run DotGram (SDK 9.0.300 or newer for this version); a `.gram` input needs no SDK compiler.

**Keeping it current.** Nothing in the build notices that a grammar changed: run the command again after
editing a grammar, or a type it builds. Keep the arguments in a response file (`dotnet dotgram generate
@grammars.rsp`) so that every run uses the same ones, and check in CI that the committed files are current:
run the command, then fail if `git status --porcelain -- src/Grammars/Generated` prints anything. A
`src/Grammars/Generated/** -text` line in the repository's `.gitattributes` keeps the files as the generator
writes them: the folder's path from the root, since a bare `Generated/**` matches only a folder beside the
`.gitattributes` (the tool prints the line for its folder). It prints
the GRAM diagnostics; the editor does not show them for a project that no longer references the package, so
write the grammar with the package and move to the tool when it is done.

`dotnet dotgram --help` lists every option and exit code, and `dotnet dotgram --skill` prints the guide for
coding agents. The reference is [`docs/cli.md`](https://github.com/dotgram/dotgram/blob/main/docs/cli.md).

## One grammar, three parsers

A grammar does not have to describe only one parser. The arithmetic below is written once
and published three times: over `int`, over `decimal`, and as a tree.

```csharp
using System;

using DotGram;

[Gram("""
	@using System.Globalization;

	trivia = { Std.Spacing? }

	Value : @int = d: Std.Digits => @(int.Parse(d))
	Point        = { Std.Digits ~ ('.' ~ Std.Digits)? }

	Expr : Value = left: Expr & '+' & right: Expr  << 1 => @(left + right)
	             | left: Expr & '-' & right: Expr  << 1 => @(left - right)
	             | left: Expr & '*' & right: Expr  << 2 => @(left * right)
	             | left: Expr & '/' & right: Expr  << 2 => @(left / right)
	             | left: Expr & '^' & right: Expr  >> 3 => @(Raise(left, right))
	             | '-' & operand: Expr             >> 3 => @(-operand)
	             | '(' & inner: Expr & ')'              => @(inner)
	             | value: Value                         => @(value)

	Whole : Value = { e: Expr } => @(e)

	IntNumber     : @int     = d: Std.Digits => @(int.Parse(d))
	DecimalNumber : @decimal = d: Point      => @(decimal.Parse(d, CultureInfo.InvariantCulture))
	NodeNumber    : @Node    = d: Point      => @(new Node.Number(decimal.Parse(d, CultureInfo.InvariantCulture)))

	parse Whole with (Value = IntNumber)     as EvaluateInt
	parse Whole with (Value = DecimalNumber) as EvaluateDecimal
	parse Whole with (Value = NodeNumber)    as BuildTree
	""")]
public static partial class Calculator
{
	/// <summary>The tree the third parser builds, and the operators that build it.</summary>
	public abstract record Node
	{
		public sealed record Number(decimal Of)                     : Node;
		public sealed record Binary(char Op, Node Left, Node Right) : Node;
		public sealed record Negate(Node Of)                        : Node;

		public static Node operator +(Node left, Node right) => new Binary('+', left, right);
		public static Node operator -(Node left, Node right) => new Binary('-', left, right);
		public static Node operator *(Node left, Node right) => new Binary('*', left, right);
		public static Node operator /(Node left, Node right) => new Binary('/', left, right);
		public static Node operator -(Node of)               => new Negate(of);
	}

	static int     Raise(int     left, int     right) => (int)Math.Pow(left, right);
	static decimal Raise(decimal left, decimal right) => (decimal)Math.Pow((double)left, (double)right);
	static Node    Raise(Node    left, Node    right) => new Node.Binary('^', left, right);
}
```

Three parsers come out of it:

```csharp
int     half    = Calculator.EvaluateInt("7 / 2");      // 3
decimal exact   = Calculator.EvaluateDecimal("7 / 2");  // 3.5
int     tower   = Calculator.EvaluateInt("2 ^ 3 ^ 2");  // 512, since `^` groups to the right
int     negated = Calculator.EvaluateInt("-2 ^ 2");     // -4, since a prefix is where an expression starts

var refused = Calculator.TryEvaluateInt("1.5");         // no match: `Value` is `IntNumber` there

var tree = Calculator.BuildTree("1 - 2 - 3");
// case Binary(-, Binary(-, Number(1), Number(2)), Number(3)) :
```

The whole arithmetic is one rule. `<< n` reads the operand on its right one strength
tighter, so the operator groups to the left; `>> n` reads it at `n`, so it groups to the
right. What separates the three parsers is the publication:

```text
parse Whole with (Value = IntNumber)     as EvaluateInt
parse Whole with (Value = DecimalNumber) as EvaluateDecimal
parse Whole with (Value = NodeNumber)    as BuildTree
```

`with` substitutes a rule through the grammar reachable from that publication, and the
result type follows it: `Expr : Value` means "the type produced by `Value`". The actions
do not change either — `left + right` is C#, and over `Node` it is the operator declared
beside the grammar, which builds a node instead of adding anything.

`Whole` is `Expr` in braces: the first reading of an expression is the only one that can be
the whole text, and committing to it lets a text with something left over, `1 + 2 )`, be
refused in time linear in its length.

## Named captures become the result

```csharp
using DotGram;

[Gram("""
	Feed    = header: Header & rows: Row* & trailer: Trailer & eof

	Header  = "H" & '|' & date: Date & eol
	Row     = "R" & '|' & symbol: Text & '|' & quantity: Digit+ & eol
	Trailer = "T" & '|' & count: Digit+ & eol
	Date    = year: Digit{4} & '-' & month: Digit{2} & '-' & day: Digit{2}

	Text  = [^ '|' | '\r' | '\n']+
	Digit = ['0'..'9']

	parse Feed
	find Row as AllRows
	""")]
public static partial class FeedParser;
```

The parser returns that structure directly:

```csharp
var text = """
	H|2026-09-20
	R|ABC|100
	T|1

	""";

var feed = FeedParser.ParseFeed(text);

var year   = feed.Header.Date.Year;   // 2026
var symbol = feed.Rows[0].Symbol;     // ABC
var count  = feed.Trailer.Count;      // 1

foreach (var row in FeedParser.AllRows(text))
	Console.WriteLine(row.Value.Symbol);
```

There is no generic parse tree and no visitor required to turn it into application data.
Captures can also be matched straight to a constructor or to the `required` properties of
a type you already have, in which case the grammar contains no construction code at all.

## C# where a grammar cannot go

`@` is the boundary. A rule declares its result as a C# type and builds it with an action;
a guard asks a C# question in the middle of a parse:

```csharp
using DotGram;

[Gram("""
	Name = ['a'..'z' | 'A'..'Z']+

	Tag
		= '<' & open: Name & '>'
		& "</" & close: Name & '>'
		& when @(open == close)

	parse Tag
	""")]
public static partial class Tags;
```

The same boundary calls predicates, external recognizers and constructors.

## Versions of one language

A language changes between releases. SQL Server took the `*=` outer join out after 2000 and
put `IS DISTINCT FROM` in with 2022. A grammar says that once, and each version is a parser
generated from it:

```csharp
using DotGram;

[Gram("""
	trivia       = { ' '* }
	wordboundary = ['a'..'z']

	Version = "2000" | "2008" | "2022"

	Name = { ['a'..'z']+ }

	Test : @string
		= l: Name & "*=" & r: Name & when Version is "2000"
			=> @($"{l} left-joined to {r}")
		| l: Name & "is" & "distinct" & "from" & r: Name & when Version is "2022"
			=> @($"{l} differs from {r}")
		| l: Name & "=" & r: Name
			=> @($"{l} equals {r}")

	parse Test with (Version = "2000") as ParseOld
	parse Test with (Version = "2022") as ParseNew
	parse Test as ParseAny
	""")]
public static partial class SqlDialect;
```

```csharp
var joined  = SqlDialect.ParseOld("a *= b");                // a left-joined to b
var refused = SqlDialect.TryParseNew("a *= b");             // IsSuccess is false
var differs = SqlDialect.ParseAny("a is distinct from b");  // a differs from b
```

`when Version is "2000"` is decided when the parser is generated, not while it runs:
`with (Version = "2000")` substitutes the rule for that one publication, and an alternative
whose condition is false is not in that parser at all. `ParseAny` names no version, so it
keeps every one and reads them all.

## What .Gram supports

* literals, element sets, ranges and Unicode categories;
* sequence, ordered choice, `?`, `*`, `+` and bounded repetition;
* lookahead and atomic groups;
* named captures and generated result types;
* back-references — `$q: X` binds the text `X` matched, `$q` matches it again, and
  `X{#q}` repeats by its length — for raw strings, heredocs, Lua long brackets and the
  like, over a string, a span, a `TextReader` or a stream, and in an atomic terminal the
  lexer begins;
* existing C# result types, filled by constructor or by `required` properties;
* semantic actions, guards, external C# predicates and recognizers;
* parameterized rules, rule rebinding and parser specialization;
* conditions about the grammar — `when Version is "2022"` — decided when a parser is
  generated, which is how one grammar is several versions of a language;
* left recursion — direct, and indirect through rules that only forward — with
  binding powers for expression grammars;
* diagnostics that name the shapes which make a refused input cost more than its
  length — a repetition that reads a text two ways, recursion on both sides of an
  operator — each with the rewrite;
* grammar namespaces, and grammar libraries that cross a project reference;
* a lexical split: the same notation read over tokens instead of characters;
* `Parse`, `TryParse` — a match, or `bool` with the value in an `out` — and `Find`;
  describing a refusal can cost reading the refused input a second time, which the `out`
  form never does;
* streaming from a `TextReader`, and recovery inside repetitions.

## No runtime parser library

Everything a generated parser needs is emitted into the consuming assembly as internal C#.
There is no runtime assembly to deploy, and no generator/runtime version pair that can
drift apart.

## Why an input was refused

A trace build of a grammar — `<DotGramTrace>true</DotGramTrace>` for every grammar of a project,
or `Trace = true` on one `[Gram]` or `[GramParserVariant]` — reports what its parser reads to a sink, and
carries three ready-made ones in the generated class:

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

`GramWhy` prints the match's own message and, under it, the rules that were open where the input
was followed furthest, each with what it wanted there. `GramTraceLog` writes every rule entered and
left to a `TextWriter`, and `GramProfile` counts and times each rule. The parser answers what it
answers untraced, and without the option nothing of this is generated. A subclass of `GramTrace`
receives the same events; see
[the notation](https://github.com/dotgram/dotgram/blob/main/docs/syntax.md#69-tracing-a-grammar).

## Threads

A generated parser's static methods may be called from any number of threads at once,
and a parse reached from inside another's action or guard is safe the same way. What one
call needs while it runs is kept per thread and handed back when the call returns; a
nested call takes a spare of its own rather than contending with the call that reached it.
What is shared between threads is only what the grammar never changes once generated. A
thread whose one large parse needed an oversized buffer is not charged for it forever: the
buffer is let go once a few calls in a row stop needing it that size.

None of this reaches your own C#. A `=>`, a `when`, a recovery hook or an external
recognizer that keeps state of its own — a static field, a cache — is your code, and
making it safe under concurrency is your job there the same as anywhere else you write
it: see [§7.7](https://github.com/dotgram/dotgram/blob/main/docs/syntax.md#77-what-a-parse-works-out-and-the-api-has-nowhere-to-keep)
on why a `when` should not simply write one.

A parse from memory deep enough to run low on stack does not fail: it is carried onto a
fresh thread with room of its own and continues there, deeper still if that is not
enough, while the thread that made the call waits (the class's `Limits.MaxExtraStacks`, which starts as
the attribute's `MaxExtraStacks`, bounds how many). This is a hand-off, not concurrency, but an action, guard or external recognizer
reached past that point is not running on the thread the call came in on: code that
depends on which thread it runs on cannot assume it stays the one that started the parse.
A reader over a `TextReader` or a `Stream` does not do this, and keeps none of the pool
above either: each call leases its buffer from .NET's shared array pool and gives it back
when the call ends.

## Compatibility

The generated parser is C# 8 and targets whatever the project around it targets.
`netstandard2.0`, `net472` and `net8.0` all compile it.

* A grammar written inside `[Gram]` is a raw string literal, which is C# 11. On
  `netstandard2.0` and `net472` the default is C# 7.3, so `<LangVersion>` has to be set.
  A grammar in a `.gram` file still needs C# 8: below it the build reports GRAM0010
  and generates no parser.
* `netstandard2.0` and `net472` need `System.Memory`, for the `ReadOnlySpan<char>` the
  generated methods take.
* A `record` on `netstandard2.0` or `net472` needs `System.Runtime.CompilerServices.IsExternalInit`, a type
  those frameworks lack (CS0518). Declare it once in the project:
  `namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }`.

The generator is a Roslyn analyzer built against `Microsoft.CodeAnalysis` 4.14 and needs a
compiler at least that new.

## Documentation

Everything else is at [github.com/dotgram/dotgram](https://github.com/dotgram/dotgram):
the [notation in full](https://github.com/dotgram/dotgram/blob/main/docs/syntax.md), the
[diagnostics](https://github.com/dotgram/dotgram/blob/main/docs/diagnostics.md),
[whole parsers to copy](https://github.com/dotgram/dotgram/tree/main/examples/DotGram.Examples),
and the [benchmarks](https://github.com/dotgram/dotgram/tree/main/benchmarks).

[`DotGram.Web`](https://github.com/dotgram/dotgram/tree/main/src/DotGram.Web) is a
package of its own — RFC 3986 URIs, RFC 5646 language tags, RFC 6570 URI templates,
RFC 9651 structured field values and the rest of the formats of the web —
[`DotGram.Sql`](https://github.com/dotgram/dotgram/tree/main/src/DotGram.Sql) another —
Microsoft's T-SQL, SQL-92 and ISO SQL:2023, three grammars that build one tree of
records —
[`DotGram.ExpressionLanguage`](https://github.com/dotgram/dotgram/tree/main/src/DotGram.ExpressionLanguage)
a third — a C#-style expression language that builds `System.Linq.Expressions` trees —
[`DotGram.Finance`](https://github.com/dotgram/dotgram/tree/main/src/DotGram.Finance) a
fourth: FIX 4.2, 4.4 and 5.0 SP2 tag-value messages — and
[`DotGram.QueryLanguage`](https://github.com/dotgram/dotgram/tree/main/src/DotGram.QueryLanguage)
a fifth, not yet published: a query language for untrusted text, translated into the `IQueryable`
a host's LINQ provider runs. Two of them
hold the largest grammars there are to read —
[T-SQL](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/TransactSql/TransactSql.gram) in over 1,000
rules, and the
[expression language](https://github.com/dotgram/dotgram/blob/main/src/DotGram.ExpressionLanguage/ExpressionParser.cs) in
over 80. Each of the five ships its own `README.md` and `SKILL.md`, which say what its
parsers publish and what is easy to get wrong.

[MIT](https://github.com/dotgram/dotgram/blob/main/LICENSE). The code the generator writes into
your compilation may be used under terms of your choice, without carrying the notice: the grant is
in [`licenses/LICENSE-GENERATED-CODE`](https://github.com/dotgram/dotgram/blob/main/licenses/LICENSE-GENERATED-CODE),
and the same file is in this package.
