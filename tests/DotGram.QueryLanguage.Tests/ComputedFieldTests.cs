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

/// <summary>A node of a graph: what it is, by its type, and its values in rows of their own, one an attribute.</summary>
[Table("Node")]
public sealed class Node
{
	[LinqToDB.Mapping.PrimaryKey] public int     NodeID     { get; set; }
	[Column, NotNull]             public int     NodeTypeID { get; set; }
	[Column, NotNull]             public string  Name       { get; set; } = "";

	[Association(ThisKey = nameof(NodeID), OtherKey = nameof(NodeValue.NodeID))]
	public List<NodeValue> Values { get; set; } = [];

	/// <summary>
	/// Three reviews (type 12) and a node of another type: the first has both attributes, the second only its
	/// scale, the third none.
	/// </summary>
	public static Node[] Rows()
	{
		return
		[
			new Node { NodeID = 1, NodeTypeID = 12, Name = "first",  Values = [new NodeValue { NodeValueID = 1, NodeID = 1, AttributeID = 5, NumberValue = 3 }, new NodeValue { NodeValueID = 2, NodeID = 1, AttributeID = 6, TextValue = "igor" }] },
			new Node { NodeID = 2, NodeTypeID = 12, Name = "second", Values = [new NodeValue { NodeValueID = 3, NodeID = 2, AttributeID = 5, NumberValue = 1 }] },
			new Node { NodeID = 3, NodeTypeID = 12, Name = "third" },
			new Node { NodeID = 4, NodeTypeID = 7,  Name = "other",  Values = [new NodeValue { NodeValueID = 4, NodeID = 4, AttributeID = 5, NumberValue = 9 }] },
		];
	}
}

/// <summary>One value of a node: the attribute it is of, and a number or a text.</summary>
[Table("NodeValue")]
public sealed class NodeValue
{
	[LinqToDB.Mapping.PrimaryKey] public int     NodeValueID { get; set; }
	[Column, NotNull]             public int     NodeID      { get; set; }
	[Column, NotNull]             public int     AttributeID { get; set; }
	[Column, NotNull]             public int     NumberValue { get; set; }
	[Column, Nullable]            public string? TextValue   { get; set; }
}

/// <summary>The context of the graph.</summary>
public sealed class Graph(IQueryable<Node> nodes)
{
	public IQueryable<Node> Nodes { get; } = nodes;
}

/// <summary>The graph on the three providers: LINQ to Objects, linq2db over SQLite, EF Core over SQLite.</summary>
public sealed class GraphDatabases : IDisposable
{
	readonly DataConnection _linq2db;

#if NET10_0_OR_GREATER
	sealed class Store(DbContextOptions<Store> options) : DbContext(options)
	{
		public DbSet<Node> Nodes => Set<Node>();

		protected override void OnModelCreating(ModelBuilder modelBuilder)
		{
			modelBuilder.Entity<NodeValue>().ToTable("NodeValue").HasKey(v => v.NodeValueID);
			modelBuilder.Entity<NodeValue>().Property(v => v.NodeValueID).ValueGeneratedNever();
			modelBuilder.Entity<Node>().ToTable("Node").HasKey(n => n.NodeID);
			modelBuilder.Entity<Node>().Property(n => n.NodeID).ValueGeneratedNever();
			modelBuilder.Entity<Node>().HasMany(n => n.Values).WithOne().HasForeignKey(v => v.NodeID);
		}
	}

	readonly SqliteConnection        _connection;
	readonly DbContextOptions<Store> _options;
	readonly List<Store>             _stores = [];
#endif

	public GraphDatabases()
	{
		_linq2db = new DataConnection(new DataOptions().UseSQLite("Data Source=:memory:"));

		_linq2db.CreateTable<Node>();
		_linq2db.CreateTable<NodeValue>();
		_linq2db.BulkCopy(Node.Rows());
		_linq2db.BulkCopy(Node.Rows().SelectMany(n => n.Values));

#if NET10_0_OR_GREATER
		_connection = new SqliteConnection("Data Source=:memory:");

		_connection.Open();

		_options = new DbContextOptionsBuilder<Store>().UseSqlite(_connection).Options;

		using var store = new Store(_options);

		store.Database.EnsureCreated();
		store.Nodes.AddRange(Node.Rows());
		store.SaveChanges();
#endif
	}

