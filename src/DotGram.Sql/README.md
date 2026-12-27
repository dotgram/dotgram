<!--
  Agents: the skill for this package is SKILL.md, beside this file in the package
  directory — which parser to take, the contract they share, and what is easy to get
  wrong. Read it before writing code against the package. In a restored package that is
  ~/.nuget/packages/dotgram.sql/<version>/SKILL.md.
-->
# DotGram.Sql

SQL parsers written in `.gram`, and the trees they build. Where an
example shows one feature, a parser here is written against a whole specification.

They are ordinary C# libraries. .Gram generates the parsers into this assembly at compile time,
so nothing here carries a parser runtime, and neither does anything that references it.

```csharp
using DotGram.Sql;
using DotGram.Sql.Ast;

var parser = SqlParser.TransactSql();          // or StandardSql(), or PostgreSql()
var match  = parser.TryParseStatement("select name from Users where id > @id");

var select = (Statement.Select)match.Value;
var query  = (Query.Select)select.Query;

var from = (TableSource.Named)query.From!.Sources[0];   // from.Name.Last.Text is "Users"
```

## The dialects

`SqlParser` is the one door. It hands out a parser of a dialect at a version, and every parser has the
same entries, so code written against `ISqlParser` reads any dialect. Each dialect is a directory, a
namespace and a grammar of its own, and all of them build one tree, the standard's own, in
`DotGram.Sql.Ast`. In `DotGram.Sql` beside the parsers, `SqlWriter`, `TransactSqlWriter` and `PostgreSqlWriter` print them back,
and [`SqlWalker`](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/SqlWalker.cs) visits them.

| Parser | Versions | Grammar | What it reads |
| --- | --- | --- | --- |
| `SqlParser.TransactSql(version)` | `TransactSqlVersion`: the compatibility levels `Sql2008` (100) to `Sql2025` (170); `Latest` is 170 | [`TransactSql.gram`](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/TransactSql/TransactSql.gram) | SQL Server's T-SQL, as the engine reads it |
| `SqlParser.StandardSql(version)` | `StandardSqlVersion`: `Sql2023`, `Sql92`; `Latest` is `Sql2023` | [`SqlStandard.gram`](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/Standard/SqlStandard.gram) and [`SqlStandard92.gram`](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/Standard/SqlStandard92.gram) | ISO SQL:2023, in part: its lexical elements, names, scalar expressions, aggregates and window functions, the JSON functions, query expressions with row pattern recognition, predicates, the data change statements, the whole schema — tables, views, domains, sequences, privileges, routines, triggers, user-defined types, casts, orderings, transforms, character sets and collations — and the transaction, session, connection, diagnostics, dynamic and direct statements; and SQL-92 as the standard writes it |
| `SqlParser.PostgreSql(version)` | `PostgreSqlVersion`: `Latest`, PostgreSQL 18 | [`PostgreSql.gram`](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/PostgreSql/PostgreSql.gram) | PostgreSQL 18, as the server's own parser reads it, so far: expressions, data types, queries, the data change statements, and the short statements — transactions, `SET`, `SHOW`, `RESET`, `EXPLAIN`, `CALL`, `DO`, `PREPARE`, `EXECUTE`, `DEALLOCATE`, cursors, `LISTEN`, `NOTIFY`, `LOCK`, `VACUUM`, `ANALYZE`, `COPY`; of the schema statements, `CREATE TABLE`, `SELECT INTO`, `DROP` and `COMMENT ON` so far |

`SqlParser.Get(SqlDialect.TransactSql)` is the newest version of a dialect named by a value, and
`SqlParser.Get(version)` takes a value of any of the three version enums — which is what a
configuration holds: `Enum.Parse(typeof(TransactSqlVersion), "Sql2016")`.

Each grammar stands alone: T-SQL's includes no other grammar, and the rules it has in the
shape of the standard's (a search condition, a row value constructor, a case expression) are written
out in `TransactSql.gram` beside T-SQL's own.

All four grammars (SQL:2023, SQL-92, T-SQL, PostgreSQL) build one tree, the standard's, laid out in
[`SqlAst.cs`](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/Ast/SqlAst.cs) in `DotGram.Sql.Ast`, with T-SQL's own
and PostgreSQL's constructs in the standard's families and beside them, and printed back by
[`SqlWriter`](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/SqlWriter.cs), by `TransactSqlWriter` as T-SQL
reads it, or by `PostgreSqlWriter` as PostgreSQL reads it. Its records are named for the standard's
constructs. The writers print key words and date parts in capitals, whatever case they were read
in: the tree holds what a key word means, not how it was spelled. A text two parsers read is the
same tree, in the shape the standard's parser gives it.

All four read through a lexical split (`Lexical = true`): a lexical half makes tokens, and the
syntactic half above it decides each choice by the token in front of it, which is what a parser
written by hand does. The SQL:2023 parser reads one thing less than the standard does because of
it: a comment holds others at any depth, but a `/*` inside a comment always opens one.

