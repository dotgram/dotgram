---
name: dotgram-query-language
description: Let users or clients query a .NET application's data with untrusted query text, safely, through DotGram.QueryLanguage — QueryModelBuilder declares the entities and fields a text may name and where, QueryModel.QueryData, QueryJsonRow, ToJsonAsync, QueryRows and Describe turn a text into an IQueryable the host's LINQ provider (linq2db) runs. Use when a project references the DotGram.QueryLanguage package, or when asked to expose filtering, sorting and paging over a database to API clients or end users without letting them write SQL or C#. Not a SQL dialect, not a general expression language, and not an executor: the host runs the query.
---

# DotGram.QueryLanguage

A text such as `from orders where total > @min order by created desc take 20 select id, total` is
read, checked against a model the host declared, and turned into an `IQueryable` over the host's
own source. Everything public is in the `DotGram.QueryLanguage` namespace. The library opens no
connection and runs nothing; the host executes what it returns.

The [README][readme] is the overview and the [query language page][page] the reference. This is
the order to decide things in, and the mistakes that are easy to make.

[readme]: https://github.com/dotgram/dotgram/tree/main/src/DotGram.QueryLanguage
[page]: https://github.com/dotgram/dotgram/blob/main/docs/query-language.md

## 1. Declare the model once

```csharp
using DotGram.QueryLanguage;

var builder = new QueryModelBuilder<AppDb>();

builder.Entity("orders", db => db.Orders.Where(o => o.TenantId == db.TenantId))
    .Column("id",      o => o.Id)
    .Column("status",  o => o.Status)
    .Column("total",   o => o.Total)
    .Column("created", o => o.Created)
    .Column("margin",  o => o.Margin, QueryUse.Filter);

QueryModel<AppDb> model = builder.Build();
```

- **Build once, at startup**, and keep the model: it is immutable and thread-safe, and it caches
  what each text binds to. Building one per request repeats all of that.
- **The source is the security policy.** Put the tenant, soft-delete and permission filters in
  the `Func` passed to `Entity`. It is called with the context on every query; a text can only
  narrow what it returns. Never rely on the text to filter by tenant.
- `Entity(db => db.Orders)` without a name takes the member's name and accepts only a bare member
  of the context; anything else needs a name: `Entity("orders", db => …)`.
- **`Column` exposes one mapped member** of a value type, `string` or `byte[]`; a navigation or a
  collection is refused — expose the members of it the text may name. It is a direct member read: for a
  computed value or one from related rows, project it in the entity's source
  (`db => db.Orders.Select(o => new { o.Id, Lines = db.Lines.Count(l => l.OrderId == o.Id) })`) and
  declare the projection's member. `use` null means `Select | Filter | Sort` and never
  more. Narrow it where a value must not be returned (`QueryUse.Filter`) — but `Filter` and `Sort`
  still disclose a value by comparison and order. A field nobody may learn is simply not declared.
- A field used where its `QueryUse` does not allow it is reported exactly as an unknown name: same
  code, message and position. Do not "improve" that error on the host side.
- Names are matched ignoring case, and must be `[A-Za-z_][A-Za-z0-9_]*`; `null`, `true` and `false`
  are not names. Conflicts and bad members throw `ArgumentException` from `Build` or the call.
- `builder.Like((s, p) => Sql.Like(s, p, '\\'))` (linq2db; EF Core `EF.Functions.Like(s, p, "\\")`)
  says what `x like p` means: that body with the two strings in place of `s` and `p`. Without it
  the model refuses `like`. Pattern, wildcards, escape, case and collation are the database's.
- `QueryOptions` (passed to `Build`) bounds texts. Leave the defaults unless there is a reason; set
  `MaxRows` to what one response may carry.

## 2. Pick the method

