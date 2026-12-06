using System;
using System.Collections.Generic;
using System.Linq;

using LinqToDB;
using LinqToDB.Data;
using LinqToDB.Mapping;

#if NET10_0_OR_GREATER
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
#endif

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>A row with a null in every nullable field somewhere: the edges the providers must agree on.</summary>
[Table("Edges")]
public sealed class Edge
{
	[LinqToDB.Mapping.PrimaryKey] public int       Id   { get; set; }
	[Column, Nullable]            public string?   Text { get; set; }
	[Column, Nullable]            public DateTime? When { get; set; }
	[Column, Nullable]            public int?      Num  { get; set; }
	[Column, NotNull]             public int       N    { get; set; }

	public static Edge[] Rows()
	{
		return
		[
			new Edge { Id = 1, Text = "abc", When = new DateTime(2026, 3, 5), Num = 5,    N = 1 },
			new Edge { Id = 2, Text = null,  When = null,                     Num = null, N = 2 },
			new Edge { Id = 3, Text = "xyz", When = new DateTime(2026, 4, 1), Num = null, N = 3 },
		];
	}
}

/// <summary>The context of the edge rows.</summary>
public sealed class Edges(IQueryable<Edge> rows)
{
	public IQueryable<Edge> Rows { get; } = rows;
}

/// <summary>The three providers over the same rows: LINQ to Objects, linq2db over SQLite, EF Core over SQLite.</summary>
public sealed class EdgeDatabases : IDisposable
{
	readonly DataConnection _linq2db;

#if NET10_0_OR_GREATER
	sealed class Store(DbContextOptions<Store> options) : DbContext(options)
	{
		public DbSet<Edge> Edges => Set<Edge>();

		protected override void OnModelCreating(ModelBuilder modelBuilder)
		{
			modelBuilder.Entity<Edge>().ToTable("Edges").Property(e => e.Id).ValueGeneratedNever();
		}
	}

	readonly SqliteConnection        _connection;
	readonly DbContextOptions<Store> _options;
	readonly List<Store>             _stores = [];
#endif

	public EdgeDatabases()
	{
		_linq2db = new DataConnection(new DataOptions().UseSQLite("Data Source=:memory:"));

		_linq2db.CreateTable<Edge>();
		_linq2db.BulkCopy(Edge.Rows());

#if NET10_0_OR_GREATER
		_connection = new SqliteConnection("Data Source=:memory:");

		_connection.Open();

		_options = new DbContextOptionsBuilder<Store>().UseSqlite(_connection).Options;

		using var store = new Store(_options);

		store.Database.EnsureCreated();
		store.Edges.AddRange(Edge.Rows());
		store.SaveChanges();
#endif
	}

	public static IEnumerable<TheoryDataRow<string>> Providers()
	{
		yield return new TheoryDataRow<string>("Memory");
		yield return new TheoryDataRow<string>("linq2db");
#if NET10_0_OR_GREATER
		yield return new TheoryDataRow<string>("EF Core");
#endif
	}

	public Edges Get(string provider)
	{
		switch (provider)
		{
			case "Memory":
				return new Edges(Edge.Rows().AsQueryable());

			case "linq2db":
				return new Edges(_linq2db.GetTable<Edge>());

#if NET10_0_OR_GREATER
			case "EF Core":
			{
				var store = new Store(_options);

				lock (_stores)
					_stores.Add(store);

				return new Edges(store.Edges.AsNoTracking());
			}
#endif

			default:
				throw new ArgumentOutOfRangeException(nameof(provider));
		}
	}

	public void Dispose()
	{
		_linq2db.Dispose();

#if NET10_0_OR_GREATER
		foreach (var store in _stores)
			store.Dispose();

		_connection.Dispose();
#endif
	}
}

/// <summary>
/// The same edge texts on every provider: a null for a parameter, members of nulls, aggregates of no rows and of
/// nulls, an empty list, and a query that goes on after its aggregates. Each is described, built and read, and every
/// provider reads the same rows.
/// </summary>
public sealed class ProviderAgreementTests(EdgeDatabases databases) : IClassFixture<EdgeDatabases>
{
	static readonly QlModel<Edges> Model = Build();