## The entries

Every parser has seven entries, with the same names in every dialect; what an entry reads is the
dialect's own.

| Entry | T-SQL | SQL:2023 | SQL-92 | PostgreSQL |
| --- | --- | --- | --- | --- |
| `Script` | a sqlcmd script: `GO` lines, `:setvar`, `:r`, `$(name)`, cut into batches, each read as a `Sql` | one batch of what `Sql` reads | one batch of what `Sql` reads | one batch of what `Sql` reads |
| `Sql` | a batch as the server reads it, at the version's level: a `GO` there is a word | statements separated by semicolons | direct `SELECT`s separated by semicolons | statements separated by semicolons, as the server reads a simple query |
| `Statement` | one statement of any kind at the level | one statement of any kind | a direct `SELECT` | one statement of any kind, its semicolon optional |
| `SearchCondition` | what stands after `WHERE`, at the level | the standard's | the standard's | an expression: the grammar does not tell a condition from a value |
| `Expression` | a value expression at the level | the standard's | the standard's | an expression (`a_expr`) |
| `Value` | a signed number, `'…'`, `N'…'`, `0x…`, `NULL`; at every level alike | a signed number, the string kinds, binary, a date, time, timestamp or interval, `TRUE`, `FALSE`, `UNKNOWN`, `NULL` | a signed number, a string, a national, bit or hex string, a date, time, timestamp or interval, `NULL` | a signed number, a string in any of its forms, a bit string, `TRUE`, `FALSE`, `NULL`, a typed constant (`int '1'`) |
| `DataType` | a type as a cast's target is written, at every level alike | the standard's data type | the standard's data type | a type name, arrays and `SETOF` included |

An entry has the forms `ParseX(text)`, which throws `SqlParseException` (a `FormatException` that knows
the `Position`) where the text is not read; `TryParseX(text)`, which answers a `SqlMatch<T>` — `IsSuccess`,
`Value`, `Error`, `Position`, `Length`, `Outcome` — and says why only when `Error` is read; `bool TryParseX(text, out value)`,
which answers only whether the text is read and spends nothing on saying why not; and `TryParseX(text, at)` and
`TryParseX(text, at, length)`, which read from a position and in a window of a text, every position the text's. A whole
text is read to its end, spacing and comments after it included; a window is read from its start and
`SqlMatch<T>.Length` says how much of it the value took.

`Statement` reads exactly one: `SELECT 1; SELECT 2` is refused there, and read by `Sql`. A query is
the `Statement.Select` among the statements, holding an `Ast.Query`, the node a subquery holds too.

