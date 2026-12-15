using System;
using System.Linq;
using System.Linq.Expressions;

using LinqToDB;
using LinqToDB.Mapping;

namespace DotGram.QueryLanguage.Tests;

/// <summary>
/// A node of a graph whose attributes are rows of <see cref="NodeValue"/>, one per attribute: each field of a review
/// is read through an association to the row of its attribute.
/// </summary>
[Table]
public sealed class Node
{
	public const int ReviewType = 12;
	public const int Scale      = 5;
	public const int Author     = 6;

	[PrimaryKey]      public int    NodeID     { get; set; }
	[Column, NotNull] public int    NodeTypeID { get; set; }
	[Column, NotNull] public string Title      { get; set; } = "";

	[Association(QueryExpressionMethod = nameof(ScaleRow), CanBeNull = true)]
	public NodeValue? ScaleValue { get; set; }

	[Association(ThisKey = nameof(NodeID), OtherKey = nameof(NodeValue.NodeID), ExpressionPredicate = nameof(IsAuthor), CanBeNull = true)]
	public NodeValue? AuthorValue { get; set; }

	static Expression<Func<Node, IDataContext, IQueryable<NodeValue>>> ScaleRow()
	{
		return (n, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == Scale);
	}

	static Expression<Func<Node, NodeValue, bool>> IsAuthor()
	{
		return (n, v) => v.AttributeID == Author;
	}

	/// <summary>Six nodes, five of them reviews: the third has no scale, the fourth no author.</summary>
	public static Node[] Rows()
	{
		return
		[
			new Node { NodeID = 1, NodeTypeID = ReviewType, Title = "one"   },
			new Node { NodeID = 2, NodeTypeID = ReviewType, Title = "two"   },
			new Node { NodeID = 3, NodeTypeID = ReviewType, Title = "three" },
			new Node { NodeID = 4, NodeTypeID = ReviewType, Title = "four"  },
			new Node { NodeID = 5, NodeTypeID = ReviewType, Title = "five"  },
			new Node { NodeID = 6, NodeTypeID = 13,         Title = "other" },
		];
	}

	/// <summary>The rows of <see cref="Rows"/> with their associations filled in, for LINQ to Objects.</summary>
	public static Node[] Linked()
	{
		var nodes  = Rows();
		var values = NodeValue.Rows();

		foreach (var node in nodes)
		{
			node.ScaleValue  = values.SingleOrDefault(v => v.NodeID == node.NodeID && v.AttributeID == Scale);
			node.AuthorValue = values.SingleOrDefault(v => v.NodeID == node.NodeID && v.AttributeID == Author);
		}

		return nodes;
	}
}

/// <summary>The value of one attribute of one node.</summary>
[Table]
public sealed class NodeValue
{
	[Column, NotNull]  public int      NodeID      { get; set; }
	[Column, NotNull]  public int      AttributeID { get; set; }
	[Column, Nullable] public decimal? NumberValue { get; set; }
	[Column, Nullable] public string?  TextValue   { get; set; }
	[Column, NotNull]  public int      Count       { get; set; }

	public static NodeValue[] Rows()
	{
		return
		[
			new NodeValue { NodeID = 1, AttributeID = Node.Scale,  NumberValue = 3, Count = 10 },
			new NodeValue { NodeID = 1, AttributeID = Node.Author, TextValue   = "ann"         },
			new NodeValue { NodeID = 2, AttributeID = Node.Scale,  NumberValue = 5, Count = 20 },
			new NodeValue { NodeID = 2, AttributeID = Node.Author, TextValue   = "bob"         },
			new NodeValue { NodeID = 3, AttributeID = Node.Author, TextValue   = "ann"         },
			new NodeValue { NodeID = 4, AttributeID = Node.Scale,  NumberValue = 4, Count = 40 },
			new NodeValue { NodeID = 5, AttributeID = Node.Scale,  NumberValue = 7, Count = 50 },
			new NodeValue { NodeID = 5, AttributeID = Node.Author, TextValue   = "dan"         },
			new NodeValue { NodeID = 6, AttributeID = Node.Scale,  NumberValue = 9, Count = 60 },
		];
	}
}

/// <summary>An association declared on a method, with the attribute as its argument: one method for every attribute.</summary>
public static class NodeValues
{
	[Association(QueryExpressionMethod = nameof(ValueRow), CanBeNull = true)]
	public static NodeValue? Value(this Node node, int attributeID)
	{
		throw new InvalidOperationException("An association method is only read in a query.");
	}

	static Expression<Func<Node, int, IDataContext, IQueryable<NodeValue>>> ValueRow()
	{
		return (n, attributeID, db) => db.GetTable<NodeValue>().Where(v => v.NodeID == n.NodeID && v.AttributeID == attributeID);
	}
}

/// <summary>What the review queries are handed.</summary>
public sealed class Reviews(IQueryable<Node> nodes)
{
	public IQueryable<Node> Nodes { get; } = nodes;

	public static Reviews Of(IDataContext db)
	{
		return new Reviews(db.GetTable<Node>());
	}

	/// <summary>The reviews with their fields read through associations: a property, keys with a predicate, and a method.</summary>
	public static QlModel<Reviews> Model()
	{
		var builder = new QlModelBuilder<Reviews>();

		builder.Entity("reviews", r => r.Nodes.Where(n => n.NodeTypeID == Node.ReviewType))
			.Column("id",     n => n.NodeID)
			.Column("title",  n => n.Title)
			.Column("scale",  n => n.ScaleValue!.NumberValue)
			.Column("author", n => n.AuthorValue!.TextValue)
			.Column("points", n => n.Value(Node.Scale)!.Count)
			.Column("writer", n => n.Value(Node.Author)!.TextValue);

		return builder.Build();
	}
}
