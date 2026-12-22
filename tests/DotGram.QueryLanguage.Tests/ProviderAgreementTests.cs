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
	[Column, NotNull]             public long      Big  { get; set; }
	[Column, NotNull]             public double    Rate { get; set; }

	public static Edge[] Rows()
	{
		return
		[
			new Edge { Id = 1, Text = "abc", When = new DateTime(2026, 3, 5), Num = 5,    N = 1, Big = 1,                Rate = 1.0 },
			new Edge { Id = 2, Text = null,  When = null,                     Num = null, N = 2, Big = 2,                Rate = 2.5 },
			new Edge { Id = 3, Text = "xyz", When = new DateTime(2026, 4, 1), Num = null, N = 3, Big = 9007199254740993, Rate = 9007199254740992.0 },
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
	static readonly QueryModel<Edges> Model = Build();

	static QueryModel<Edges> Build()
	{
		var builder = new QueryModelBuilder<Edges>();

		builder.Entity("edges", e => e.Rows)
			.Column("id",   e => e.Id)
			.Column("text", e => e.Text)
			.Column("when", e => e.When)
			.Column("num",  e => e.Num)
			.Column("n",    e => e.N)
			.Column("big",  e => e.Big)
			.Column("rate", e => e.Rate);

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

	/// <summary>What <paramref name="provider"/> answers to a text: its rows, or the exception it throws.</summary>
	string Answer(string provider, string text, Dictionary<string, object?>? values = null)
	{
		return Answer(databases.Get(provider), text, values);
	}

	static string Answer(Edges edges, string text, Dictionary<string, object?>? values = null)
	{
		try
		{
			var rows = Model.QueryData(edges, text, values).ToList();

			return "[" + string.Join(",", rows.Select(r => "[" + string.Join(",", r.Select(v => v switch { null => "null", bool b => b ? "true" : "false", _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) })) + "]")) + "]";
		}
		catch (Exception e)
		{
			return "throws " + e.GetType().Name;
		}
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

	/// <summary>
	/// A member is the plain member access, and of a null it is what the provider computes: LINQ to Objects throws as
	/// C# does, SQL reads null, and a test of a null is not true. linq2db cannot read the bool a null makes in a
	/// projection, where EF Core reads false. Recorded here, not decided.
	/// </summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AMemberOfANullIsWhatTheProviderComputes(string provider)
	{
		(string Text, string Memory, string Linq2db, string EntityFramework)[] cases =
		[
			("from edges order by id select id, text.Length as l",                "throws NullReferenceException",   "[[1,3],[2,null],[3,3]]",         "[[1,3],[2,null],[3,3]]"),
			("from edges order by id select id, when.Month as m",                 "throws InvalidOperationException", "[[1,3],[2,null],[3,4]]",         "[[1,3],[2,null],[3,4]]"),
			("from edges order by id select id, text.ToUpper() as u",             "throws NullReferenceException",   "[[1,ABC],[2,null],[3,XYZ]]",     "[[1,ABC],[2,null],[3,XYZ]]"),
			("from edges order by id select id, text.Contains('b') as c",         "throws NullReferenceException",   "throws NullReferenceException",  "[[1,true],[2,false],[3,false]]"),
			("from edges where !text.Contains('b') order by id select id",        "throws NullReferenceException",   "[[3]]",                          "[[2],[3]]"),
			("from edges where !text.StartsWith('a') order by id select id",      "throws NullReferenceException",   "[[3]]",                          "[[2],[3]]"),
			("from edges where 'abcd'.Contains(text) order by id select id",      "throws ArgumentNullException",    "[[1]]",                          "[[1]]"),
			("from edges where !'abcd'.Contains(text) order by id select id",     "throws ArgumentNullException",    "[[3]]",                          "[[2],[3]]"),
			("from edges where when.Month > 3 order by id select id",             "throws InvalidOperationException", "[[3]]",                          "[[3]]"),
			("from edges where text.Contains(null) select id",                    "throws ArgumentNullException",    "[[1],[2],[3]]",                  "[]"),
		];

		foreach (var (text, memory, linq2db, entityFramework) in cases)
			Assert.Equal(provider switch { "Memory" => memory, "linq2db" => linq2db, _ => entityFramework }, Answer(provider, text));

		// Over rows with no null, every provider reads the same.
		Assert.Equal("[[1,3,3,ABC,true],[3,3,4,XYZ,false]]", Answer(provider, "from edges where id != 2 order by id select id, text.Length as l, when.Month as m, text.ToUpper() as u, text.Contains('b') as c"));
	}

	/// <summary>
	/// Aggregates are the plain translation, a group by a constant and its one row of values, and what that gives is
	/// the provider's: linq2db gives the row of SQL's aggregates of no rows, LINQ to Objects and EF Core no row, and
	/// EF Core and LINQ to Objects sum nulls alone to 0 where linq2db sums them to null. Recorded here, not decided.
	/// </summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AggregatesAreThePlainTreeAndTheProviderAnswers(string provider)
	{
		const string none  = "from edges where id > 100 select Count(*) as c, Sum(id) as s";
		const string nulls = "from edges where num is null select Count(*) as c, Count(num) as k, Sum(num) as s, Avg(num) as a, Max(num) as m";

		Assert.DoesNotContain("DefaultIfEmpty", Model.QueryData(databases.Get(provider), none).Expression.ToString(), StringComparison.Ordinal);

		var sql = provider == "linq2db";

		Assert.Equal(sql ? "[[0,null]]" : "[]",                                Answer(provider, none));
		Assert.Equal(sql ? "[[2,0,null,null,null]]" : "[[2,0,0,null,null]]", Answer(provider, nulls));
		Assert.Equal("[[3,5,6]]",                                              Answer(provider, "from edges select Count(*) as c, Sum(num) as s, Sum(n) as t"));
	}

	/// <summary>A provider that wraps another gets the same tree, and answers as the provider it wraps.</summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AWrappingProviderAnswersAsTheOneItWraps(string provider)
	{
		string[] texts =
		[
			"from edges where id > 100 select Count(*) as c, Sum(id) as s",
			"from edges select Count(*) as c, Sum(id) as s",
			"from edges where !text.Contains('b') order by id select id",
		];

		foreach (var text in texts)
			Assert.Equal(Answer(provider, text), Answer(databases.Wrapped(provider), text));
	}

	/// <summary>A query goes on after its aggregates, over the row the provider gives, or none.</summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void TheQueryGoesOnAfterItsAggregates(string provider)
	{
		Assert.Equal(provider == "linq2db" ? "[[1]]" : "[]", Answer(provider, "from edges where id > 100 select Count(*) as c where c == 0 select c + 1 as d"));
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
		Assert.Equal(["{\"when\":\"2026-03-05\",\"id\":1}"], model.QueryJsonRow(databases.Get(provider), "from edges where id == 1 select when, id", format: QueryJsonFormat.Object).ToList());

		// Another model's format over the same text is that model's: a provider that caches the query by its shape
		// reads each call's formats, not the first call's.
		Assert.Equal(["[1,\"2026\"]"], Formatted("yyyy").QueryJsonRow(databases.Get(provider), "from edges where id == 1 select id, when").ToList());
		Assert.Equal(["[1,\"2026-03-05\"]"], model.QueryJsonRow(databases.Get(provider), "from edges where id == 1 select id, when").ToList());

		static QueryModel<Edges> Formatted(string pattern)
		{
			var builder = new QueryModelBuilder<Edges>();

			builder.Format<DateTime>(d => d.ToString(pattern, System.Globalization.CultureInfo.InvariantCulture));
			builder.Entity("edges", e => e.Rows)
				.Column("id",   e => e.Id)
				.Column("when", e => e.When);

			return builder.Build();
		}
	}

	/// <summary>
	/// `in ()` is `Contains` over an empty array of the left side's type, and what that gives is the provider's.
	/// Recorded here: every provider finds no row for it, and every row for `not in ()`, a null included.
	/// </summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AnEmptyInListIsContainsOverAnEmptyArray(string provider)
	{
		Assert.True(EmptyArray.In(Model.QueryData(databases.Get(provider), "from edges where id in () select id").Expression));

		Assert.Equal("[]",              Answer(provider, "from edges where id in () order by id select id"));
		Assert.Equal("[[1],[2],[3]]",   Answer(provider, "from edges where id not in () order by id select id"));
		Assert.Equal("[]",              Answer(provider, "from edges where num in () order by id select id"));
		Assert.Equal("[[1],[2],[3]]",   Answer(provider, "from edges where num not in () order by id select id"));
		Assert.Equal("[]",              Answer(provider, "from edges where text in () order by id select id"));
		Assert.Equal("[[1],[2],[3]]",   Answer(provider, "from edges where text not in () order by id select id"));
	}

	/// <summary>
	/// A long and a double meet in a double, as C# converts the long implicitly: the tree converts the long, and the
	/// provider computes it. Recorded here: every provider rounds 2^53 + 1 to the double 2^53 alike.
	/// </summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void ALongMeetsADoubleInADouble(string provider)
	{
		Assert.Equal(QueryValueType.Double, Assert.Single(Model.Describe("from edges select big + rate as s").Columns).Type);
		Assert.Equal("[[1],[3]]", Answer(provider, "from edges where big == rate order by id select id"));
		Assert.Equal("[[1,2],[2,4.5],[3,18014398509481984]]", Answer(provider, "from edges order by id select id, big + rate as s"));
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

/// <summary>Whether a tree holds an array written with no items.</summary>
sealed class EmptyArray : ExpressionVisitor
{
	bool _found;

	public static bool In(Expression tree)
	{
		var visitor = new EmptyArray();

		visitor.Visit(tree);

		return visitor._found;
	}

	protected override Expression VisitNewArray(NewArrayExpression node)
	{
		_found |= node.NodeType == ExpressionType.NewArrayInit && node.Expressions.Count == 0;

		return base.VisitNewArray(node);
	}
}
