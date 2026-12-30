#if NET10_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>
/// The same model and texts under EF Core over SQLite in memory: a provider that evaluates the closed parts of a
/// projection ahead of the rows, held to writing the JSON a row at a time all the same. EF Core 10 runs on .NET 10
/// alone, so these run on the net10.0 host only.
/// </summary>
public sealed class EntityFrameworkTests : IDisposable
{
	sealed class Store(DbContextOptions<Store> options) : DbContext(options)
	{
		public DbSet<Customer> Customers => Set<Customer>();

		protected override void OnModelCreating(ModelBuilder modelBuilder)
		{
			modelBuilder.Entity<Customer>().ToTable("Customers").Property(c => c.Id).ValueGeneratedNever();
		}
	}

	readonly SqliteConnection        _connection;
	readonly DbContextOptions<Store> _options;

	public EntityFrameworkTests()
	{
		_connection = new SqliteConnection("Data Source=:memory:");

		_connection.Open();

		_options = new DbContextOptionsBuilder<Store>().UseSqlite(_connection).Options;

		using var store = new Store(_options);

		store.Database.EnsureCreated();
		store.Customers.AddRange(Customer.Rows());
		store.SaveChanges();
	}

	public void Dispose()
	{
		_connection.Dispose();
	}

	/// <summary>A context of its own for each call, as a host has one a request; the rows are untracked, as a read's are.</summary>
	Crm Open(List<Store> opened)
	{
		var store = new Store(_options);

		opened.Add(store);

		return new Crm(store.Customers.AsNoTracking());
	}

	static QueryModel<Crm> Model(QueryOptions? options = null)
	{
		var builder = new QueryModelBuilder<Crm>();

		builder.Like((s, p) => EF.Functions.Like(s, p, "\\"));

		builder.Entity(c => c.Customers)
			.Column("id",      c => c.Id)
			.Column("name",    c => c.Name)
			.Column("total",   c => c.Total)
			.Column("created", c => c.Created);

		return builder.Build(options);
	}

	async Task<T> With<T>(Func<Crm, Task<T>> body)
	{
		var opened = new List<Store>();

		try
		{
			return await body(Open(opened));
		}
		finally
		{
			foreach (var store in opened)
				await store.DisposeAsync();
		}
	}

	static string Document(string rows, int count, bool truncated = false, string columns = "\"id\",\"name\"")
	{
		return "{\"status\":\"started\",\"columns\":[" + columns + "],\"rows\":[" + rows + "],\"count\":" + count + ",\"truncated\":" + (truncated ? "true" : "false") + ",\"result\":\"completed\"}";
	}

	[Fact]
	public async Task TheDocumentInBothForms()
	{
		var ct = TestContext.Current.CancellationToken;

		Assert.Equal(
			Document("""[1,"Ann \"A\" Lee"],[2,"C:\\temp\\x\n\u003Cb\u003E"],[3,"Пётр \u0026 Co"]""", 3),
			await With(c => Model().ToJsonAsync(c, "from customers order by id select id, name", cancellationToken: ct)));

		Assert.Equal(
			Document("""{"id":1,"name":"Ann \"A\" Lee"},{"id":2,"name":"C:\\temp\\x\n\u003Cb\u003E"},{"id":3,"name":"Пётр \u0026 Co"}""", 3),
			await With(c => Model().ToJsonAsync(c, "from customers order by id select id, name", format: QueryJsonFormat.Object, cancellationToken: ct)));

		Assert.Equal(Document("", 0), await With(c => Model().ToJsonAsync(c, "from customers where id > 100 select id, name", cancellationToken: ct)));
	}