	static QlModel<Edges> Build()
	{
		var builder = new QlModelBuilder<Edges>();

		builder.Entity("edges", e => e.Rows)
			.Column("id",   e => e.Id)
			.Column("text", e => e.Text)
			.Column("when", e => e.When)
			.Column("num",  e => e.Num)
			.Column("n",    e => e.N);

		return builder.Build();
	}

	List<object?[]> Run(string provider, string text, Dictionary<string, object?>? values = null)
	{
		Assert.NotNull(Model.Describe(text));

		var query = Model.QueryData(databases.Get(provider), text, values);

		return query.ToList();
	}

	static List<object?[]> Rows(params object?[][] rows)
	{
		return [.. rows];
	}

	static Dictionary<string, object?> Values(string name, object? value)
	{
		return new Dictionary<string, object?> { [name] = value };
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void ANullParameterComparesAsANull(string provider)
	{
		var parameter = Assert.Single(Model.Describe("from edges where id == @p select id").Parameters);

		Assert.True(parameter.IsNullable);

		Assert.Empty(Run(provider, "from edges where id == @p order by id select id", Values("p", null)));
		Assert.Equal(Rows([1], [2], [3]), Run(provider, "from edges where id != @p order by id select id", Values("p", null)));
		Assert.Equal(Rows([2]), Run(provider, "from edges where id == @p order by id select id", Values("p", 2)));
		Assert.Equal(Rows([2], [3]), Run(provider, "from edges where num == @p order by id select id", Values("p", null)));
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AMemberOfANullIsNullAndATestOfANullIsFalse(string provider)
	{
		Assert.Equal(
			Rows(
				[1, 3,    3,    "ABC", true],
				[2, null, null, null,  false],
				[3, 3,    4,    "XYZ", false]),
			Run(provider, "from edges order by id select id, text.Length as l, when.Month as m, text.ToUpper() as u, text.Contains('b') as c"));

		Assert.Equal(Rows([2], [3]), Run(provider, "from edges where !text.Contains('b') order by id select id"));
		Assert.Equal(Rows([2], [3]), Run(provider, "from edges where !text.StartsWith('a') order by id select id"));
		Assert.Equal(Rows([1]), Run(provider, "from edges where 'abcd'.Contains(text) order by id select id"));
		Assert.Equal(Rows([2], [3]), Run(provider, "from edges where !'abcd'.Contains(text) order by id select id"));
		Assert.Equal(Rows([3]), Run(provider, "from edges where when.Month > 3 order by id select id"));
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AggregatesOfNoRowsAndOfNullsAreCountsAndNulls(string provider)
	{
		Assert.Equal(Rows([0, null]), Run(provider, "from edges where id > 100 select Count(*) as c, Sum(id) as s"));
		Assert.Equal(Rows([0, 0, null, null, null, null]), Run(provider, "from edges where id > 100 select Count(*) as c, Count(num) as k, Sum(num) as s, Avg(num) as a, Min(text) as t, Max(when) as w"));
		Assert.Equal(Rows([2, 0, null, null, null]), Run(provider, "from edges where num is null select Count(*) as c, Count(num) as k, Sum(num) as s, Avg(num) as a, Max(num) as m"));
		Assert.Equal(Rows([3, 5, 6]), Run(provider, "from edges select Count(*) as c, Sum(num) as s, Sum(n) as t"));
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void TheQueryGoesOnAfterItsAggregates(string provider)
	{
		Assert.Equal(Rows([1]), Run(provider, "from edges where id > 100 select Count(*) as c where c == 0 select c + 1 as d"));
		Assert.Empty(Run(provider, "from edges where id > 100 select Count(*) as c where c > 0"));
		Assert.Equal(Rows([3]), Run(provider, "from edges select Count(*) as c, Max(n) as m order by c take 1 select m"));
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void ListsEmptyAndOfEitherNullability(string provider)
	{
		Assert.Empty(Run(provider, "from edges where id in @ids select id", Values("ids", Array.Empty<int>())));
		Assert.Equal(Rows([1], [2], [3]), Run(provider, "from edges where id not in @ids order by id select id", Values("ids", Array.Empty<int>())));
		Assert.Equal(Rows([1]), Run(provider, "from edges where n in @ids || num in @ids order by id select id", Values("ids", new[] { 1, 5 })));
		Assert.Equal(Rows([1], [3]), Run(provider, "from edges where num in @ids || n in @ids order by id select id", Values("ids", new[] { 5, 3 })));
	}
}
