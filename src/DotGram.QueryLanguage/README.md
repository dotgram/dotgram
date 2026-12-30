<!--
  Agents: the skill for this package is skills/dotgram-query-language/SKILL.md in the package
  directory — what the host declares, what a text may say, what the host still owns. Read it before
  writing code against the package.
-->
# DotGram.QueryLanguage

A small query language for text you do not trust. A query names only the entities and fields
the host exposes, each only where the host allows it, and becomes an `IQueryable` that the
host's own LINQ provider runs. The library never opens a connection.

![A query as plain text goes from a client in any language, over HTTP or any transport, to the server, which checks it against the model and hands an IQueryable to the host's LINQ provider](https://raw.githubusercontent.com/dotgram/dotgram/main/docs/images/ql-flow.svg)

```text
from orders
where status in @statuses && total >= @min
order by created desc, id
take 20
select id, total, created
```

Declare what may be queried, once:

```csharp
var builder = new QueryModelBuilder<AppDb>();

builder.Entity("orders", db => db.Orders.Where(o => o.TenantId == db.TenantId))   // the policy lives here
    .Column("id",      o => o.Id)
    .Column("status",  o => o.Status)
    .Column("total",   o => o.Total)
    .Column("created", o => o.Created)
    .Column("margin",  o => o.Margin, QueryUse.Filter);   // may be tested in `where`, never returned

var model = builder.Build();   // immutable, thread-safe: keep one
```

Then run what somebody typed:

```csharp
var json = await model.ToJsonAsync(db, "from orders where total > 100 order by total desc take 2 select id, total");

// {"status":"started","columns":["id","total"],"rows":[[3,250.00],[1,120.50]],"count":2,"truncated":false,"result":"completed"}
```

The document says how it went in its own members: `status` first (`"started"`, or `"error"` for a
refusal), `result` last (`"completed"`; a document without it was cut off), and `truncated` where
`MaxRows` left rows out.

`QueryData` returns the rows as `object?[]`, `QueryJsonRow` as one JSON string a row, and
`Describe` says what a text returns, needs and reads without running it: `Fields` lists the fields the
query reads, after an entry `*` for the entity's rows themselves (rows added or removed, not "every
column" as in SQL). The `Query…` methods return an
`IQueryable` the host executes: synchronously, with `ToListAsync`, or row by row.
`QueryRows<T>` takes a text without a `select` and returns the entity's own rows, for the host to
order and page itself (an `order by`, `skip` or `take` the text wrote stays); `DescribeRows` says what such a
text needs and reads; what that leaves to the host is in the
[reference](https://github.com/dotgram/dotgram/blob/main/docs/query-language.md).

## A web endpoint

The usual shape: text and values come in as JSON, the result goes out as JSON, and a refused
text is the client's error, answered with a JSON document of the same kind.

```csharp
app.MapPost("/query", async (QueryRequest request, AppDb db, CancellationToken cancellationToken) =>
{
    try
    {
        var values = Values(model.Describe(request.Text), request.Values);

        return Results.Text(await model.ToJsonAsync(db, request.Text, values, cancellationToken: cancellationToken), "application/json");
    }
    catch (QueryException e)
    {
        // {"status":"error","error":{"code":"UnknownName","message":"Unknown name `price`.","position":18}}
        return Results.Text(e.Error.ToJson(), "application/json", statusCode: 400);
    }
});

record QueryRequest(string Text, Dictionary<string, JsonElement>? Values);

// The values as the text's parameters take them. A JSON number has no type of its own, and the
// library converts a value only as C# does implicitly (an int to a long, never a long to an int), so
// each number is read as its parameter's type; one that is not a value of it is refused by the call.
static Dictionary<string, object?>? Values(QueryInfo info, Dictionary<string, JsonElement>? given)
{
    return given?.ToDictionary(v => v.Key, v => Read(v.Value, info.Parameters.FirstOrDefault(p => string.Equals(p.Name, v.Key, StringComparison.OrdinalIgnoreCase))?.Type));
}

static object? Read(JsonElement value, QueryValueType? type)
{
    switch (value.ValueKind)
    {
        case JsonValueKind.Number:
            return type switch
            {
                QueryValueType.Int     => value.TryGetInt32(out var small)   ? small : (object)value.GetDouble(),
                QueryValueType.Long    => value.TryGetInt64(out var large)   ? large : (object)value.GetDouble(),
                QueryValueType.Decimal => value.TryGetDecimal(out var exact) ? exact : (object)value.GetDouble(),
                _              => value.GetDouble(),
            };

        case JsonValueKind.String: return value.GetString();
        case JsonValueKind.True:   return true;
        case JsonValueKind.False:  return false;
        case JsonValueKind.Array:  return value.EnumerateArray().Select(item => Read(item, type)).ToList();
        default:                   return null;
    }
}
```

## Patterns

`like` and `not like` are the database's own LIKE, which the host names once:

```csharp
builder.Like((s, p) => Sql.Like(s, p, '\\'));   // linq2db; EF Core: EF.Functions.Like(s, p, "\\")
```

```text
from orders where status like @pattern && status not like 'test%'
```

The language reads nothing in the pattern: wildcards, the escape, case and collation are the
database's. A model without `Like` refuses the operator. **Do not pass raw user text as a pattern**:
its `%` and `_` are wildcards there. To find what a user typed, as text, write `status.Contains(@q)`,
which the provider escapes.

## What the host still owns

The library decides what a text may *name*; everything about *running* it stays with the host.

1. **Whose rows.** The entity's source is the policy: `db => db.Orders.Where(o => o.TenantId == db.TenantId)`.
   It is called with the context on every query, and a text cannot get around it.
2. **What each field discloses.** `QueryUse.Filter` and `QueryUse.Sort` disclose a value as surely as
   `Select` does, by comparison and by order. A field nobody may learn is not exposed at all. A field
   used where it is not allowed is reported exactly as one the model does not have.
3. **Time.** The command timeout, cancellation, and how often a client may ask are the host's.
   `QueryOptions` bounds the size of a text and of the tree it becomes, not the time the database takes.
4. **Size.** `MaxRows` (1000) bounds the rows; nothing bounds the size of the values in them.
   `ToJsonAsync` holds the whole document in memory — stream `QueryJsonRow` for large results. Paging
   belongs in the text (`skip`, `take`).
5. **The provider's errors.** A database error, a timeout or a value the provider cannot read comes
   out as the provider's own exception. Only `QueryException` is the text's fault.

## Types and formats

The nine types of the language — `bool`, `int`, `long`, `decimal`, `double`, `string`, `DateTime`,
`DateTimeOffset`, `Guid`, nullable or not — are printed in JSON as JSON: numbers culture-free,
`decimal` with the scale the provider read, dates in ISO 8601 (`"O"`), `NaN` and the infinities as
strings. A member of any other value type (and `byte[]`) is an ordinary field: compared with a parameter of its own
type, sorted, returned as itself by `QueryData`, and printed in JSON by its invariant `ToString` — which
for `byte[]` is `"System.Byte[]"` and for `DateOnly` `"01/02/2026"`, not ISO 8601. Give such a type a format,
and override a built-in one the same way:

```csharp
var builder = new QueryModelBuilder<AppDb>()
    .Format<Instant>(i => InstantPattern.ExtendedIso.Format(i))   // NodaTime
    .Format<byte[]>(b => Convert.ToBase64String(b))
    .Format<DateTime>(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
```

A format runs inside the provider's reading of the rows, on many threads at once: keep it pure.

## More

The language, every bound, the JSON rules and the differences between providers are on
[the query language page](https://github.com/dotgram/dotgram/blob/main/docs/query-language.md).
Tested with linq2db over SQLite and SQL Server, with EF Core over SQLite, and over LINQ to Objects.

The package is built and tested with every change and is not yet published.
