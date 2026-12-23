# Project instructions

## Coding conventions

Read and follow [docs/internal/coding-conventions.md](docs/internal/coding-conventions.md) before
writing or editing code. It defines file formatting, C# style, naming and code
locality, including the distinction between handwritten and emitted code.
Keep the detailed rules there; this file covers project workflow and architecture.

## Profiling

How the generator is measured and profiled — the harness, the byte-for-byte check against a
baseline, dotnet-trace and dotnet-counters on Linux, dotTrace and dotMemory where Windows is — is
in `.claude/rules/profiling.md`. Read it before measuring anything rather than working it out again.
On this machine a build or test run started by hand is best run through `benchmarks/Aside.sh`, which
runs it on the other CCD beside a shared timing window and waits for an exclusive one; the window
procedure is D147 and `benchmarks/README.md`.

## Git

Commits go straight to `main`. No feature branches — this is a single-user
repository, and branching only adds a merge step.

## Repository layout

```text
docs/                 what a user reads, published as the site at dotgram.github.io/dotgram
	README.md             the index of the site's documents, and which of them is the specification
	docfx.json, toc.yml   the site: docfx, with the pages in the order of toc.yml (docs/internal/ is not in it)
	syntax.md             the language: notation and its bond with C#
	agents.md             writing grammars with a coding agent: where each SKILL.md is,
	                      and the loop of build, diagnostics and fixes
	tour.md               what a grammar can do, by example: the README's former long
	                      sections; its feeds run by FeedsPageTests
	feeds.md              a guide: feeds in pipes, CSV and fixed width, and one loaded into a
	                      database; every example run by FeedsPageTests
	cli.md                dotnet dotgram, the DotGram.Cli tool: every command, option and
	                      exit code
	compatibility.md      older target frameworks and C# versions, in full
	status.md             what this version does, held against that specification
	diagnostics.md        every message the generator reports, by identifier
	visual-studio.md      the extension, and the StringSyntax annotations
	ast.md                the tree the SQL parsers build, and where each node comes from
	carriers.md           every grammar's carrier and what holds it on the tape; written
	                      by --carriers, never edited
	internal/             for people working on the repository, not on the site
		README.md             what authority each of these carries, and when it is expected
		                      to be out of date. Read it before believing one
		implementation.md     engine plan
		coding-conventions.md the formatting, C# style and naming rules
		development.md        standing process: build, test, the snapshot baseline, measuring,
		                      and the Linux container
		coverage.md           how much of Microsoft's T-SQL reference the T-SQL grammar reads;
		                      written by --coverage, never edited
		next.md               the engineering diary, authoritative about nothing present
		design/               proposals and plans; no statement here is about the compiler
		handoffs/             continuation snapshots
src/
	DotGram/              the generator: one analyzer package, no runtime
		Grammar/          pure: a function of grammar text, no Roslyn
		Generation/       the Roslyn shell
		Language/         the editor-neutral analysis of a .gram document and of the C#
		                  around one — classification, symbols, diagnostics — that the
		                  editors compile; the generator compiles only its five Roslyn
		                  seams. What may go where: Language/README.md
		Targets/          the runtimes the generator is to write beside a parser in another
		                  language: JavaScript/ (runtime.js and its .d.ts), C/ (dotgram.h and
		                  dotgram.c). No build writes them yet; tests/Targets/ holds their own
		                  tests, and tools/DotGram.Ir.Prototype reads its parsers through them
		Language.projitems the shared core's list of sources, Grammar/ and Language/,
		                  which every editor host imports
		README.md         the package's own front page, not the repository's: what to
		                  write once it is installed, and links back for the rest
		SKILL.md          how to write a grammar, for an agent. Ships in the package
		                  beside that README, which points at it in a comment nothing
		                  renders
	DotGram.Cli/          the generator as a .NET tool, dotnet dotgram: writes the parsers a
	                      build would generate, so that a project compiles them without
	                      referencing the package (docs/cli.md)
	DotGram.ExpressionLanguage/ the C#-style expression language, a package of its own:
	                      ExpressionParser, in the namespace the project is named for
	DotGram.QueryLanguage/ the query language for untrusted text, a package of its own, not yet
	                      published: QueryModelBuilder declares what may be queried, QueryModel turns a
	                      text into the host's IQueryable. README.md and skills/ ship in the
	                      package (docs/query-language.md)
	DotGram.Finance/      FIX, a package of its own: the wire read into typed fields and the
	                      messages built over them, one door (FixParser) and the checks per
	                      version. README.md and SKILL.md ship on NuGet
		Fix/              what every version of FIX shares, in DotGram.Finance.Fix: the
		                  fields, FixTag, FixConvert, FixDictionary, the context every version's
		                  derives from; generate.cs and Templates/, which write every version
			Fix42/, Fix44/, Fix50/  each version's own, in DotGram.Finance.Fix.Fix42 and so on:
			              FixParser, the messages, the checks, its context. Generated from the
			              FIX repository, not edited by hand
	DotGram.Sql/          SQL, a package of its own, with room for other databases: the one
	                      tree the SQL grammars meet in, its writer and walker, and SqlParser,
	                      the one public door to the parsers, in the DotGram.Sql namespace, and
	                      a directory and namespace per dialect; the parser classes are internal
		Ast/              the one tree every SQL parser builds, in DotGram.Sql.Ast: its records
		                  (SqlAst*.cs); the writers that print it back are beside SqlWalker, in
		                  DotGram.Sql
		Standard/         ISO SQL: SqlStandardParser (SQL:2023) and Sql92Parser (SQL-92), internal;
		                  Specification/ holds the ISO BNF
		TransactSql/      T-SQL, TransactSqlParser (internal); Specification/ holds Microsoft's
		                  published syntax. Each dialect is its own grammar, meeting the
		                  others only in the tree (docs/internal/design/sql-parsers.md)
	DotGram.Markdown/     CommonMark, not a package and all internal: two grammars, the blocks of a
	                      text (MarkdownBlocks.gram) and the inlines of a paragraph or heading
	                      (MarkdownInlines.gram), the emphasis pass and the HTML renderer over a
	                      tree whose every node has its span in the original text
	DotGram.Grammar.Guard/ Grammar/ compiled alone, with no Roslyn in reach; referenced
	                      by nothing: building it is the assertion
	DotGram.Grammar.Front.Guard/ Grammar/ compiled without Grammar/Emit/ and Grammar/CSharp/:
	                      the stages that read a grammar, with no target language in reach.
	                      The same kind of guard
	DotGram.Language.Guard/ Grammar/ and Language/ compiled with Roslyn's Workspaces and
	                      nothing else: no generator shell, no editor. The same kind of guard
	DotGram.VisualStudio/ the Visual Studio extension: .Gram language support in the
	                      editor, over DotGram/Language (docs/visual-studio.md)
	DotGram.Web/          the formats of the web, a package of its own, in the DotGram.Web
	                      namespace. A file and an internal grammar class per specification
	                      (Rfc3339 … Rfc9651); what is public is the values, each with its own
	                      Parse and TryParse (JsonValue.Parse, MediaType.Parse, …). README.md
	                      ships on NuGet. Written against whole specifications, not as
	                      teaching material — and, being an ordinary project the generator
	                      runs over, it is where a real symbol resolver is exercised
	Shared/               sources compiled into several packages rather than copied:
	                      MaybeNullWhenAttribute.cs, for netstandard2.0 (Directory.Build.targets)
examples/
	DotGram.Examples/     whole parsers meant to be copied: a grammar, the class it
	                      attaches to, and the code written against it. No test
	                      framework and no scaffolding — DotGram.Tests runs them.
	                      Grouped by what they read: Formats/, Feeds/, Expressions/,
	                      Languages/, each its own namespace under DotGram.Examples
	DotGram.FeedLoad/     a trading feed generated at size and bulk-loaded into SQLite with
	                      linq2db, from NuGet. Run on its own (docs/feeds.md); tests/DotGram.FeedLoad.Tests
	                      runs it as a test
tests/
	DotGram.Tests/        three levels: direct calls, in-memory generator driver,
	                      and the generator attached as an analyzer
	  Calculators/        one language spelled several ways, held against itself: the
	                      spellings an example would only repeat
	DotGram.Tests.Slow/   what is paid for on request and in CI rather than on every run
	                      of DotGram.Tests (D12): the whole refusal record, of which
	                      DotGram.Tests holds a sample, the memory bounds of streaming,
	                      GRAM5003's parts at every size, and a nine-hundred-rule split
	DotGram.Sql.Tests/    the SQL parsers held to what SQL Server answers, and the tree, its
	                      writer and walker
	DotGram.Sql.Productions/ SQL:2023's productions one by one, which the shipped parser does
	                      not publish: a fixture the tests and the stand read
	DotGram.Cli.Tests/    the tool held to what a build of the same project writes
	DotGram.Handwritten/  the hand-written parsers the tests and the stand hold the generated
	                      ones against. Not shipped: it is a fixture, and nothing a user copies
	DotGram.Finance.Tests/ the FIX package: fields, messages, the streaming forms, and the
	                      hand-written parser beside the generated one
	DotGram.Finance.Fix44/ the FIX 4.4 grammar and its generated parser, the oracle the
	                      package is held against. Not shipped: it is a fixture
	DotGram.Finance.Fix44.Tests/ the comparisons against that oracle, kept out of
	                      Finance.Tests so that the ordinary tests build in seconds (D12)
	DotGram.Markdown.Tests/ the Markdown parser held to the CommonMark specification's examples,
	                      read out of tests/Corpus/CommonMark when the tests run: status.txt says
	                      which pass and what the others wait for; spans; cost at scale
	DotGram.Examples.Tape/ the Calculator and Filter examples compiled again with a tape
	                      reading of each, ExampleCarrierTests' fixture, under the same alias
	DotGram.ExpressionLanguage.Tape/ the sources of DotGram.ExpressionLanguage compiled
	                      again with its tape reading, ExpressionParser.Tape, which
	                      the package does not carry. Not shipped: it is a fixture, read by
	                      DotGram.Tests and the stand under an extern alias
	DotGram.Determinism.Tests/ the generator run on .NET 8, held to the snapshots .NET 10
	                      wrote: what it writes must not depend on the runtime it is on
	DotGram.Compatibility/ the generated code built for netstandard2.0, net472 and
	                      net8.0 at the C# 8 floor. Building it is the assertion
	DotGram.Traced/       the sources of DotGram.Sql, DotGram.ExpressionLanguage and
	                      DotGram.Web compiled again as one trace build (DotGramTrace)
	DotGram.Traced.Unfolded/ the same, its forwarding rules called as written
	                      (DOTGRAM_NO_COLLAPSE): the reference for the trace's frames
	DotGram.Trace.Tests/  the trace build held to the libraries over corpora of refused
	                      input: answers, explanations, frames, balance, memory, time
	DotGram.Trace.Deep/   one process for the memory a deep refusal is explained in
	DotGram.PackageSmoke/ the packed package asked what it promises, under the oldest
	                      Roslyn it supports. Not in the solution; CI runs it after packing
	DotGram.Finance.PackageSmoke/ the same for the FIX package, on both frameworks it
	                      ships for. Not in the solution; CI runs it after packing
	DotGram.Cli.PackageSmoke/, DotGram.Sql.PackageSmoke/, DotGram.Web.PackageSmoke/,
	DotGram.ExpressionLanguage.PackageSmoke/ the same for the other packages
	DotGram.Language.Tests/ the shared language core held to the generator, on any machine;
	                      compiles the core from Language.projitems and does not reference
	                      the generator
	DotGram.Language.Tests.Slow/ every grammar in the repository read by the editor: classified
	                      token for token, and with the compiler's diagnostics (D12)
	DotGram.VisualStudio.Tests/ what needs a type of the extension's; Windows only
	  Playground/         grammars to open in the experimental instance, each with the
	                      manual check beside it (docs/visual-studio.md)
	Snapshots/            a grammar and the file it must compile into, checked in so
	                      a change to code generation shows up as a diff
	Corpus/               somebody else's SQL: SqlScriptDOM's test corpus, copied byte for
	                      byte, that the SQL grammars are read against
benchmarks/
	DotGram.Benchmarks/   BenchmarkDotNet, run by hand and not by CI. Built by the
	                      solution so that it has to keep compiling
	DotGram.Finance.Benchmarks/ the same for FIX
	FirstCall/            what a first call costs: a fresh process reports its phases, the
	                      methods it compiled and their size (Fix/, Sql/)
	DotGram.CodeSize/     the generated assemblies of two checkouts weighed against each other
	Gate-Generation.ps1   the generator's own time on the grammars, held to a base built in
	                      the same run
	Aside.sh              runs a build or test beside the stand: on the other CCD while a
	                      shared window is open, after an exclusive one has closed
	README.md             the measuring stand: its rows, the paired form, the windows a
	                      timing run is taken in, and every mode
	results/              what a measurement answered, by date; kept, not maintained
.work/                    scratch, ignored by git
```

Nothing under `examples/` may reference a test framework or be written for one. An
example that needs a fixture to make sense is not an example; assertions about it
belong in `tests/DotGram.Tests/ExampleTests.cs`.

No runtime assembly ships, deliberately: everything a generated parser needs is
emitted into the consumer's own compilation. See `docs/syntax.md` §6.1.

Two seams keep `Grammar/` free of Roslyn — `ISymbolResolver` for `@Name` and
`ICSharpScanner` for `@(...)`. Both are implemented over Roslyn in `Generation/`.
