using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

using DotGram.QueryLanguage;

using LinqToDB;
using LinqToDB.Data;
using LinqToDB.Mapping;

namespace QlAssocProbe;

[Table]
public sealed class Node
{
	[Column, PrimaryKey] public int    NodeID     { get; set; }
	[Column]             public int    NodeTypeID { get; set; }
	[Column]             public string Title      { get; set; } = "";

	[DynamicColumnsStore] public Dictionary<string, object?> Extra { get; set; } = new();

	// 1. Association by a query expression (one value row per attribute).
	[Association(QueryExpressionMethod = nameof(ScaleExpr), CanBeNull = true)]
	public NodeValue? ScaleValue { get; set; }

	[Association(QueryExpressionMethod = nameof(AuthorExpr), CanBeNull = true)]
	public NodeValue? AuthorValue { get; set; }

	static Expression<Func<Node, IDataContext, IQueryable<NodeValue>>> ScaleExpr()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 5);
	}

	static Expression<Func<Node, IDataContext, IQueryable<NodeValue>>> AuthorExpr()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 6);
	}

	// 2. Association by keys plus a predicate.
	[Association(ThisKey = nameof(NodeID), OtherKey = nameof(NodeValue.NodeID), ExpressionPredicate = nameof(ScalePredicate), CanBeNull = true)]
	public NodeValue? ScaleKeyValue { get; set; }

	[Association(ThisKey = nameof(NodeID), OtherKey = nameof(NodeValue.NodeID), ExpressionPredicate = nameof(AuthorPredicate), CanBeNull = true)]
	public NodeValue? AuthorKeyValue { get; set; }

	static Expression<Func<Node, NodeValue, bool>> ScalePredicate()
	{
		return (n, v) => v.AttributeID == 5;
	}

	static Expression<Func<Node, NodeValue, bool>> AuthorPredicate()
	{
		return (n, v) => v.AttributeID == 6;
	}

	// 3. Association by a query expression limited to one row.
	[Association(QueryExpressionMethod = nameof(ScaleTopExpr), CanBeNull = true)]
	public NodeValue? ScaleTopValue { get; set; }

	[Association(QueryExpressionMethod = nameof(AuthorTopExpr), CanBeNull = true)]
	public NodeValue? AuthorTopValue { get; set; }

	static Expression<Func<Node, IDataContext, IQueryable<NodeValue>>> ScaleTopExpr()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 5).OrderBy(v => v.NumberValue).Take(1);
	}

	static Expression<Func<Node, IDataContext, IQueryable<NodeValue>>> AuthorTopExpr()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 6).OrderBy(v => v.TextValue).Take(1);
	}

	// 4. Scalar subquery by an expression method.
	[ExpressionMethod(nameof(ScaleSubExpr))]
	public decimal? ScaleSub { get; set; }

	[ExpressionMethod(nameof(AuthorSubExpr))]
	public string? AuthorSub { get; set; }

	static Expression<Func<Node, IDataContext, decimal?>> ScaleSubExpr()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 5).Select(v => v.NumberValue).FirstOrDefault();
	}

	static Expression<Func<Node, IDataContext, string?>> AuthorSubExpr()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 6).Select(v => v.TextValue).FirstOrDefault();
	}
}

public static class NodeExtensions
{
	// 5. Association declared on an extension method.
	[Association(QueryExpressionMethod = nameof(ScaleExtExpr), CanBeNull = true)]
	public static NodeValue? ScaleExt(this Node n)
	{
		throw new InvalidOperationException("Query only.");
	}

	[Association(QueryExpressionMethod = nameof(AuthorExtExpr), CanBeNull = true)]
	public static NodeValue? AuthorExt(this Node n)
	{
		throw new InvalidOperationException("Query only.");
	}

	static Expression<Func<Node, IDataContext, IQueryable<NodeValue>>> ScaleExtExpr()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 5);
	}

	static Expression<Func<Node, IDataContext, IQueryable<NodeValue>>> AuthorExtExpr()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 6);
	}

	// 6. Association on an extension method with a parameter.
	[Association(QueryExpressionMethod = nameof(ValueExpr), CanBeNull = true)]
	public static NodeValue? Value(this Node n, int attributeId)
	{
		throw new InvalidOperationException("Query only.");
	}

	static Expression<Func<Node, int, IDataContext, IQueryable<NodeValue>>> ValueExpr()
	{
		return (n, attributeId, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == attributeId);
	}

	// 8. The same with the argument part of the query's identity: inlined, a plan per value.
	[Association(QueryExpressionMethod = nameof(ValueExpr), CanBeNull = true)]
	public static NodeValue? ValueDep(this Node n, [SqlQueryDependent] int attributeId)
	{
		throw new InvalidOperationException("Query only.");
	}

	// 7. Extension methods mapped as associations by the fluent mapping only.
	public static NodeValue? FluentScale(this Node n)
	{
		throw new InvalidOperationException("Query only.");
	}

	public static NodeValue? FluentAuthor(this Node n)
	{
		throw new InvalidOperationException("Query only.");
	}
}