```csharp
IQueryable<object?[]> data = model.QueryData(db, text, values);          // values in column order
IQueryable<string>    rows = model.QueryJsonRow(db, text, values);       // one JSON text a row
string                doc  = await model.ToJsonAsync(db, text, values, cancellationToken: ct);
QueryInfo           info = model.Describe(text);                       // columns, parameters, fields, warnings
IQueryable<Order>     page = model.QueryRows<Order>(db, filter, values)  // the entity's rows: the host orders and pages
    .OrderBy(o => o.Total).ThenBy(o => o.Id).Skip(skip).Take(take);
```

- **Nothing runs until the host enumerates.** `QueryData` and `QueryJsonRow` return the provider's
  `IQueryable`: use `ToList()`, linq2db's `ToListAsync()`, or `await foreach`.
- `ToJsonAsync` gives
  `{"status":"started","columns":[…],"rows":[[…],…],"count":N,"truncated":false,"result":"completed"}`,
  the rows as arrays (`QueryJsonFormat.Array`, the default) or objects (`QueryJsonFormat.Object`), and holds
  the whole document in memory. For large results stream `QueryJsonRow`.
- Read the status from the document, not from its shape: `status` first, `result` last (a document
  without it was cut off), `truncated: true` where `MaxRows` left rows out. An empty `rows` is just
  an empty result.
- **Do not add `Where`, `OrderBy` or paging over the returned `IQueryable`.** Filters and orders over
  the JSON text cannot be translated and throw; paging belongs in the text (`skip`, `take`).
  `Count()` and `Any()` are fine. The one exception is `QueryRows<T>`: it returns the entity's rows (a
  `select` in its text is refused; `order by`, `skip` and `take` are kept), and the host appends the order
  and the page — a unique key last, `Skip` before `Take`, both from variables (a parameter on every
  provider), bounded by the host, since `MaxRows` does not reach them nor `MaxSkip` the host's `Skip`. The
  host's `OrderBy` replaces the author's order, its `Take` over the author's `take` gives the smaller of
  the two, and its `Skip` skips on from the author's `skip`.

## 3. Pass values, not text

Parameters are written `@name` in the text and passed by name without the `@`:

```csharp
var values = new Dictionary<string, object?> { ["min"] = 100, ["statuses"] = new[] { "paid", "new" } };

var rows = model.QueryData(db, "from orders where total > @min && status in @statuses select id", values).ToList();
```

- **Never splice user values into the text.** The value of a parameter is a parameter of the SQL.
- A value converts to the parameter's type as C# converts it implicitly, without culture: a narrower
  integer for an `int`, any integer for a `long` (but a `ulong`), a `decimal` or any integer for a
  `decimal`, a `double`, a `float` or any integer for a `double`; an ISO 8601 string for a `DateTime`,
  a `"D"` string for a `Guid`. Never a `double` for a `decimal` or back, never a `long` for an `int`.
  Anything else is `QueryErrorCode.Parameter`.
- From JSON, read each number as its parameter's type, from `Describe(text).Parameters` (the README's
  `Read`): a JSON number has no type of its own, and the library converts only as C# does implicitly.
- A list for `in @list` is any enumerable except a string or a `byte[]`, at most `MaxInList` long.
- `Describe(text).Parameters` says each parameter's type, whether it is a list and whether it
  takes null — for building a form, not needed for a call.

## 4. Handle errors in two kinds

```csharp
try
{
    return Results.Text(await model.ToJsonAsync(db, text, values, cancellationToken: ct), "application/json");
}
catch (QueryException e)          // the text or a value: the client's error
{
    return Results.Text(e.Error.ToJson(), "application/json", statusCode: 400);
}
```

- `QueryException` carries `Error.Code` (`Syntax`, `UnknownName`, `Type`, `Limit`, `Parameter`,
  `DivisionByZero`, `Overflow`), a message meant for whoever wrote the text, and the position in it.
  `Error.ToJson()` is `{"status":"error","error":{"code":"…","message":"…","position":N}}`.
- Everything else — a timeout, a database error, a value the provider cannot read, a host format
  that throws — is the provider's or the host's exception and is not the client's fault.
- `Describe(text).Fields` lists what the query reads when it runs, to tell which data changes can change
  the result: first the entity's rows (`Name` `*`, `IsRows`: rows added or removed, not every column), then
  the fields its columns, filters and sorts read. What only the entity's source reads is not listed.
