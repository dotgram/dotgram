using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using LinqToDB.Data;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>Fields read through a chain from the entity: an association is one join, wherever the text names the field.</summary>
[Collection(nameof(Databases))]
public sealed class ChainTests(Databases databases)
{
	static readonly QlModel<Reviews> Model = Reviews.Model();

	const string Text = "from reviews where scale > 2 || author == 'ann' order by scale desc, author select id, scale, author";

	/// <summary>The rows of <see cref="Text"/>: the review without a scale last, as both databases sort null in a descending order.</summary>
	static readonly object?[][] Expected =
	[
		[5, 7m,   "dan"],
		[2, 5m,   "bob"],
		[4, 4m,   null],
		[1, 3m,   "ann"],
		[3, null, "ann"],
	];

	static List<object?[]> Run(QlModel<Reviews> model, DataConnection db, string text)
	{
		return [.. model.QueryData(Reviews.Of(db), text)];
	}

	static int Joins(DataConnection db)
	{
		return Regex.Matches(db.LastQuery!, @"\bJOIN\b").Count;
	}

	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void AnAssociationIsOneJoinWhereverTheFieldIsNamed(string provider)
	{
		var db   = databases.Get(provider);
		var rows = Run(Model, db, Text);

		Assert.Equal(Expected, rows.Select(r => r.Select(v => v is decimal d ? decimal.Round(d, 0) : v).ToArray()));

		// The scale and the author, each named in the select, the where and the order by: two joins, no subquery.
		Assert.Equal(2, Joins(db));
		Assert.Equal(2, Regex.Matches(db.LastQuery!, @"\bNodeValue\b").Count);
	}

	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void AnAssociationMethodIsOneJoinForEachArgument(string provider)
	{
		var db   = databases.Get(provider);
		var rows = Run(Model, db, "from reviews where points > 15 || writer == 'ann' order by points desc, writer select id, points, writer");

		Assert.Equal([5, 4, 2, 1, 3], rows.Select(r => (int)r[0]!));
		Assert.Equal(2, Joins(db));
	}

	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void AValueOfARowThatIsMissingIsNullNotTheDefault(string provider)
	{
		var rows = Run(Model, databases.Get(provider), "from reviews order by id select id, points");

		Assert.Equal([10, 20, null, 40, 50], rows.Select(r => r[1]));
		Assert.Equal(QlType.Int, Model.Describe("from reviews select points").Columns[0].Type);
	}

	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void ACapturedArgumentKeepsTheValueTheFieldWasDeclaredWith(string provider)
	{
		var attribute = Node.Author;
		var builder   = new QlModelBuilder<Reviews>();

		builder.Entity("reviews", r => r.Nodes.Where(n => n.NodeTypeID == Node.ReviewType))
			.Column("id",     n => n.NodeID)
			.Column("text",   n => n.Value(attribute)!.TextValue)
			.Column("writer", n => n.Value(Node.Author)!.TextValue);

		var model = builder.Build();

		attribute = Node.Scale;

		var db   = databases.Get(provider);
		var rows = Run(model, db, "from reviews where text != null && writer != null order by id select id, text, writer");

		Assert.Equal([1, 2, 3, 5], rows.Select(r => (int)r[0]!));
		Assert.All(rows, r => Assert.Equal(r[2], r[1]));

		// Read when the field was declared, the argument is the constant the other field has: one join for both.
		Assert.Equal(1, Joins(db));
	}

	[Fact]
	public void InMemoryAChainThroughNullIsNull()
	{
		var builder = new QlModelBuilder<Reviews>();

		builder.Entity("reviews", r => r.Nodes.Where(n => n.NodeTypeID == Node.ReviewType))
			.Column("id",     n => n.NodeID)
			.Column("scale",  n => n.ScaleValue!.NumberValue)
			.Column("author", n => n.AuthorValue!.TextValue)
			.Column("points", n => n.ScaleValue!.Count);

		var model = builder.Build();
		var rows  = model.QueryData(new Reviews(Node.Linked().AsQueryable()), Text).ToList();

		Assert.Equal(Expected, rows);

		var counts = model.QueryData(new Reviews(Node.Linked().AsQueryable()), "from reviews order by id select points").ToList();

		Assert.Equal([10, 20, null, 40, 50], counts.Select(r => r[0]));
	}
}