[Table]
public sealed class NodeValue
{
	[Column] public int      NodeID      { get; set; }
	[Column] public int      AttributeID { get; set; }
	[Column] public decimal? NumberValue { get; set; }
	[Column] public string?  TextValue   { get; set; }
	[Column] public int      IntValue    { get; set; }
	[Column] public bool     BoolValue   { get; set; }
}

static partial class Program
{
	const string Text = "from PRReview where Scale > 2 || Author == 'ann' order by Scale desc, Author select NodeID, Title, Scale, Author";

	static QlModel<IDataContext> Model(string variant)
	{
		var builder = new QlModelBuilder<IDataContext>();
		var entity  = builder.Entity("PRReview", db => db.GetTable<Node>().Where(n => n.NodeTypeID == 12))
			.Column(n => n.NodeID)
			.Column(n => n.Title);

		switch (variant)
		{
			case "assoc-query":
				entity.Column("Scale", n => n.ScaleValue!.NumberValue).Column("Author", n => n.AuthorValue!.TextValue);
				break;
			case "assoc-keys":
				entity.Column("Scale", n => n.ScaleKeyValue!.NumberValue).Column("Author", n => n.AuthorKeyValue!.TextValue);
				break;
			case "assoc-take1":
				entity.Column("Scale", n => n.ScaleTopValue!.NumberValue).Column("Author", n => n.AuthorTopValue!.TextValue);
				break;
			case "ext-method":
				entity.Column("Scale", n => n.ScaleExt()!.NumberValue).Column("Author", n => n.AuthorExt()!.TextValue);
				break;
			case "ext-param":
				entity.Column("Scale", n => n.Value(5)!.NumberValue).Column("Author", n => n.Value(6)!.TextValue);
				break;
			case "fluent-ext":
				entity.Column("Scale", n => n.FluentScale()!.NumberValue).Column("Author", n => n.FluentAuthor()!.TextValue);
				break;
			case "fluent-dynamic-assoc":
				entity.Column("Scale", n => Sql.Property<NodeValue?>(n, "DynScale")!.NumberValue).Column("Author", n => Sql.Property<NodeValue?>(n, "DynAuthor")!.TextValue);
				break;
			case "sql-property-on-assoc":
				entity.Column("Scale", n => Sql.Property<decimal?>(Sql.Property<NodeValue?>(n, "ScaleValue"), "NumberValue")).Column("Author", n => Sql.Property<string?>(Sql.Property<NodeValue?>(n, "AuthorValue"), "TextValue"));
				break;
			case "dynamic-column":
				entity.Column("Scale", n => n.ScaleValue!.NumberValue).Column("Author", n => Sql.Property<string?>(n, "Note"));
				break;
			case "same-param-assoc-two-members":
				entity.Column("Scale", n => n.Value(5)!.NumberValue).Column("Author", n => n.Value(5)!.TextValue);
				break;
			case "take1-two-members":
				entity.Column("Scale", n => n.ScaleTopValue!.NumberValue).Column("Author", n => n.ScaleTopValue!.TextValue);
				break;
			case "expression-method":
				entity.Column("Scale", n => n.ScaleSub).Column("Author", n => n.AuthorSub);
				break;
		}

		return builder.Build();
	}

