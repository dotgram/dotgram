# The query language

`DotGram.QueryLanguage` reads a query that somebody else wrote — a client of an API, a user of a
report screen — and turns it into an `IQueryable` over the host's own data. The text can name only
what the host declared, and only where the host allowed it; the host's LINQ provider translates and
runs the result. The package's [README](https://github.com/dotgram/dotgram/blob/main/src/DotGram.QueryLanguage/README.md)
is the overview; this page is the reference.

![A query as plain text goes from a client in any language, over HTTP or any transport, to the server, which checks it against the model and hands an IQueryable to the host's LINQ provider](images/ql-flow.svg)

The package is built and tested with every change and is not yet published. It is tested with
linq2db over SQLite and SQL Server, with EF Core over SQLite, and over LINQ to Objects; other
providers are not tested.

## The model

A model says what may be named. It is built once and is immutable and thread-safe.

```csharp
var builder = new QueryModelBuilder<AppDb>();

builder.Entity("orders", db => db.Orders.Where(o => o.TenantId == db.TenantId))
    .Column("id",      o => o.Id)
    .Column("status",  o => o.Status)
    .Column("total",   o => o.Total)
    .Column("margin",  o => o.Margin, QueryUse.Filter);

var model = builder.Build();
```

| Call | What it declares |
| --- | --- |
| `Entity(db => db.Orders)` | an entity named after the context member; any other body needs a name |
| `Entity("orders", db => …)` | an entity under a name; the function is its source, called with the context on every query |
| `Column(o => o.Total)` / `Column("total", o => o.Total)` | a field: a member the provider maps, under its own name or the one given; a value type, a `string` or a `byte[]` — a navigation or a collection is refused |
| `Column(…, QueryUse.Filter)` | where the field may be named; null means `Select \| Filter \| Sort` |
| `Format<T>(Func<T, string?>)` | how values of `T` are printed in JSON (below) |
| `Like((s, p) => …)` | what `x like p` means: the provider's own LIKE (below); without it `like` is refused |
| `Build(QueryOptions?)` | the model, with its bounds |

**`QueryUse`** says where a field may be named: `Select` in what a query returns, `Filter` in a value
a `where` tests, `Sort` in a value an `order by` sorts — directly or through a `let` or a `select`
column. `Filter` and `Sort` disclose a value without `Select`, by comparisons against chosen values
and by order; a field nobody may learn is not declared at all. A field named where its use does
not allow it is reported exactly as a name the model does not have — the same code, message and
position — so an error never tells whether a field exists.

**The source is the policy.** Whatever the source's `IQueryable` leaves out, no text can reach:
the tenant, soft-deleted rows, rows the caller may not see. Everything a text writes is applied
after it.

### A value that needs an expression

`Column` takes a direct member read, `o => o.Total`, and nothing else: `o => o.Price * o.Quantity`
and `o => o.Lines.Count()` throw `ArgumentException`. A value that has to be computed — from the
row's own columns or from related rows — is computed by the entity's source: project the rows into
the shape the text is to see, and declare the members of the projection.

```csharp
builder.Entity("orders", db => db.Orders
        .Where(o => o.TenantId == db.TenantId)
        .Select(o => new
        {
            o.Id,
            o.Total,
            Color = db.Attributes.Where(a => a.OrderId == o.Id && a.Name == "color").Select(a => a.Value).FirstOrDefault(),
            Lines = db.Lines.Count(l => l.OrderId == o.Id),
        }))
    .Column("id",    o => o.Id)
    .Column("total", o => o.Total)
    .Column("color", o => o.Color)
    .Column("lines", o => o.Lines);
```

A text reads `color` and `lines` as it reads any field, in `where`, `order by` and `select`, each
under the uses its `Column` gives it. It cannot reach the tables behind them: only what is declared
has a name. The entity needs a name, since its source is not a bare member of the context.

A field the text does not use costs nothing with a provider that leaves unused columns out of the
statement, as linq2db does: `from orders select id` reads neither the attributes nor the lines. A
field the text does use costs what its subquery costs, and one named in `where` or `order by` is
computed for the rows the database tests or sorts, not only for those it returns. LINQ to Objects
computes every member of the projection for every row.

## The methods

| Method | Returns |
| --- | --- |
| `QueryData(context, text, values)` | `IQueryable<object?[]>`: each row's values in column order, as the provider read them |
| `QueryJsonRow(context, text, values, format)` | `IQueryable<string>`: each row as JSON text, written while the provider reads it |
| `ToJsonAsync(context, text, values, format, cancellationToken)` | the whole result as one JSON document |
| `QueryRows<T>(context, text, values)` | `IQueryable<T>`: the entity's own rows the text's filters keep, for the host to order, page and project (below) |
| `QueryRows(context, text, values)` | the same as an `IQueryable` of the entity's type, for a host that does not know it |
| `Describe(text)` | the columns a text returns, the parameters it needs, the fields it reads and its warnings; `ToJson()` of it is the same as JSON |

Each call reads and binds the text (the binding is kept, by the exact text, for the next call),
checks the values, calls the sources with the context and builds a new tree. Nothing runs until
the host enumerates what is returned. A text or a value the language refuses throws
`QueryException`; `ToJsonAsync` returns it through its task, and `QueryException.Error.ToJson()` is the
JSON document of the refusal.

### What a text reads

`Describe(text).Fields` says what the query reads when it runs, so that a host can tell which changes
of its data can change the result. Each `QueryFieldInfo` has an `Entity` and a `Name`, as the model
declares them.

- The first entry is the rows of the entity the text reads from: `Name` is `*` and `IsRows` is true.
  It stands for rows being added or removed. It does not mean every column, as `*` does in SQL. No
  field can have that name.
- Then the fields, in the order the model declares them: those the returned columns, the `where`s and
  the `order by`s read, directly or through a `let` or a `select` column. The argument of an
  aggregate is one, the fields a `select *` returns are, and so is every field with `Select` in a
  query with no `select`. `select Count(*)` alone lists the rows entry only.
- A `let` or a `select` column that nothing reads is not computed, and its fields are not listed.
- What only the entity's source reads, such as the tenant it filters by, is not listed: the source
  is the host's, and so is knowing what it depends on.

`Describe` reads a text as `QueryData` does; `DescribeRows` reads one written for `QueryRows` (below).

In this example the fields are in the model's order, `id`, `status`, `total`, not the text's:

```text
from orders where status == "paid" order by total select id
→ orders.*, orders.id, orders.status, orders.total
```

### Rows the host orders and pages

`QueryRows<T>` is for a screen that filters with a text and sorts and pages by itself — a grid whose
columns the user clicks, a list with pages. The text is mostly a filter, though it may order and page
too. It returns the entity's rows themselves, of the type the entity's source returns, and the host
appends what it likes:

```csharp
var page = model.QueryRows<Order>(db, "from orders where status == @status && total > @low", values)
    .OrderByDescending(o => o.Total)
    .ThenBy(o => o.Id)
    .Skip(skip)
    .Take(take)
    .Select(o => new { o.Id, o.Status, o.Total })
    .ToList();
```

The text's `where`, `let`, `order by`, `skip` and `take` are kept as written. A `select` is refused with
`QueryErrorCode.Syntax` at its clause (``The rows are the entity's own: `select` is not taken here.``)
before anything else in the text is checked, since it makes the rows something other than the
entity: aggregates are a `select`, and so is `select *`, after which the names that follow read its
columns. A text that names an entity whose rows are not `T` is refused as a name the model does not
have (`UnknownName`), since the text chooses the entity. The other bounds (`MaxSkip` among them), the
uses of the fields and the checks of the values are those of every other method, except that the
text returns no columns: an entity needs no field with `Select`, `MaxColumns` does not count its
fields, and a `let` needs only what the clauses that read it need, so a field with only `Filter` may
be filtered by through a `let` a `where` reads. The host reads every member of the rows it gets
back, so what it returns to the client is its own choice.

`DescribeRows(text)` describes such a text, held to what `QueryRows` holds it to: a `select` is
refused, and a `let` over a field with only `Filter` may be read by a `where`. Its `columns` are
empty, and its `fields` are the rows entry and what the text's `where`s, `let`s and `order by`s read.
What the host reads of the rows it gets back, and what it orders and projects them by, is the host's
own to track.

The host's calls come after the author's, as LINQ composes them. The host's `OrderBy` replaces the
author's order as the order of the rows, and the host's `Take` over the author's `take` gives the
smaller of the two. The host's `Skip` skips on from the author's `skip`, counted in the rows the
author's page left (`skip 5` and then `Skip(3)` start at the ninth row), and within the author's
`take` (`take 10` and then `Skip(3)` give rows 4 to 10). Over an author's `take`, the host's order
sorts the rows that page kept; it does not reach the others. Where the host orders again with no page
between, ties under the host's keys differ by provider: LINQ to Objects sorts stably and linq2db
writes the author's keys after the host's, so the author's order breaks them; EF Core drops the
author's order, and ties come in any order. A unique key last in the host's order makes them agree.

What the host takes on with the order and the page:

- **Put a unique key last in the ordering.** Rows with equal keys come back in whatever order the
  database likes, and may change between pages: a row is shown twice, another never. `ThenBy(o => o.Id)`
  after the user's keys makes the order total.
- **Call `Skip` before `Take`.** `Take(20).Skip(40)` takes twenty rows and skips forty of them: an
  empty page.
- **Pass `Skip` and `Take` as variables.** `Skip(skip)` with a local is a parameter of the statement on
  every provider, so one statement serves every page. EF Core 10 and linq2db make a parameter of a
  literal `Skip(40)` too; a provider that writes a literal into the statement compiles one, and the
  database plans one, for each page. The text's own `@` values are parameters already.
- **The host applies `MaxRows` and `MaxSkip` itself.** The returned query has no `Take` but the text's,
  and `MaxSkip` bounds only the text's `skip`s: neither bound reaches the order and page the host
  writes. Clamp the page size and the offset a client asks for before they go into `Skip` and `Take`.
- **`nulls first` and `nulls last`** are written as the language writes them, a key that ranks the
  nulls ahead of the value: `OrderBy(o => o.Priority == null ? 0 : 1).ThenBy(o => o.Priority)` is
  `order by priority nulls first`, `? 1 : 0` is `nulls last`, and `ThenByDescending` for `desc`.
  Without the ranking a null sorts where the database puts it: ascending, first in SQL Server, SQLite
  and LINQ to Objects, last in PostgreSQL and Oracle.
- **The host checks its own permissions for click-sorting.** A column the user may sort by is the
  host's decision: the model's `QueryUse.Sort` says what a text may sort by, and a host `OrderBy` is
  not a text. Sort only by columns the caller may see or rank by, from a list of the host's, and
  never by a member named in the request without that check.

## The language

```text
from o in orders
where o.status in @statuses && total between @low and @high
let net = total - total / 6
order by net desc, id
take 20
select id, status, net
```

- **The head** comes first, in any of three spellings that mean the same: `from orders`,
  `from orders o` or `from orders as o` (the entity, then an alias), and `from o in orders` (the name,
  then the entity). Every source has a name: its alias or the entity's name; fields are written after it
  (`o.total`) or alone. Names are read as SQL reads them: a name alone is a value — a `let`, a column
  of a `select` or a field — and the source only where it is none of them; `o.x` is the field `x` where
  `x` is a field, and otherwise a member of the value `o` names. So the alias may be a field's or a
  `let`'s name: in `from orders status where status.Length > 3 && status.id > 1`, `status.Length` is the
  field's length and `status.id` the field `id`. Then any number of clauses in any order, each applied
  where it is written, as a call of its own:

  | Clause | Does |
  | --- | --- |
  | `where <condition>` | keeps the rows where the condition is true |
  | `let <name> = <value>` | adds a named value to the row |
  | `select <value> [as <name>], …` | replaces the row with these columns; after it only they can be named |
  | `order by <value> [asc \| desc] [nulls first \| nulls last], …` | sorts; a second `order by` sorts again; `orderby` is `order by`, `ascending` is `asc` and `descending` is `desc` |
  | `skip <count>`, `take <count>` | pages, where the query's paging belongs; a count is a number or a parameter |

- **`*`** — the projection of the last method — is an item of a `select` list like any other: it
  stands for the columns of the row as it stands, the entity's fields with Select, then the `let`s
  after the head, or the columns of the last `select`, then its `let`s. `select 1 as one, *, total` is one
  column, the fields, then `total`. It stands once in a list; `select *` alone returns the row as it is.
  A query with no `select` returns the same row, `let`s included: `from orders let t = total * 2` is
  `from orders let t = total * 2 select *`. A name the list writes itself wins over any column `*` would give — a
  field, a `let`, or a column of an earlier `select` — that column is left out, and the written one keeps its
  place. A field the rest of the text uses without the right it needs (`order by status` where `status` has no
  Sort) is not given by `*` either, and naming it later is refused as a field the model does not have.
  A column that is not a name still needs `as`. `*` stands alone: not `o.*`, not `* as x`.
- **Values**: the entity's fields, by name or after the alias (`o.total`); names of `let`s and
  `select` columns; parameters `@name`; numbers (below);
  strings in `'…'` or `"…"` with the escapes `\\`, `\'`, `\"` and `\uXXXX`; `true`, `false`, `null`;
  `timestamp '2026-01-01 10:00:00'` and `timestamptz '2026-01-01 10:00:00+02:00'`.
- **Numbers** are typed as C# types them, and computed as the provider translates them. Two typed
  values meet where C# converts one to the other implicitly: `int` to `long` to `decimal`, and `int`
  or `long` to `double`, which rounds a `long` past 2^53 as C# does; a `decimal` and a `double` do not
  meet (`total == score` is refused). A number alone is an `int`, then a `long`, and a `double` with a
  point or an exponent (`select 1.5` is a `double`). A number that meets a typed value takes its type,
  read as C# reads the number with that type's suffix: `total > 1.5` is `1.5m`, `1e-29` against a
  `decimal` is `0m`, `1e-400` against a `double` is 0, `9007199254740993` against a `double` is 2^53,
  and `qty == 1.0` compares integers. Taking the other side's type is the language's own rule — C#
  would refuse `decimalField == 1.5` (CS0019) — since the language has no suffixes. Only a number past
  the range of its type overflows (`QueryErrorCode.Overflow`): `1e30` against a `decimal`, `1e400`, and an
  integer past `long` that meets no `decimal` or `double`, which C# would make a `ulong` and the language
  refuses.
- **Operators**, at C#'s precedence: `*` `/` `%`, `+` `-`, the comparisons `==` `!=` `<` `<=` `>`
  `>=`, `&&`, `||`, and the unary `!` and `-`. `x [not] in (a, b)` (any values of the type of `x`, or
  none: `in ()` is `Contains` over an empty array, which the provider answers), `x [not] in @list`,
  `x [not] between a and b`, `x is [not] null`, `x [not] like p` (below). `!` binds as in C#,
  tighter than any binary operator; where C# and SQL's `NOT` would read a text differently — `!a == b`, `!flag is null` —
  the text is refused and asks for `!(a == b)` or `(!a) == b`.
- **Members**: `Length`, `Contains(s)`, `StartsWith(s)`, `EndsWith(s)`, `ToUpper()`, `ToLower()`,
  `Trim()` of a string; `Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, `Date` of a timestamp. The
  string may be any string, a literal or a `let` too; what a provider cannot compute it refuses itself.
  A member is the member itself, and of a null, or with a null, it is what the provider computes: SQL
  reads `shipped.Month` of a null as null and a test of a null as not true; LINQ to Objects throws, as C#
  does.
- **Aggregates**, in a `select` whose columns are all aggregates: `Count(*)`, `Count(x)` (the rows
  where `x` is not null), `Sum(x)`, `Avg(x)`, `Min(x)`, `Max(x)`. They aggregate every row at once,
  as a group by a constant, and what they give is the provider's: over no rows SQL's aggregates give
  one row, `Count` 0 and the others null, and LINQ to Objects and EF Core give no row; a `Sum` of
  nulls alone is null in SQL and 0 in LINQ to Objects and EF Core. `x` is any value, a constant too:
  `Sum(1)` counts the rows. An integer's average is a `double`. There is no `group by` yet.
- **Null** compares as in C#, not as in SQL: `x == null` tests for null, `x != 1` holds where `x` is
  null.
- **Words** of the language are words only where a name cannot stand, so a field may be called
  `order` or `select`; `null`, `true` and `false` are reserved. An alias written without `as` is
  never a word that starts a clause (`where`, `let`, `order`, `orderby`, `select`, `skip`, `take`, `join`, `left`, `on`)
  and never `in`; after `as` any name will do. Names and words ignore case.
  Comments are `--` to the end of the line and `/* … */`.
- A name declared and never used is reported in `Describe(text).Warnings` (`UnusedName`) and is
  not built into the query.

### `like`

`title like @pattern`, `title not like 'War%'` match a string against a pattern, at the
level of a comparison: `a like p && b > 1` is `(a like p) && (b > 1)`, and `a like p like q` is not a
text. Both sides are any string: a field, a `let`, a member of one, a literal or a parameter. What a
provider cannot compute it refuses itself; the language asks nothing of the rows.

The language has no LIKE of its own. The host says what `like` means, once, with its provider's own:

```csharp
builder.Like((s, p) => Sql.Like(s, p, '\\'));               // linq2db
builder.Like((s, p) => EF.Functions.Like(s, p, "\\"));      // EF Core
```

and `x like p` becomes that lambda's body with `x` and `p` in place of its parameters (`not like`, the
body under `!`). The wildcards (`%`, `_`, and SQL Server's `[…]`), the escape character, case,
accents and collation, and what a null does under `not like`, are the provider's and the database's;
the language reads nothing in the pattern. A model without `Like` refuses the operator with
`QueryErrorCode.Type`. A pattern is a string like any other: `MaxStringLength` bounds its length, and
nothing bounds the wildcards in it: a leading `%` reads every row, as `Contains` does.

The escape is the one the host's lambda names. A backslash is the usual one — without an `ESCAPE` SQLite
has no way to match a literal `%` — and is written doubled inside the language's strings
(`status like '100\\%'`), as it is in any of them; in a parameter's value it is written once.

**Do not pass raw user text as a pattern.** A pattern's wildcards are live wherever it comes from, a
parameter's value too: a user who types `%` or `_` gets every row, and a leading `%` makes the
database read them all. To find text a user typed, as text, write `title.Contains(@q)` (or
`StartsWith`, `EndsWith`), whose value the provider escapes. `like` is for patterns written as
patterns.

## Values

Parameters are passed by name, without the `@`, in a dictionary; names ignore case, and two values
whose names differ only in case are refused with `QueryErrorCode.Parameter`. A value is converted to the
parameter's type — the type of what it is compared with — as C# converts it implicitly, without
culture, or refused with `QueryErrorCode.Parameter`; what C# converts only explicitly, the host converts
before passing it:

| Parameter | Takes |
| --- | --- |
| `bool` | `bool` |
| `int` | `sbyte`, `byte`, `short`, `ushort`, `int` |
| `long` | those, `uint`, `long` |
| `decimal` | any integer, `ulong` too; `decimal` — not a `double` or a `float` |
| `double` | any integer, rounded past 2^53 as C# rounds it; `float`; a finite `double` — not a `decimal` |
| `string` | `string` |
| `DateTime` | `DateTime`; an ISO 8601 string without an offset, or with `Z` |
| `DateTimeOffset` | `DateTimeOffset`; a UTC `DateTime`; an ISO 8601 string with an offset or `Z` |
| `Guid` | `Guid`; a string in the `"D"` format |
| any other type | a value of that type |

A list after `in @list` is any enumerable but a string or a `byte[]`, each item converted the same
way. `null` is taken where the parameter may be null, and is passed as null: the provider compares it
(`id == @p` with a null is a comparison with a null). `Describe(text).Parameters` gives each
parameter's type, whether it is a list and whether it takes null.

A parameter has the type of the first place that types it, the text read from left to right: in
`where qty > @n && id < @n` it is an `int`, from `qty`. A later place that wants another type is
refused — `where qty > @n && total > @n` says that `@n` stands for an `int` and for a `decimal` — and
so is a parameter no place types, as in `where @a == @b`.

## Types outside the language

A member of a type that is not one of the nine — an enum, `DateOnly`, `byte[]`, a NodaTime type —
is a field like any other, reported as `QueryValueType.Other`. It is compared with a
field or a parameter of the same type (the operators its type has), tested with `in` and
`is null`, sorted, and taken by `Count`, `Min` and `Max`. `QueryData` returns it as itself.
Whether the provider can translate what the text does with it is the provider's to say.

## JSON

`QueryJsonRow` writes each row as an array in column order or as an object keyed by column name
(`QueryJsonFormat`):

```json
[1,"Ann \"A\" Lee",1250.50,"2026-11-01T09:30:00.0000000"]
{"id":1,"name":"Ann \"A\" Lee","total":1250.50,"created":"2026-11-01T09:30:00.0000000"}
```

`ToJsonAsync` puts the rows in one document, and the document says how it went in members of its
own, never by the shape of what it holds. Its first member is `status`, its last `result`:

```json
{"status":"started","columns":["id","name"],"rows":[[1,"Ann"],[2,"Bob"]],"count":2,"truncated":false,"result":"completed"}
```

The object form is the same document, its rows objects keyed by column name:

```json
{"status":"started","columns":["id","name"],"rows":[{"id":1,"name":"Ann"},{"id":2,"name":"Bob"}],"count":2,"truncated":false,"result":"completed"}
```

Where `MaxRows` left rows out, `truncated` says so:

```json
{"status":"started","columns":["id"],"rows":[[1],[2],…],"count":1000,"truncated":true,"result":"completed"}
```

A refused text or value is a document of its own, `QueryError.ToJson()`:

```json
{"status":"error","error":{"code":"UnknownName","message":"Unknown name `totl`.","position":21}}
```

- `status` is `"started"` — the text was accepted and its rows follow — or `"error"` — nothing was
  read, and the document holds the `error` alone. `result` is `"completed"` where every row was
  read; a document without `result` was cut off on its way. `ToJsonAsync` writes its document
  whole or not at all: a failure while it reads the rows fails its task, so `"failed"`, the other
  `result`, is kept for a writer that sends the rows as it reads them.
- `columns` is there in both forms, so a client knows the columns of a result with no rows.
  `count` is the number of rows in `rows`.
- `truncated` is true only where `MaxRows` cut the result: `ToJsonAsync` reads one row past the
  bound to tell, and drops it. That extra row is formatted like the others, so a host `Format<T>`
  that throws on it fails the document, though the row is not written. A `take` of the text is what
  was asked for, not a cut. With `MaxRows` null it is always false.
- `warnings`, after `columns`, only where the text has any:
  ``"warnings":[{"code":"UnusedName","message":"`x` is never used.","position":19}]``. A warning is a
  hint, not a status.
- `error.code` is the name of the `QueryErrorCode`. `position` is the zero-based offset in the text, in
  UTF-16 code units as JavaScript counts them, and is left out where there is none. One more code is
  kept for JSON, `Failed`: a failure of the provider after the rows started, which no `QueryException`
  carries.
- The provider's own exceptions — a timeout, a lost connection, a format that threw — are not
  written: `ToJsonAsync` passes them on, and their text, which may name tables or show SQL, never
  enters a document. What the host answers with is the host's.
- A client skips members it does not know, so that members can be added without a version.
- The document is not `application/problem+json`, whose `status` is a number. A host that wraps it
  in problem details puts it in a member of its own.

`Describe(text).ToJson()` describes a text in the same envelope: `status` first, `"started"`, and
`result` last, `"completed"`. A description reads no row, so it is whole when it is written, and
its `result` is always `"completed"`.

```json
{"status":"started","columns":[{"name":"id","type":"Int","nullable":false},{"name":"total","type":"Decimal","nullable":true}],"parameters":[{"name":"low","type":"Decimal","nullable":true,"list":false}],"fields":[{"entity":"Customers","name":"*"},{"entity":"Customers","name":"id"},{"entity":"Customers","name":"total"}],"result":"completed"}
```

A `type` is the name of the `QueryValueType`, `fields` follow the parameters (above), and `warnings` follow
the fields, before `result`, where there are any.

Values are written the same way everywhere:

- `bool` is `true`/`false`; numbers are culture-free; a `decimal` has the scale the provider read
  it with (`1250.50` from SQL Server's `decimal(10,2)`); a `long` past 2^53 is written exactly,
  which JavaScript cannot read exactly.
- A `double` is the shortest text that reads back the same value on .NET Core 3.0 and later, and
  seventeen digits on .NET Framework and other consumers of the netstandard2.0 build; `NaN`,
  `Infinity` and `-Infinity` are strings.
- `DateTime` and `DateTimeOffset` are ISO 8601 (`"O"`), a `Guid` is `"D"`, null is `null`.
- Strings escape `"`, `\` and the control characters (with `\n`-style short forms where JSON has
  them), U+2028 and U+2029, `<`, `>`, `&` and `'` (so the text is safe inside HTML), and a
  surrogate without its pair. Everything else is written as it is. The names and messages of a
  document are escaped the same way.
- A type outside the language prints as `ToString(null, CultureInfo.InvariantCulture)` where it is
  `IFormattable`, `ToString()` otherwise: an enum by its name, `DateOnly` as `01/02/2026`, `byte[]` as
  `System.Byte[]`.
- `Format<T>` overrides both: its result is printed as a JSON string, null as `null`. It is matched
  on the exact type (a format for `int` serves `int?`); `Nullable<T>`, `string`, `object`,
  interfaces and abstract types are refused. It runs inside the provider's reading of the rows,
  on whatever threads read them: keep it pure and thread-safe.

The JSON is written while the provider reads each row, from the values as it reads them, with no
boxing and no object between the reader and the text: one string a row. `Count()` and `Any()` may
follow `QueryJsonRow`; paging belongs in the query text (`skip`, `take`). A `Where` or an `OrderBy`
over the JSON text cannot be translated and throws, and `Distinct` or `Union` compare the columns the
provider reads, not the text.
`ToJsonAsync` reads through the provider's `IAsyncEnumerable` where it has one, and holds the whole
document in memory.

## Bounds

`QueryOptions` bounds the cost a text can choose. The bounds on the text — its length, nesting, depth,
operands, lists and columns — are counted on the text as written, before anything is looked up.
`MaxNodes` counts it once more as it expands: a name counts at every use, as the size of what it
names.

| Option | Default | Bounds |
| --- | ---: | --- |
| `MaxTextLength` | 8192 | characters of text |
| `MaxSyntaxDepth` | 64 | nesting as written, brackets included |
| `MaxNodes` | 100 | parts of the query, each name counted as what it names |
| `MaxTreeDepth` | 32 | depth of one expression |
| `MaxArithmeticOperands` | 8 | operands of one arithmetic expression |
| `MaxInList` | 100 | values of one `in` list, written or passed |
| `MaxColumns` | 32 | columns of a `select` and of a result |
| `MaxRows` | 1000 | rows a query returns: a `Take` before the final projection; null for none. `ToJsonAsync` takes one more to tell `truncated` |
| `MaxSkip` | 10000 | rows all the `skip`s of a text pass over together |
| `MaxStringLength` | 4096 | characters of one string, literal or value |
| `MaxParameterBytes` | 16384 | bytes of all the values of one call |

The bounds limit the size of what reaches the provider, not the time the database takes: the
command timeout and cancellation are the host's.

## Errors

`QueryException.Error` has a `Code`, a `Message` for whoever wrote the text, and a `Position` in it.

| Code | When |
| --- | --- |
| `Syntax` | the text is not a query |
| `UnknownName` | a name the model does not have, or a field where it may not be named |
| `Type` | a value of the wrong type where it stands, an operator its type does not have |
| `Limit` | a bound of `QueryOptions` |
| `Parameter` | a value missing, of a type that does not convert, or too large |
| `DivisionByZero`, `Overflow` | arithmetic of literals and parameters, computed before the query runs; `Overflow` also for a number past the range of its type |

Anything else — a timeout, a database error, a value the provider cannot read, an exception from
a format — is the provider's or the host's own exception. `Error.ToJson()` is the refusal as a JSON
document (see JSON above).

## Providers

- **SQLite** keeps no scale for a `decimal` (`1250.5`, not `1250.50`), compares a stored `decimal`
  with a computed one in its own way, and loses the offset of a `DateTimeOffset`.
- A row of strings only is written over a second read of its first string, which costs a string a
  row; any column of a value type avoids it.
- **`like`** is the provider's LIKE as the host's lambda calls it. Under linq2db, `not like` adds no
  `IS NULL`: a null is in neither `x like p` nor `x not like p`, where `x != 'a'` holds for it. SQL
  Server reads `[…]` in a pattern as a class of characters and SQLite as the characters themselves;
  SQLite ignores the case of ASCII letters only; whether `é` matches `e` is the collation's.
- `x in @list` is written by linq2db as a list of literals: one cached query, but a new SQL text,
  and a new plan in the database, for each set of values.
- linq2db (SQLite, SQL Server), EF Core (SQLite) and LINQ to Objects are tested. EF Core evaluates
  the closed parts of a projection ahead of the rows, and the JSON writer is still called a row at
  a time; its `like` is `EF.Functions.Like(s, p, "\\")`. EF Core over SQLite keeps a `decimal` as
  text, so its scale is the text's.