A parser is immutable and may be called from any number of threads at once; that is the
generated parser's own contract, not something this package adds
([`DotGram`'s README](https://github.com/dotgram/dotgram/blob/main/src/DotGram/README.md#threads)).
A parser made with no options is made once and handed out again; one made with options is made on each call,
so keep it where it reads often. `SqlParserOptions` has two members:

```csharp
using DotGram.Sql;

var options = new SqlParserOptions
{
	Locations = true,                                            // every node says where it was written
	Limits    = SqlParserLimits.Default.WithMaxExtraStacks(4),   // how deep text from outside may nest
};

var parser = SqlParser.TransactSql(TransactSqlVersion.Sql2022, options);
```

## Versions

A database's compatibility level gates a small part of what SQL Server reads — the `WINDOW`
clause from 160, `OPENJSON`'s schema from 130. `SqlParser.TransactSql(TransactSqlVersion.Sql2019)` reads what
the engine reads at level 150, and so on from `Sql2008` to `Sql2025`; `Latest` is `Sql2025`, level 170, and refuses what only older levels read (the weak key algorithms `RC4`, `DES`, `TRIPLE_DES` and the like), so a database at an older level is read by naming it. The levels are one grammar and one machine, told apart by a number, and what each
gates is held against SQL Server. A level is what today's engine reads with a database at that
compatibility level — not what the release of that number read: `FOR JSON` and `OFFSET` read at
every level, as they do on a current server. The engine the tests ask is SQL Server 2025, under
`SET PARSEONLY ON`, so a level answers for syntax only. The other dialects have one version each so far.

### Scripts

`GO` is not T-SQL: it is the line a client tool cuts a script at, and the server never sees it.
Nor are sqlcmd's `:setvar`, `:r` and `$(name)`. So which entry to call is a question of where the
text came from: **text from a file or an editor is a script — read it with `Script` or
`SqlScript.Read`; text a program sends the server in one command is not — read it with
`Sql`.** Read in one call, `SELECT 1` and then a line `GO` is a column called `GO`, because that
is what the server makes of it, and `Sql` does not guess otherwise.

`Script` cuts a script into batches as sqlcmd cuts it and reads each batch as
the one call it is, giving back a `Batch[]` (`DotGram.Sql.Ast`): each with its statements, the `GO` line that ended it
(`GO 5`, a batch sent five times, too) and its `Source`, the batch as it was cut. The variables the
script sets with `:setvar` are substituted, a `:r` is refused — there is no file to read — and every
other command is the tool's and is passed over. The other dialects have no client tool to cut for:
their `Script` is one batch of what `Sql` reads.

The cutting is `SqlScript.Read`, in `DotGram.Sql` and no dialect's: the batches a tool would send, the
commands it would act on, and what it would have said. It is held byte for byte to what sqlcmd
sends, and it runs nothing and reads no file itself — an include is a callback.

```csharp
using System;
using System.Collections.Generic;
using System.IO;

using DotGram.Sql;

var text   = "CREATE TABLE $(db).dbo.t (a int)\nGO\nSELECT FROM t\n";
var script = SqlScript.Read(text, new ScriptOptions
{
	Profile        = ScriptProfile.SqlCmd(),                               // or ScriptProfile.Ssms(): GO lines only
	Variables      = new Dictionary<string, string> { ["db"] = "Sales" }, // sqlcmd's -v
	ResolveInclude = include => File.Exists(include.Path) ? new ScriptSource(include.Path, File.ReadAllText(include.Path)) : null,
	SourceName     = "deploy.sql",
});

var parser = SqlParser.TransactSql(TransactSqlVersion.Sql2019, new SqlParserOptions { Locations = true });

foreach (var batch in script.Batches)
{
	var match = parser.TryParseSql(batch);

	if (!match.IsSuccess)
	{
		var where = batch.Locate(match.Position, 0);

		Console.WriteLine($"{where.Source}({where.Span.At}): {match.Error}");   // deploy.sql(43): …
	}
}
```

A batch written as one run of the script with nothing substituted is a window of the very string
given, so every position a reading reports is already a position in the script; in a batch where a
variable was substituted, `batch.Locate` takes it back to where it was written. `script.Directives`
lists the commands, none of them run, and `script.Diagnostics` what sqlcmd would have said — an
undefined variable, a file it could not include, a line it would stop at. And for text whose origin
is not known, `script.HasClientSyntax` says whether anything in it was the tool's: a script of one
batch ended by `GO` counts, which is why the question is not how many batches there are.

### Locations

Where a node was written is there for whoever asks for it: a parser made with `Locations = true` builds
a tree whose statements, queries, expressions and table sources carry in `Span` the range of text they
were read from, a position in the input handed in. It costs a reading something, so it is asked for; a node
read without it has a `Span` that says nothing (`IsKnown` is false). A span takes no part in a node's
equality: the located tree of a text equals the plain one. The SQL:2023 and SQL-92 parsers have no located
reading yet, and their trees carry no span whichever this says.

## The tree

A tree compares by what was written. The lists a node holds are `SqlList<T>`, which compare
element by element, so two readings of the same text are equal and hash alike, and a table of
nodes that should tell two equal subtrees apart is keyed by reference. A list is made with a
collection expression, `[a, b]` or `[.. items]`, or with `SqlList.From(items)`.

Equality compares every detail, spelling included; `SqlComparer.Semantic` compares the meaning.
Where the reference gives two spellings one meaning — `!=` and `<>`, `PROC` and `PROCEDURE`,
`READ_ONLY` and `READONLY`, `TEMP` and `TEMPORARY`, `INT` and `INTEGER`, a string written `'a'` or
`E'a'` — the node keeps which was written in a property of its own, and the writer prints it. The
two trees are unequal, as their text is; `SqlComparer.Semantic`, an `IEqualityComparer<ISqlNode>`,
leaves those properties out, so under it they are equal and hash alike, and
`new HashSet<Statement>(SqlComparer.Semantic)` holds them once. A default the dialect's reference
names, left out (`ORDER BY a` for `ORDER BY a ASC`), is held the same way: the default, and a flag
that it was not written. Identifier quoting, and a default the reference does not name, are not such
properties, and make different trees under either comparison.

The tree they build is laid out in [`SqlAst.cs`](https://github.com/dotgram/dotgram/blob/main/src/DotGram.Sql/Ast/SqlAst.cs) and the files
beside it, each record with the production of the standard or the page of Microsoft's reference it comes from.
What they read is held against SQL Server itself, against a corpus of somebody else's SQL and
against a round trip — parse, print, and compare the two readings — which catches a parser that
answers yes and builds the wrong thing. The counts, and what is left out of them and why, are in
[SQL conformance](https://dotgram.github.io/dotgram/sql-conformance.html).

## Taking one

```xml
<PackageReference Include="DotGram.Sql" Version="0.4.1" />
```

There is no companion runtime package, and no generator to install alongside it: the parsers
were generated when this assembly was compiled.