	static IQueryable<object?[]> HandWritten(IDataContext db)
	{
		var q =
			from n in db.GetTable<Node>().Where(n => n.NodeTypeID == 12)
			from s in db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 5).DefaultIfEmpty()
			from a in db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 6).DefaultIfEmpty()
			where s.NumberValue > 2 || a.TextValue == "ann"
			orderby s.NumberValue descending, a.TextValue
			select new object?[] { n.NodeID, n.Title, s.NumberValue, a.TextValue };

		return q;
	}

	internal static void Run(DataConnection db, string label, Func<IQueryable<object?[]>> query)
	{
		Console.WriteLine($"--- {label}");

		try
		{
			var rows = query().ToList();

			Console.WriteLine(db.LastQuery);

			foreach (var row in rows)
				Console.WriteLine("  | " + string.Join(" | ", row.Select(v => v?.ToString() ?? "NULL")));

			Console.WriteLine($"  ({rows.Count} rows)");
		}
		catch (Exception e)
		{
			Console.WriteLine(db.LastQuery);
			Console.WriteLine($"  ERROR {e.GetType().Name}: {e.Message.Split('\n')[0]}");
		}
	}

	static void RunAll(DataConnection db, string phase)
	{
		Console.WriteLine($"===== {phase}");

		foreach (var variant in new[] { "assoc-query", "assoc-keys", "assoc-take1", "expression-method", "ext-method", "ext-param", "fluent-ext", "fluent-dynamic-assoc", "sql-property-on-assoc", "dynamic-column", "same-param-assoc-two-members", "take1-two-members" })
		{
			var model = Model(variant);

			Run(db, $"QL {variant}", () => model.QueryData(db, Text));
		}

		Run(db, "hand-written LINQ", () => HandWritten(db));
	}

	static int Main(string[] args)
	{
		var provider = args[0];
		var options  = provider switch
		{
			"sqlite"     => new DataOptions().UseSQLite("Data Source=:memory:"),
			"postgresql" => new DataOptions().UsePostgreSQL(args[1]),
			"sqlserver"  => new DataOptions().UseSqlServer(args[1]),
			_            => throw new ArgumentException(provider),
		};

		var schema = new MappingSchema();

		new FluentMappingBuilder(schema)
			.Entity<Node>()
				.Property(n => Sql.Property<string?>(n, "Note"))
				.Association(n => n.FluentScale(),  (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 5), true)
				.Association(n => n.FluentAuthor(), (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 6), true)
				.Association(n => Sql.Property<NodeValue?>(n, "DynScale"),  (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 5), true)
				.Association(n => Sql.Property<NodeValue?>(n, "DynAuthor"), (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == 6), true)
			.Build();

		using var db = new DataConnection(options.UseMappingSchema(schema));

		db.DropTable<Node>(throwExceptionIfNotExists: false);
		db.DropTable<NodeValue>(throwExceptionIfNotExists: false);
		db.CreateTable<Node>();
		db.CreateTable<NodeValue>();

		db.BulkCopy(new BulkCopyOptions { BulkCopyType = BulkCopyType.MultipleRows }, new[]
		{
			new Node { NodeID = 1, NodeTypeID = 12, Title = "one", Extra = { ["Note"] = "ann" } },
			new Node { NodeID = 2, NodeTypeID = 12, Title = "two"   },
			new Node { NodeID = 3, NodeTypeID = 12, Title = "three" },
			new Node { NodeID = 4, NodeTypeID = 12, Title = "four"  },
			new Node { NodeID = 5, NodeTypeID = 12, Title = "five"  },
			new Node { NodeID = 6, NodeTypeID = 13, Title = "other" },
		});

		db.BulkCopy(new BulkCopyOptions { BulkCopyType = BulkCopyType.MultipleRows }, new[]
		{
			new NodeValue { NodeID = 1, AttributeID = 5, NumberValue = 3, IntValue = 3, BoolValue = false },
			new NodeValue { NodeID = 1, AttributeID = 6, TextValue = "ann", IntValue = 101, BoolValue = false },
			new NodeValue { NodeID = 2, AttributeID = 5, NumberValue = 5, IntValue = 5, BoolValue = true },
			new NodeValue { NodeID = 2, AttributeID = 6, TextValue = "bob", IntValue = 102, BoolValue = false },
			// node 3: no Scale
			new NodeValue { NodeID = 3, AttributeID = 6, TextValue = "ann", IntValue = 103, BoolValue = false },
			// node 4: no Author
			new NodeValue { NodeID = 4, AttributeID = 5, NumberValue = 4, IntValue = 4, BoolValue = false },
			new NodeValue { NodeID = 5, AttributeID = 5, NumberValue = 7, IntValue = 7, BoolValue = true },
			new NodeValue { NodeID = 5, AttributeID = 6, TextValue = "dan", IntValue = 105, BoolValue = false },
			new NodeValue { NodeID = 6, AttributeID = 5, NumberValue = 9, IntValue = 9, BoolValue = true },
		});

		if (Environment.GetEnvironmentVariable("FOLLOWUP") == "1")
		{
			Followup.Run(db);
			db.DropTable<Node>();
			db.DropTable<NodeValue>();
			return 0;
		}

		RunAll(db, $"{provider}: one value row per attribute");

		db.Insert(new NodeValue { NodeID = 5, AttributeID = 5, NumberValue = 6, IntValue = 6, BoolValue = true });

		RunAll(db, $"{provider}: node 5 has two Scale rows (7 and 6)");

		db.DropTable<Node>();
		db.DropTable<NodeValue>();

		return 0;
	}
}
