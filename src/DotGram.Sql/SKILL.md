---
name: dotgram-sql
description: Parse SQL text into a tree of records with DotGram.Sql — T-SQL as SQL Server reads it (statements, whole texts, scripts cut into batches as sqlcmd cuts them, a database's compatibility level, source locations), ISO SQL:2023 as the standard writes it, SQL-92, and PostgreSQL 18 as the server's own parser reads it. Use when a project references the DotGram.Sql package, or when SQL text has to be read, checked, walked or printed back without a database. Not a database client, a query builder or a formatter: it reads syntax, and a statement it reads may still name tables and columns that do not exist.
---

# DotGram.Sql

Four parsers, each a grammar of its own, and the trees they build. There is no runtime behind
them and nothing to configure: the parsers were generated when the package was compiled.

The [README][readme] beside this file lists what each parser reads and what it publishes. This
is what to decide before using one, the contract they share, and what is easy to get wrong.

[readme]: https://github.com/dotgram/dotgram/tree/main/src/DotGram.Sql

## Which parser

- **`TransactSqlParser`** (`DotGram.Sql.TransactSql`) — code written for SQL Server. It reads
  what the engine reads, held against SQL Server itself, and builds the tree in `DotGram.Sql.Ast`,
  the one the others build, with T-SQL's constructs in it. It reads at four of the standard's
  levels, by the same names: `ParseExpression`, `ParseSearchCondition`, `ParseStatement` and
  `ParseSql`; and `ParseSelect`, a query statement and nothing else, and `ParseScript`.
- **`SqlStandardParser`** (`DotGram.Sql.Standard`) — the ISO SQL:2023 language, when the
  question is whether a text is standard SQL, or when a tree of the standard's own constructs is
  wanted. It builds the tree in `DotGram.Sql.Ast`. It refuses what the standard does not have:
  `SELECT TOP 1 a FROM t` is T-SQL, and here it is refused. It reads at six levels:
  `ParseValue` (a literal, a signed number among them, or `NULL`), `ParseDataType`,
  `ParseExpression`, `ParseSearchCondition`, `ParseStatement` (one statement of any kind, its `;`
  optional) and `ParseSql` (statements, each ended by `;` or by the end of the text). A query is
  a statement: `ParseStatement` gives back a `Statement`, and a query is the `Statement.Select`
  among them, which holds an `Ast.Query` — the node a subquery holds too. A `UNION`, `EXCEPT` or
  `INTERSECT` is a list on the query it follows (`Query.SetOperations`), and that query's
  `OrderBy`, `Limit` and locking clauses are then the whole result's; its `Columns`, `From`,
  `Where` are the first operand's. `Query.Operands()` gives every SELECT of a compound.
- **`PostgreSqlParser`** (`DotGram.Sql.PostgreSql`) — code written for PostgreSQL, read as the
  server's own parser reads it (PostgreSQL 18) and held against it. It builds the tree in
  `DotGram.Sql.Ast`, with PostgreSQL's constructs in it: `::` casts, `$1` parameters, `E'…'` and
  `$$…$$` strings, operators by name (`@>`, `->>`, any `OPERATOR(s.+)`), `LIMIT` and `OFFSET`,
  `DISTINCT ON`, `FOR UPDATE SKIP LOCKED`, `INSERT … ON CONFLICT`, `RETURNING`, `MERGE … DO NOTHING`,
  `BEGIN`/`END`/`ABORT`, `SET`/`SHOW`/`RESET`, `EXPLAIN`, `DO`, `PREPARE`/`EXECUTE`, cursors,
  `LISTEN`/`NOTIFY`, `LOCK`, `VACUUM`/`ANALYZE`, `COPY`, and of the schema statements `CREATE TABLE`
  in all its forms (partitions, `INHERITS`, `EXCLUDE`, `CREATE TABLE AS`), `SELECT INTO`, `DROP` of
  every kind and `COMMENT ON`. It reads at three levels: `ParseExpression`, `ParseStatement` and
  `ParseSql`; `Located` alike. It does not read `ALTER`, `CREATE INDEX`, views, routines, triggers or
  `GRANT` yet, and `PostgreSqlWriter.Write` prints a tree back in PostgreSQL's text, refusing what only
  another dialect writes.
- **`Sql92Parser`** (`DotGram.Sql.Standard`) — SQL-92 as the standard writes it. Four
  entries: `ParseSelect` (an `Ast.Statement`, a `Statement.Select`), `ParseQuery` (an `Ast.Query`),
  `ParseSearchCondition` and `ParseValueExpression` (an `Ast.Expression`). It builds the tree in
  `DotGram.Sql.Ast`, the one `SqlStandardParser` builds: a text both read is the same tree, and
  `SqlWriter` prints it back.

## The contract they share

- **Input is a `string`.** Every published production has `ParseX` and two kinds of `TryParseX` (most of them
  also from a position and over a window), and each
  reads the *whole* input: text left over is a refusal, not a shorter answer.
- **`ParseX` throws `FormatException`**, its message saying what was expected and ending
  with the offset where the text stopped fitting. **`TryParseX` returns a `Match<T>`**:
  `IsSuccess`, `Value` (read it only after `IsSuccess`), `Error` and `Position`.
- **`bool TryParseX(string input, out T value)`** answers only whether the text reads, and says
  nothing about what was expected where it does not. Where the message is not wanted, ask this
  one: a refusal costs it less, since nothing is read a second time to record what failed.
- **A node is a record.** Two written alike are equal: a tree equals its own reparse, located
  or not. Equality compares how a construct was spelled too (`!=` and `<>` are unequal);
  `SqlComparer.Semantic`, an `IEqualityComparer<ISqlNode>`, leaves the spelling out. Every list a node holds is a `SqlList<T>`, read only and compared element by
  element; make one with `[a, b]`, `[.. items]` or `SqlList.From(items)` — an array does not
  convert. A list a record may leave out is a `SqlList<T>?`. Equality and the hash throw
  `InsufficientExecutionStackException` on a tree deeper than the stack. `SqlWriter.Write`
  (in `DotGram.Sql.Ast`) prints a tree back as text; `TransactSqlWriter.Write` prints the same
  text and refuses a tree T-SQL would read as another one.
- **`SqlWalker.Walk(root, visit)`** hands every node under `root` to `visit`, parent first,
  until `visit` answers false. A check is a pattern match in the lambda.
- **Nesting is read as deep as the input goes**, on as many extra stacks as it takes. For text
  someone else wrote, bound its length, and set how many stacks a parse may take, once, at
  start-up: `TransactSqlParser.Limits = TransactSqlParser.Limits.WithMaxExtraStacks(4);`
  (each parser has its own, and its `Located` reads it). Past it the parse throws
  `InsufficientExecutionStackException`. A parse reads the limits once, as it begins.

```csharp
using System.Collections.Generic;

using DotGram.Sql.Ast;
using DotGram.Sql.TransactSql;

using SqlWalker = DotGram.Sql.SqlWalker;

var match = TransactSqlParser.TryParseStatement("select name from Users where id > @id");

if (!match.IsSuccess)
    return;                                          // match.Error, match.Position

var select = (Statement.Select)match.Value;
string text = TransactSqlWriter.Write(select);      // SELECT name FROM Users WHERE id > @id

var tables = new List<string>();
SqlWalker.Walk(select, node =>
{
    if (node is TableSource.Named named)
        tables.Add(named.Name.Last.Text);           // Users
    return true;                                    // false stops the walk
});
```

**A name has parts, and a CTE's name is a `TableSource.Named` too.** `QualifiedName` is `s.t`
or `db.s.t`: `Count`, the indexer, `First` and `Last`, each part an `Identifier` whose `Text` is
the name without its brackets or quotes. A one-part name that a `WITH` of the same statement
declares (`CommonTableExpression.Name`) is that CTE, not a table; the walker hands the CTE to
`visit` before the query that reads it.

```csharp
using System;
using System.Linq;

var sql   = "with recent as (select id from sales.Orders) select * from recent join dbo.Users u on u.id = recent.id";
var ctes  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var names = new List<string>();

SqlWalker.Walk(TransactSqlParser.ParseStatement(sql), node =>
{
    if (node is CommonTableExpression cte)
        ctes.Add(cte.Name.Text);
    else if (node is TableSource.Named { Name: var name } && !(name.Count == 1 && ctes.Contains(name.Last.Text)))
        names.Add(string.Join(".", name.Parts.Select(part => part.Text)));   // sales.Orders, dbo.Users
    return true;
});
```

## What is easy to get wrong

**Syntax is all it checks.** `SELECT nosuch FROM nowhere` reads: names are not resolved, types
are not checked, and nothing is looked up in a database. What it answers is what SQL Server's
`SET PARSEONLY ON` answers. A statement that parses is not a statement that is safe to run; a
value from outside still goes in as a parameter.

**One statement, a text, or a script.**

- `ParseStatement` reads exactly one statement. `SELECT 1; SELECT 2` is refused there.
- `ParseSql` reads a text of statements — what a client sends the server in one call — and
  gives back a `Statement[]`.
- `GO` is not T-SQL. It is the line a client tool cuts a script at, and the server never sees
  it — so in `ParseSql` it is a word: `SELECT 1` and then a line `GO` reads as `SELECT 1 AS GO`,
  because that is what the server does with that text in one call. **Text from a file or an
  editor is a script: `ParseScript`. Text a program sends in one command: `ParseSql`.** Pasting
  a script into `ParseSql` is the mistake to avoid; nothing in `ParseSql` guesses.
- `ParseScript` cuts a script as sqlcmd cuts it and gives back a `Batch[]` (`DotGram.Sql.Ast`), one for each batch
  sqlcmd would send: a `GO` with nothing before it sends nothing, a batch of only spacing or a
  comment is sent and reads as no statements, `GO;` is text. `:setvar` and `$(name)` are
  substituted, a `:r` is refused, other commands are passed over.
- `SqlScript.Read(text, options)` is the cutting on its own, for the batches one at a time, the
  commands (`Directives`), what sqlcmd would have said (`Diagnostics`), variables from outside
  and includes through a callback; `TransactSqlParser.TryParseSql(batch)` reads one of its
  batches. `SqlScript.Read(text).HasClientSyntax` says whether text of unknown origin holds
  anything of the tool's.
- In a batch where a variable was substituted, positions are in that batch's own text
  (`batch.Source.Locate` maps them back); everywhere else they are positions in the script.

**The compatibility level.** `ParseStatement`, `ParseSql` and `ParseScript` name no level and
read everything any level reads. A database at level 150 refuses a `WINDOW` clause that
`ParseStatement` accepts. To read what one database reads, use the level's own form:
`ParseStatement150`, `ParseSql150`, `ParseScript150`, from `100` to `170`. A level is what a
current SQL Server reads at that compatibility level, not what the release of that number read:
`FOR JSON` and `OFFSET` read at every level. It is held to SQL Server 2025's `SET PARSEONLY ON`.

**Locations are paid for, and only where asked.** A node from `TransactSqlParser` has a `Span`
that says nothing (`Known` is false). `TransactSqlParser.Located` is the same parser with
spans filled in for a statement and the queries, expressions and table sources in it:
`TransactSqlParser.Located.ParseStatement(text).Span`. A match's `ReadingEnd` is where the
reading stopped looking, so the comments after the last statement lie between its end and that.
Spans take no part in equality: key a table of nodes by reference.

**Two namespaces, one tree.** The tree the parsers build is in `DotGram.Sql.Ast`; `DotGram.Sql`
holds what no tree is — `SqlList<T>`, `SqlSpan` and `ISqlSpan`, `SqlWalker`, `SqlScript` and the script types, and
`StatementCategory`.

**A refusal's message can be long.** Where a statement stops at a position that could begin
almost anything, `Error` lists everything that could have stood there, hundreds of keywords
included. `Position` is the part to show a user; the list is for a tool:

```csharp
var text    = "select name\nfrom Users where";
var refused = TransactSqlParser.TryParseStatement(text);

if (!refused.IsSuccess)
{
    var before = text.Substring(0, (int)refused.Position);
    var line   = before.Split('\n').Length;
    var column = before.Length - before.LastIndexOf('\n');
    var near   = refused.Position == text.Length ? "the end of the text" : "'" + text.Substring((int)refused.Position).Split(' ', '\n')[0] + "'";

    Console.WriteLine($"Syntax error at {line}:{column}, near {near}.");   // Syntax error at 2:17, near the end of the text.
}
```

**Where `SqlStandardParser` reads less than the standard.** A comment holds others at any
depth, but a `/*` inside a comment always opens one: `/* a /* b */ 1` is refused, where the BNF
would also let that `/*` be two characters of the outer comment. And it reads SQL:2023 in part: the
README lists what it covers, and what it does not cover it refuses.

```csharp
using Ast = DotGram.Sql.Ast;
using DotGram.Sql.Standard;

Ast.Expression e = SqlStandardParser.ParseExpression("a + b * 2");
string again     = Ast.SqlWriter.Write(e);     // a + b * 2

bool standard = SqlStandardParser.TryParseStatement("SELECT TOP 1 a FROM t").IsSuccess;  // false

// A statement's kind is the type of its node.
if (SqlStandardParser.ParseStatement("SELECT a FROM t;") is Ast.Statement.Select { Query.Locking.Count: 0 } query)
	again = Ast.SqlWriter.Write(query);         // SELECT a FROM t

Ast.Statement[] all = SqlStandardParser.ParseSql("INSERT INTO t VALUES (1); DELETE FROM t");  // two
```

## Cold start

- Cold start: the first parse in a process is mostly JIT (tens of milliseconds for the SQL parsers). If that matters,
  publish the application with `<PublishReadyToRun>true</PublishReadyToRun>`; it cuts the first call 3-5 times.