	/// <summary>Each row is written from its own values: the writer is not evaluated once ahead of the rows.</summary>
	[Fact]
	public async Task EveryRowIsWrittenFromItsOwnValues()
	{
		var ct = TestContext.Current.CancellationToken;

		Assert.Equal(
			Document("""["Ann \"A\" Lee"],["C:\\temp\\x\n\u003Cb\u003E"],["Пётр \u0026 Co"]""", 3, columns: "\"name\""),
			await With(c => Model().ToJsonAsync(c, "from customers order by id select name", cancellationToken: ct)));

		Assert.Equal(
			Document("[1,2],[2,4],[3,6]", 3, columns: "\"id\",\"twice\""),
			await With(c => Model().ToJsonAsync(c, "from customers order by id let twice = id * 2 select id, twice", cancellationToken: ct)));

		var rows = await With(c => Task.FromResult(Model().QueryJsonRow(c, "from customers order by id select id, created").ToList()));

		Assert.Equal(["[1,\"2026-11-01T09:30:00.0000000\"]", "[2,\"2026-11-02T00:00:00.0000000\"]", "[3,\"2026-11-03T18:05:07.0000000\"]"], rows);

		// SQLite under EF Core keeps a decimal as text: the scale is the text's.
		Assert.Equal(
			Document("[1,1250.5],[2,null],[3,0.1]", 3, columns: "\"id\",\"total\""),
			await With(c => Model().ToJsonAsync(c, "from customers order by id select id, total", cancellationToken: ct)));
	}

	[Fact]
	public async Task TheRowsAreReadAsynchronously()
	{
		Assert.True(await With(c => Task.FromResult(Model().QueryJsonRow(c, "from customers") is IAsyncEnumerable<string>)));
	}

	[Fact]
	public async Task TheBoundCutsAndSaysSo()
	{
		var ct = TestContext.Current.CancellationToken;

		Assert.Equal(Document("[1],[2]", 2, truncated: true, columns: "\"id\""), await With(c => Model(new QueryOptions { MaxRows = 2 }).ToJsonAsync(c, "from customers order by id select id", cancellationToken: ct)));
		Assert.Equal(Document("[1],[2],[3]", 3, columns: "\"id\""), await With(c => Model(new QueryOptions { MaxRows = 3 }).ToJsonAsync(c, "from customers order by id select id", cancellationToken: ct)));
		Assert.Equal(Document("[1],[2],[3]", 3, columns: "\"id\""), await With(c => Model(new QueryOptions { MaxRows = int.MaxValue }).ToJsonAsync(c, "from customers order by id select id", cancellationToken: ct)));
	}

	[Fact]
	public async Task ParametersListsLikeAndAggregates()
	{
		var ct = TestContext.Current.CancellationToken;

		var values = new Dictionary<string, object?> { ["ids"] = new[] { 1, 3 }, ["low"] = 1 };

		Assert.Equal(Document("[1],[3]", 2, columns: "\"id\""), await With(c => Model().ToJsonAsync(c, "from customers where id in @ids order by id select id", values, cancellationToken: ct)));
		Assert.Equal(Document("[1]", 1, columns: "\"id\""), await With(c => Model().ToJsonAsync(c, "from customers where name like 'Ann%' && id >= @low select id", values, cancellationToken: ct)));
		Assert.Equal(Document("[2]", 1, columns: "\"id\""), await With(c => Model().ToJsonAsync(c, "from customers where name like 'C:\\\\\\\\%' select id", cancellationToken: ct)));
		Assert.Equal(Document("[3,3]", 1, columns: "\"c\",\"m\""), await With(c => Model().ToJsonAsync(c, "from customers select Count(*) as c, Max(id) as m", cancellationToken: ct)));
	}

	/// <summary>
	/// EF Core's aggregates of no rows: a group by a constant makes no group, so no row, where SQL's aggregates without
	/// a GROUP BY give one. Recorded as EF Core answers; the tree is the same on every provider.
	/// </summary>
	[Fact]
	public async Task AnAggregateOfNoRowsIsEntityFrameworksAnswer()
	{
		var ct = TestContext.Current.CancellationToken;

		Assert.Equal(Document("", 0, columns: "\"c\",\"t\",\"s\",\"m\""), await With(c => Model().ToJsonAsync(c, "from customers where id > 100 select Count(*) as c, Count(total) as t, Sum(total) as s, Max(id) as m", cancellationToken: ct)));
		Assert.Equal(Document("[3,3]", 1, columns: "\"c\",\"m\""), await With(c => Model().ToJsonAsync(c, "from customers select Count(*) as c, Max(id) as m where c > 0", cancellationToken: ct)));
	}

