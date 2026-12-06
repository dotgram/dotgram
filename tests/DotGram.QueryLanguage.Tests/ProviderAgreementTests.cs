using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

using LinqToDB;
using LinqToDB.Data;
using LinqToDB.Mapping;

#if NET10_0_OR_GREATER
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.Internal;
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

	// EF1001: EntityQueryProvider and IQueryCompiler are EF Core's internal API. A provider derived from it is what a
	// library over EF Core may ship, and the subclass is the point of the test.
#pragma warning disable EF1001
	/// <summary>A provider of its own over EF Core's, as a library over EF Core may make one.</summary>
	sealed class DerivedProvider(IQueryCompiler compiler) : EntityQueryProvider(compiler);

	/// <summary>The EF Core rows read through a provider derived from EF Core's.</summary>
	public Edges Derived()
	{
		var store = new Store(_options);

		lock (_stores)
			_stores.Add(store);

		var compiler = store.GetService<IQueryCompiler>();

		return new Edges(new DerivedProvider(compiler).CreateQuery<Edge>(store.Edges.AsNoTracking().Expression));
	}
#pragma warning restore EF1001
#endif

	/// <summary>The rows of <paramref name="provider"/> read through a provider that wraps its provider, as LinqKit's does.</summary>
	public Edges Wrapped(string provider)
	{
		var rows = Get(provider).Rows;

		return new Edges(new Wrapper<Edge>(rows, new WrappingProvider(rows.Provider)));
	}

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

	/// <summary>Which trees each provider is given for a group of no rows: told apart in one place, by the provider alone.</summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void EachProviderIsToldApartByItsProviderAlone(string provider)
	{
		var expected = provider switch
		{
			"Memory"  => Translator.ProviderFamily.InMemory,
			"linq2db" => Translator.ProviderFamily.Sql,
			_         => Translator.ProviderFamily.EntityFramework,
		};

		Assert.Equal(expected, Translator.FamilyOf(databases.Get(provider).Rows.Provider));

		// A provider that wraps another is not the provider it wraps: it is read as SQL reads a group of no rows.
		Assert.Equal(Translator.ProviderFamily.Sql, Translator.FamilyOf(databases.Wrapped(provider).Rows.Provider));
	}

#if NET10_0_OR_GREATER
	/// <summary>A provider derived from EF Core's is EF Core: its aggregates of no rows are one row, and the query goes on.</summary>
	[Fact]
	public void AProviderDerivedFromEntityFrameworksIsEntityFrameworks()
	{
		var edges = databases.Derived();

		Assert.Equal("DerivedProvider", edges.Rows.Provider.GetType().Name);
		Assert.Equal(Translator.ProviderFamily.EntityFramework, Translator.FamilyOf(edges.Rows.Provider));
		Assert.Equal(Rows([0, null]), Model.QueryData(edges, "from edges where id > 100 select Count(*) as c, Sum(id) as s").ToList());
		Assert.Equal(Rows([1]), Model.QueryData(edges, "from edges where id > 100 select Count(*) as c where c == 0 select c + 1 as d").ToList());
	}