- `DescribeRows(text)` is `Describe` for a text passed to `QueryRows`: no columns, and `Fields` holds only what
  its clauses read; what the host reads or orders the rows by is the host's to track.
- `Describe(text).Warnings` lists names declared and never used (`UnusedName`); they never stop a query.

## 5. What the language says

- The head is `from <entity> [[as] alias]` or `from <alias> in <entity>`; the three spellings mean the same, and
  every source has a name: its alias or the entity's name. A name alone is a `let`, a column or a field
  before it is the source; `o.x` is the field `x` where `x` is a field, else a member of the value `o`. `orderby` is `order by`, `ascending` is `asc`,
  `descending` is `desc`. Then any number of `where`, `let n = …`, `select`, `order by`, `skip`, `take`,
  in any order; each is applied where it is written. `select` replaces the row: after it, only its
  columns can be named. `*` in the list is the projection of the last method (the row's columns, once);
  a column written by name wins over the column of the same name that `*` would give. Without a `select` the row is returned as `select *` gives it, `let`s included.
- C# operators: `==` `!=` `<` `<=` `>` `>=` `&&` `||` `!` `+` `-` `*` `/` `%`; and `in (…)`, `in @list`,
  `between … and …`, `is [not] null`, `like` (the host's LIKE, above), each with `not`. Write
  `!(a == b)` or `(!a) == b`: `!a == b` without brackets is refused.
- Strings in `'…'` or `"…"`, escapes `\\`, `\'`, `\"`, `\uXXXX`; `timestamp '2026-01-01 10:00'`,
  `timestamptz '…+02:00'`. Comments `--` and `/* */`.
- Members: `Length`, `Contains`, `StartsWith`, `EndsWith`, `ToUpper()`, `ToLower()`, `Trim()` on
  strings, which may be literals too; `Year` … `Second`, `Date` on dates. A member of a null is what
  the provider computes: null in SQL; LINQ to Objects throws.
- Aggregates over all rows in a `select` whose columns are all aggregates: `Count(*)`, `Count(x)`,
  `Sum`, `Avg`, `Min`, `Max` of any value, a constant too. What no rows give is the provider's: SQL one
  row with `Count` 0, LINQ to Objects and EF Core none. No `group by`, `join` or `distinct` yet.
- Null compares as in C#, not as in SQL: `x == null` tests for null, and `x != 1` holds where `x` is null.

## 6. Types and formats

- `bool`, `int`, `long`, `decimal`, `double`, `string`, `DateTime`, `DateTimeOffset`, `Guid` (and
  nullable) are the language's types. Members of other types (enums, `DateOnly`, `byte[]`, NodaTime)
  are fields too: compared with a parameter of the same type, sorted, returned as themselves by
  `QueryData`, printed by `ToString()` in JSON.
- `builder.Format<T>(Func<T, string?>)` prints a type as a JSON string, ahead of the built-in
  print: register one for `byte[]` (Base64), NodaTime types and anything whose `ToString` is not
  what clients want. Exact type only — `Format<int?>`, `Format<string>`, `Format<object>` and
  interfaces are refused — and keep it pure: it runs inside the provider's reading of the rows.
- Whether a string may be null comes from the host's nullable annotations.

## 7. Mistakes worth avoiding

- Putting the tenant filter in the text, or in a `where` the host appends to the result.
- Building a model per request.
- Exposing a field with `Filter` "to hide it": it is disclosed by comparisons.
- Catching `Exception` and returning it to the client: only `QueryException` is the client's.
- Expecting `ToJsonAsync` to bound memory: `MaxRows` bounds rows, not their size.
- Passing raw user text as a `like` pattern: its `%` and `_` are wildcards. Search for what a user
  typed with `x.Contains(@q)`, which the provider escapes; `like` is for patterns.
- Expecting EF Core to behave like linq2db: linq2db (SQLite, SQL Server), EF Core (SQLite) and
  LINQ to Objects are tested, and the providers differ where the reference says so.
