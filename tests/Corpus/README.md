# Somebody else's corpus

Every other test in this repository was written here, which is the one thing wrong
with all of them: a grammar and its tests written by the same hand agree about what
the language is. This directory is the exception.

## What is here

`ScriptDom/` is the test corpus of Microsoft's **SqlScriptDOM** — the T-SQL parser
that ships as `Microsoft.SqlServer.TransactSql.ScriptDom` — copied byte for byte:

| from | files |
| --- | --: |
| `Test/SqlDom/TestScripts` | 488 |
| `Test/SqlDom/PhaseOneTestScripts` | 96 |
| `Test/SqlDom/BaselinesCommon` | 70 |
| `Test/SqlDom/Baselines80` … `Baselines180` | 411 |
| `Test/SqlDom/BaselinesFabricDW` | 21 |
| | **1086** |

Source: <https://github.com/microsoft/SqlScriptDOM>, commit `b583737` (release
180.102.0, 2026-08-28). Licensed under the MIT License, Copyright (c) Microsoft
Corporation — the notice is kept beside the files it covers, in `ScriptDom/LICENSE`.

The files are exempt from the repository's line-ending normalization
(`.gitattributes`): fifteen of them are UTF-16, and the point of a corpus written
elsewhere is that it is their text and not ours.

`PostgreSql/` is PostgreSQL's own regression suite, `src/test/regress/sql` of the
`REL_18_STABLE` branch at commit `d6694976c88c038039c2b74d0aa4eaa4e083519c` (2026-11-04),
copied byte for byte: 233 files, 4.6 MB. Licensed under the PostgreSQL License — the
notice is `PostgreSql/COPYRIGHT`, as it stands in the PostgreSQL tree. It is a psql script,
not statements: `benchmarks/DotGram.Benchmarks/PgCorpus.cs` cuts it as psql does and reads
every statement with `PostgreSqlParser`, and `tests/DotGram.Tests.Slow/PgCorpusBaseline.txt`
holds each file's four counts (read, refused, threw, same), never worse:

```
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --pg-corpus tests/Corpus/PostgreSql/sql
```

## Why it is here

Two things it answers that nothing written here can.

**Whether the grammar reads what people write.** `SqlStandard92.gram` and
`TransactSql.gram` are read against nineteen hundred statements nobody here composed,
and what they refuse is grouped by *what stood where the reading stopped* — which
names the feature rather than the message.

**Which version of T-SQL a feature belongs to.** The `Baselines<n>` directories are
Microsoft's own partition of the language by parser version: `Baselines130` is what
`TSql130Parser` reads and its predecessors do not. A dialect written per version has
its target set for it.

The harnesses read each file with the parser its directory names, capped at the version
asked for — a file in `Baselines80` with `TSql80Parser`, and one outside the partition
with the version of the file of the same name inside it, `TestScripts/` being upstream's
union of them all. Without that, eleven files were being called unreadable for no better
reason than that `*=`, `DUMP` and `DISABLE_DEF_CNST_CHK` were taken out of the language
after the version they were written for.

## Running it

```
dotnet run -c Release --project benchmarks/DotGram.Benchmarks -- --corpus tests/Corpus/ScriptDom
```

It is not a benchmark and not a test: it prints what each parser read and where the
rest of it stopped. Nothing in CI depends on the number.

**A low percentage is not a coverage number.** The corpus is a T-SQL parser's own
test suite — it is made of the things T-SQL has, most of them things no SQL-92 parser
should accept, and a good many of them statements rather than queries. What the
number is for is the difference between two readings of the same text: the standard
against the dialect, and one version of the dialect against the next.

## CommonMark

`CommonMark/spec.txt` is the CommonMark Spec 0.31.2 by John MacFarlane, from
<https://github.com/commonmark/commonmark-spec> at tag `0.31.2` (commit `9103e341a973`), copied
byte for byte with its YAML header, which carries its licence: CC BY-SA 4.0, Copyright (C)
2014-16 John MacFarlane. `CommonMark/README.md` is the notice. It is test data, not covered by
this repository's licence and packed into nothing.

Its 652 examples are what the Markdown parser (`tests/DotGram.Markdown.Tests`) is held to. They
are read out of the file when the tests run — the example fences, `→` for a tab, the section
from the nearest heading — and no copy of them is kept anywhere else: a test refers to an example
by its number and section. A test holds the file to its SHA-256, so it stays exempt from
line-ending normalization (`.gitattributes`).

## Html

`Html/entities.json` is WHATWG's table of HTML named character references,
<https://html.spec.whatwg.org/entities.json>, fetched 2026-12-21 and pinned by its SHA-256:
Copyright (c) WHATWG (Apple, Google, Mozilla, Microsoft), CC BY 4.0. `Html/README.md` is the
notice. The Markdown parser's table of names is generated from it, says so in its header, and is
held to it by a test.