#endif

	/// <summary>
	/// What a wrapping provider gets: the tree SQL reads, without a row made for no group. Over linq2db that is the
	/// row; over LINQ to Objects and EF Core, which make no group of no rows, it is no row at all. Rows there are
	/// read as everywhere.
	/// </summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AWrappingProviderGetsTheTreeSqlReads(string provider)
	{
		var edges = databases.Wrapped(provider);
		var none  = Model.QueryData(edges, "from edges where id > 100 select Count(*) as c, Sum(id) as s").ToList();

		if (provider == "linq2db")
			Assert.Equal(Rows([0, null]), none);
		else
			Assert.Empty(none);

		Assert.Equal(Rows([3, 6]), Model.QueryData(edges, "from edges select Count(*) as c, Sum(id) as s").ToList());
		Assert.Equal(Rows([2], [3]), Model.QueryData(edges, "from edges where !text.Contains('b') order by id select id").ToList());
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void TheQueryGoesOnAfterItsAggregates(string provider)
	{
		Assert.Equal(Rows([1]), Run(provider, "from edges where id > 100 select Count(*) as c where c == 0 select c + 1 as d"));
		Assert.Empty(Run(provider, "from edges where id > 100 select Count(*) as c where c > 0"));
		Assert.Equal(Rows([3]), Run(provider, "from edges select Count(*) as c, Max(n) as m order by c take 1 select m"));
	}

	/// <summary>A number that is exactly an integer, however written, is an integer against an integer field.</summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AnIntegerWrittenWithAPointIsAnInteger(string provider)
	{
		Assert.Equal(Rows([1]), Run(provider, "from edges where n == 1.0 select id"));
		Assert.Equal(Rows([1]), Run(provider, "from edges where n == 1e0 select id"));
		Assert.Equal(Rows([1]), Run(provider, "from edges where n == 10e-1 select id"));
		Assert.Equal(Rows([2], [3]), Run(provider, "from edges where n > 1.00 order by id select id"));
		Assert.Empty(Run(provider, "from edges where n == 1.5 select id"));
	}

	/// <summary>A host's format of a selected column writes it on every provider, in both forms of the JSON.</summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AHostsFormatWritesItsColumn(string provider)
	{
		var model = Formatted("yyyy-MM-dd");

		Assert.Equal(["[1,\"2026-03-05\"]", "[2,null]", "[3,\"2026-04-01\"]"], model.QueryJsonRow(databases.Get(provider), "from edges order by id select id, when").ToList());
		Assert.Equal(["{\"when\":\"2026-03-05\",\"id\":1}"], model.QueryJsonRow(databases.Get(provider), "from edges where id == 1 select when, id", format: QlJsonFormat.Object).ToList());

		// Another model's format over the same text is that model's: a provider that caches the query by its shape
		// reads each call's formats, not the first call's.
		Assert.Equal(["[1,\"2026\"]"], Formatted("yyyy").QueryJsonRow(databases.Get(provider), "from edges where id == 1 select id, when").ToList());
		Assert.Equal(["[1,\"2026-03-05\"]"], model.QueryJsonRow(databases.Get(provider), "from edges where id == 1 select id, when").ToList());

		static QlModel<Edges> Formatted(string pattern)
		{
			var builder = new QlModelBuilder<Edges>();

			builder.Format<DateTime>(d => d.ToString(pattern, System.Globalization.CultureInfo.InvariantCulture));
			builder.Entity("edges", e => e.Rows)
				.Column("id",   e => e.Id)
				.Column("when", e => e.When);

			return builder.Build();
		}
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

/// <summary>A provider that hands every query to the one it wraps, as an expanding or logging wrapper does.</summary>
sealed class WrappingProvider(IQueryProvider inner) : IQueryProvider
{
	public IQueryable CreateQuery(Expression expression)
	{
		return inner.CreateQuery(expression);
	}

	public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
	{
		return inner.CreateQuery<TElement>(expression);
	}

	public object? Execute(Expression expression)
	{
		return inner.Execute(expression);
	}

	public TResult Execute<TResult>(Expression expression)
	{
		return inner.Execute<TResult>(expression);
	}
}

/// <summary>The rows of a query, under the provider that wraps its own.</summary>
sealed class Wrapper<T>(IQueryable<T> inner, IQueryProvider provider) : IQueryable<T>
{
	public Type           ElementType => inner.ElementType;
	public Expression     Expression  => inner.Expression;
	public IQueryProvider Provider    => provider;

	public IEnumerator<T> GetEnumerator()
	{
		return inner.GetEnumerator();
	}

	IEnumerator IEnumerable.GetEnumerator()
	{
		return GetEnumerator();
	}
}