	[Fact]
	public async Task TheDataAndACountOverTheRows()
	{
		var data = await With(c => Task.FromResult(Model().QueryData(c, "from customers order by id select id, name").ToList()));

		Assert.Equal([1, 2, 3], data.Select(r => (int)r[0]!));

		Assert.Equal(3, await With(c => Task.FromResult(Model().QueryJsonRow(c, "from customers").Count())));
	}

	/// <summary>The text filters; EF Core translates the host's order and page after it into one statement.</summary>
	[Fact]
	public async Task TheHostOrdersAndPagesTheRowsTheTextKeeps()
	{
		var ct     = TestContext.Current.CancellationToken;
		var values = new Dictionary<string, object?> { ["low"] = 0 };
		var skip   = 1;
		var take   = 1;

		var page = await With(c => Model().QueryRows<Customer>(c, "from customers where id > @low", values)
			.OrderBy(x => x.Name)
			.ThenBy(x => x.Id)
			.Skip(skip)
			.Take(take)
			.Select(x => x.Id)
			.ToListAsync(ct));

		Assert.Equal([2], page);

		var named = await With(c => Model().QueryRows<Customer>(c, "from customers let n = name.Length where n > 9")
			.OrderByDescending(x => x.Created)
			.ThenBy(x => x.Id)
			.Select(x => x.Id)
			.ToListAsync(ct));

		Assert.Equal([2, 1], named);
	}

	/// <summary>
	/// The author's order and page are kept, and the host's calls after them compose as LINQ says: its Take gives the
	/// smaller of the two, its Skip skips on from the author's, its order sorts the rows the author's page kept. EF Core
	/// drops the author's order where the host orders again over no page: the host's keys alone, ties as they come.
	/// </summary>
	[Fact]
	public async Task TheHostsCallsComposeWithTheAuthors()
	{
		var ct = TestContext.Current.CancellationToken;

		Task<List<int>> Ids(string text, Func<IQueryable<Customer>, IQueryable<Customer>> host)
		{
			return With(c => host(Model().QueryRows<Customer>(c, text)).Select(x => x.Id).ToListAsync(ct));
		}

		Assert.Equal([3, 2],    await Ids("from customers order by id desc take 2", q => q));
		Assert.Equal([1],       await Ids("from customers order by id take 2", q => q.Take(1)));
		Assert.Equal([1, 2],    await Ids("from customers order by id take 2", q => q.Take(5)));
		Assert.Equal([3],       await Ids("from customers order by id skip 1", q => q.Skip(1)));
		Assert.Equal([2],       await Ids("from customers order by id take 2", q => q.Skip(1).Take(5)));
		Assert.Equal([2, 3],    await Ids("from customers order by id desc take 2", q => q.OrderBy(x => x.Id)));
		Assert.Equal([1, 2, 3], await Ids("from customers order by id desc", q => q.OrderBy(x => x.Id)));

		var sql = await With(c => Task.FromResult(Model().QueryRows<Customer>(c, "from customers order by id desc").OrderBy(x => x.Name).ToQueryString()));

		Assert.DoesNotContain("DESC", sql, StringComparison.Ordinal);
	}

	/// <summary>
	/// EF Core 10 makes a parameter of a page however the host writes it, from variables or as literals: one statement
	/// for every page. The reference says so; a provider that does not is why it advises variables.
	/// </summary>
	[Fact]
	public async Task APageIsAParameterOfTheStatementWrittenEitherWay()
	{
		var skip = 1;
		var take = 2;

		var variables = await With(c => Task.FromResult(Model().QueryRows<Customer>(c, "from customers where id > 0")
			.OrderBy(x => x.Id)
			.Skip(skip)
			.Take(take)
			.ToQueryString()));

		var literals = await With(c => Task.FromResult(Model().QueryRows<Customer>(c, "from customers where id > 0")
			.OrderBy(x => x.Id)
			.Skip(40)
			.Take(20)
			.ToQueryString()));

		Assert.Matches(@"LIMIT @\w+ OFFSET @\w+", variables);
		Assert.Matches(@"LIMIT @\w+ OFFSET @\w+", literals);
		Assert.DoesNotContain("40", literals[literals.IndexOf("SELECT", StringComparison.Ordinal)..], StringComparison.Ordinal);
	}
}
#endif