	public Graph Get(string provider)
	{
		switch (provider)
		{
			case "Memory":
				return new Graph(Node.Rows().AsQueryable());

			case "linq2db":
				return new Graph(_linq2db.GetTable<Node>());

#if NET10_0_OR_GREATER
			case "EF Core":
			{
				var store = new Store(_options);

				lock (_stores)
					_stores.Add(store);

				return new Graph(store.Nodes.AsNoTracking());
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
/// Fields computed by the host's expressions, a value of a child collection among them: selected, filtered and sorted
/// on every provider, each provider translating the expression as its own.
/// </summary>
public sealed class ComputedFieldTests(GraphDatabases databases) : IClassFixture<GraphDatabases>
{
	static readonly QlModel<Graph> Model = Build();

	static QlModel<Graph> Build()
	{
		var builder = new QlModelBuilder<Graph>();

		builder.Entity("PRReview", db => db.Nodes.Where(n => n.NodeTypeID == 12))
			.Column(n => n.NodeID)
			.Column("Title",  n => n.Name)
			.Column("Scale",  n => n.Values.Where(v => v.AttributeID == 5).Select(v => (int?)v.NumberValue).FirstOrDefault())
			.Column("Author", n => n.Values.Where(v => v.AttributeID == 6).Select(v => v.TextValue).FirstOrDefault())
			.Column("Count",  n => n.Values.Count())
			.Column("Label",  n => n.Name + "!", QlUse.Select);

		return builder.Build();
	}

	List<object?[]> Run(string provider, string text, Dictionary<string, object?>? values = null)
	{
		Assert.NotNull(Model.Describe(text));

		return Model.QueryData(databases.Get(provider), text, values).ToList();
	}

	static List<object?[]> Rows(params object?[][] rows)
	{
		return [.. rows];
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AComputedFieldIsSelected(string provider)
	{
		Assert.Equal(
			Rows([1, 3, "igor", 2, "first!"], [2, 1, null, 1, "second!"], [3, null, null, 0, "third!"]),
			Run(provider, "from PRReview order by NodeID select NodeID, Scale, Author, Count, Label"));
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AComputedFieldIsFiltered(string provider)
	{
		Assert.Equal(Rows([1]),      Run(provider, "from PRReview where Scale > @low order by NodeID select NodeID", new() { ["low"] = 1 }));
		Assert.Equal(Rows([3]),      Run(provider, "from PRReview where Scale == null select NodeID"));
		Assert.Equal(Rows([2], [3]), Run(provider, "from PRReview where Author == null order by NodeID select NodeID"));
		Assert.Equal(Rows([1]),      Run(provider, "from PRReview where Author != null && Author.StartsWith(\"ig\") select NodeID"));
		Assert.Equal(Rows([3]),      Run(provider, "from PRReview where Count == 0 select NodeID"));
		Assert.Equal(Rows([1], [2]), Run(provider, "from PRReview where Scale in (1, 3) && Count > 0 order by NodeID select NodeID"));
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AComputedFieldIsSorted(string provider)
	{
		Assert.Equal(Rows([1], [2], [3]), Run(provider, "from PRReview order by Scale desc nulls last select NodeID"));
		Assert.Equal(Rows([3], [2], [1]), Run(provider, "from PRReview order by Scale nulls first select NodeID"));
		Assert.Equal(Rows([1], [2], [3]), Run(provider, "from PRReview order by Count desc, NodeID select NodeID"));
	}

	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AComputedFieldIsReadByLetsAggregatesAndJson(string provider)
	{
		Assert.Equal(Rows([1, 6], [2, 2]), Run(provider, "from PRReview let s = Scale * 2 where s != null order by NodeID select NodeID, s"));
		Assert.Equal(Rows([2, 4, 3]),      Run(provider, "from PRReview select Count(Scale), Sum(Scale) as s, Sum(Count) as c"));

		Assert.Equal(
			["{\"NodeID\":1,\"Scale\":3,\"Author\":\"igor\"}", "{\"NodeID\":3,\"Scale\":null,\"Author\":null}"],
			Model.QueryJsonRow(databases.Get(provider), "from PRReview where NodeID != 2 order by NodeID select NodeID, Scale, Author", format: QlJsonFormat.Object).ToList());
	}

	/// <summary>A field read by a qualified name, and the whole row by <c>select *</c>, reads the computed value too.</summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AComputedFieldIsAFieldLikeAnyOther(string provider)
	{
		Assert.Equal(Rows([2, 1]), Run(provider, "from r in PRReview where r.Scale < 3 select r.NodeID, r.Scale"));
		Assert.Equal(Rows([2, "second", 1, null, 1, "second!"]), Run(provider, "from PRReview where NodeID == 2 select *"));
	}

	/// <summary>
	/// The type of a computed field is the one its expression declares: an <c>int</c> is never null, a string may be,
	/// an <c>int?</c> is.
	/// </summary>
	[Fact]
	public void AComputedFieldHasTheDeclaredType()
	{
		var columns = Model.Describe("from PRReview select NodeID, Title, Scale, Author, Count, Label").Columns;

		Assert.Equal(
			[(QlType.Int, false), (QlType.String, false), (QlType.Int, true), (QlType.String, true), (QlType.Int, false), (QlType.String, true)],
			columns.Select(c => (c.Type, c.IsNullable)).ToArray());
	}

	[Fact]
	public void AFieldsUsesHoldForAComputedOne()
	{
		var error = Assert.Throws<QlException>(() => Model.Describe("from PRReview where Label == \"x\" select NodeID"));

		Assert.Contains("Label", error.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// <c>FirstOrDefault</c> of an <c>int</c> over no rows is what the provider makes of it: 0 in memory, and in SQL a
	/// NULL the provider may or may not turn into 0. Recorded here, not decided: a host projects to <c>int?</c>.
	/// </summary>
	[Theory]
	[MemberData(nameof(EdgeDatabases.Providers), MemberType = typeof(EdgeDatabases))]
	public void AnIntOfNoRowsIsTheProviders(string provider)
	{
		var builder = new QlModelBuilder<Graph>();

		builder.Entity("PRReview", db => db.Nodes.Where(n => n.NodeTypeID == 12))
			.Column(n => n.NodeID)
			.Column("Scale", n => n.Values.Where(v => v.AttributeID == 5).Select(v => v.NumberValue).FirstOrDefault());

		var model = builder.Build();

		string Answer(string text)
		{
			try
			{
				return string.Join(",", model.QueryData(databases.Get(provider), text).ToList().Select(r => Convert.ToString(r[0], System.Globalization.CultureInfo.InvariantCulture) ?? "null"));
			}
			catch (Exception e)
			{
				return "throws " + e.GetType().Name;
			}
		}

		// linq2db reads the NULL as 0 but compares it as NULL; EF Core makes it 0 in SQL, both ways.
		var expected = provider switch
		{
			"linq2db" => ("3,1,0", ""),
			_         => ("3,1,0", "3"),
		};

		Assert.Equal(expected, (Answer("from PRReview order by NodeID select Scale"), Answer("from PRReview where Scale == 0 select NodeID")));
	}
}
