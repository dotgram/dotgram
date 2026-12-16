using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using LinqToDB;
using LinqToDB.Data;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>
/// Edges of fields read through a chain: what the database and LINQ to Objects read, and what the builder accepts.
/// Review repros: several of these fail on the branch under review, each one a finding.
/// </summary>
[Collection(nameof(Databases))]
public sealed class ChainReviewTests(Databases databases)
{
	static QlModel<Shop> Orders()
	{
		var builder = new QlModelBuilder<Shop>();

		builder.Entity("orders", s => s.AllOrders.Where(o => o.TenantId == s.Tenant))
			.Column("id",           o => o.Id)
			.Column("hasPriority",  o => o.Priority.HasValue)
			.Column("shippedYear",  o => o.Shipped!.Value.Year)
			.Column("createdYear",  o => o.Created.Year)
			.Column("statusLength", o => o.Status!.Length)
			.Column("qty",          o => Sql.Property<int>(o, nameof(Order.Qty)));

		return builder.Build();
	}

	const string OrdersText = "from orders order by id select id, hasPriority, shippedYear, createdYear, statusLength, qty";

	/// <summary>The same text over the database and over the same rows in memory gives the same rows.</summary>
	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void ADatabaseAndMemoryAgreeOnChainsThroughNullableValues(string provider)
	{
		var model    = Orders();
		var database = model.QueryData(Shop.Of(databases.Get(provider), 1), OrdersText).ToList();

		var builder = new QlModelBuilder<Shop>();

		builder.Entity("orders", s => s.AllOrders.Where(o => o.TenantId == s.Tenant))
			.Column("id",           o => o.Id)
			.Column("hasPriority",  o => o.Priority.HasValue)
			.Column("shippedYear",  o => o.Shipped!.Value.Year)
			.Column("createdYear",  o => o.Created.Year)
			.Column("statusLength", o => o.Status!.Length)
			.Column("qty",          o => o.Qty);

		var memory = builder.Build().QueryData(Shop.InMemory(), OrdersText).ToList();

		Assert.Equal(memory.Select(r => r[0]), database.Select(r => r[0]));

		for (var column = 2; column < 6; column++)
			Assert.Equal(memory.Select(r => r[column]), database.Select(r => r[column]));
	}

	/// <summary><c>o.Priority.HasValue</c>: the database reads false where the priority is null, memory null.</summary>
	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void ADatabaseAndMemoryAgreeOnHasValue(string provider)
	{
		var model    = Orders();
		var text     = "from orders order by id select id, hasPriority";
		var database = model.QueryData(Shop.Of(databases.Get(provider), 1), text).ToList();
		var memory   = model.QueryData(Shop.InMemory(), text).ToList();

		Assert.Equal(memory, database);
	}

	/// <summary><c>HasValue</c> never throws: it reads false where the value is null, not null.</summary>
	[Fact]
	public void HasValueInMemoryIsFalseNotNull()
	{
		var rows = Orders().QueryData(Shop.InMemory(), "from orders where id < 100 order by id select hasPriority").ToList();

		Assert.DoesNotContain(rows, r => r[0] is null);
	}

	[Fact]
	public void HasValueIsNotLiftedToNullable()
	{
		Assert.False(Orders().Entities["orders"].Fields.Single(f => f.Name == "hasPriority").Value.Nullable);
	}

	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void AggregatesAndJsonReadAChainField(string provider)
	{
		var db  = databases.Get(provider);
		var row = Assert.Single(Reviews.Model().QueryData(Reviews.Of(db), "from reviews select Count(points) as c, Sum(points) as s, Max(scale) as m, Min(writer) as w").ToList());

		Assert.Equal(4, row[0]);
		Assert.Equal(120, Convert.ToInt32(row[1]));
		Assert.Equal(7m, decimal.Round((decimal)row[2]!, 0));
		Assert.Equal("ann", row[3]);

		var json = Reviews.Model().QueryJsonRow(Reviews.Of(db), "from reviews order by id select id, points, writer", format: QlJsonFormat.Object).ToList();

		Assert.Equal(5, json.Count);
		Assert.Contains("\"points\":null", json[2], StringComparison.Ordinal);
	}

	/// <summary>A field named only in a filter is still one join, and a filter on a missing row finds null.</summary>
	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void AFilterOnlyChainField(string provider)
	{
		var builder = new QlModelBuilder<Reviews>();

		builder.Entity("reviews", r => r.Nodes.Where(n => n.NodeTypeID == Node.ReviewType))
			.Column("id",     n => n.NodeID)
			.Column("points", n => n.Value(Node.Scale)!.Count, QlUse.Filter);

		var db   = databases.Get(provider);
		var rows = builder.Build().QueryData(Reviews.Of(db), "from reviews where points == null select id").ToList();

		Assert.Equal([3], rows.Select(r => (int)r[0]!));
		Assert.Throws<QlException>(() => builder.Build().QueryData(Reviews.Of(db), "from reviews select points").ToList());
	}

	/// <summary>An extension method declared on an interface the entity implements: the compiler converts the row to it.</summary>
	[Fact]
	public void AnExtensionOnAnInterfaceOfTheEntityIsAChain()
	{
		var builder = new QlModelBuilder<Boxes>();

		builder.Entity("boxes", b => b.Rows).Column("depth", r => r.Depth());
	}

	/// <summary>A captured int passed to a long parameter: the compiler converts the captured read.</summary>
	[Fact]
	public void ACapturedArgumentConvertedToTheParameterTypeIsAccepted()
	{
		var scale   = 3;
		var builder = new QlModelBuilder<Shop>();

		builder.Entity("orders", s => s.AllOrders).Column("scaled", o => o.Scaled(scale));
	}

	/// <summary>A captured property whose getter throws: the builder reports it as an argument error, not a reflection wrapper.</summary>
	[Fact]
	public void ACapturedGetterThatThrowsIsAnArgumentError()
	{
		var holder  = new Holder();
		var builder = new QlModelBuilder<Shop>();

		Assert.ThrowsAny<ArgumentException>(() => builder.Entity("orders", s => s.AllOrders).Column("scaled", o => o.Plus(holder.Broken)));
	}

	/// <summary>A chain's default name is its last member's: a second <c>Id</c> is two fields of one name, which says so.</summary>
	[Fact]
	public void TwoFieldsOfOneNameSaySo()
	{
		var builder = new QlModelBuilder<BuildTests.Db>();

		builder.Entity(db => db.Items).Column(i => i.Id).Column(i => i.Parent!.Id);

		var error = Assert.Throws<ArgumentException>(() => builder.Build());

		Assert.DoesNotContain("differ only in case", error.Message, StringComparison.Ordinal);
	}

	/// <summary>A type on the way with its own <c>==</c>: the test for null must not call it.</summary>
	[Fact]
	public void InMemoryTheTestForNullIsAReferenceTest()
	{
		var builder = new QlModelBuilder<Boxes>();

		builder.Entity("boxes", b => b.Rows).Column("value", r => r.Inner!.Value);

		var rows = builder.Build().QueryData(new Boxes([new Box { Inner = new Picky { Value = 1 } }, new Box()]), "from boxes select value").ToList();

		Assert.Equal([1, null], rows.Select(r => r[0]));
	}

	/// <summary>A nullable enum through a reference, a generic method, and a checked lift run in memory.</summary>
	[Fact]
	public void InMemoryGenericMethodsEnumsAndCheckedLifts()
	{
		var builder = new QlModelBuilder<Boxes>();

		builder.Entity("boxes", b => b.Rows)
			.Column("kind",  r => r.Other!.Kind)
			.Column("same",  r => r.Other!.Same(7))
			.Column("lift",  r => checked((int?)r.Other!.Value));

		var model = builder.Build();
		var rows  = model.QueryData(new Boxes([new Box { Other = new Plain { Value = 1, Kind = Kind.Paid } }, new Box()]), "from boxes select kind, same, lift").ToList();

		Assert.Equal(new object?[] { Kind.Paid, 7, 1 }, rows[0]);
		Assert.Equal(new object?[] { null, null, null }, rows[1]);
	}

	/// <summary>In memory a method on the way is called once a row, not once a test.</summary>
	[Fact]
	public void InMemoryAMethodOnTheWayIsCalledOnce()
	{
		var builder = new QlModelBuilder<Boxes>();

		builder.Entity("boxes", b => b.Rows).Column("value", r => r.Counted()!.Value);

		Box.Calls = 0;

		var rows = builder.Build().QueryData(new Boxes([new Box { Other = new Plain { Value = 1 } }]), "from boxes select value").ToList();

		Assert.Equal(1, Box.Calls);
	}
}

public interface IBoxLike
{
	Picky? Inner { get; }
}

public static class OrderChains
{
	public static int Depth(this IBoxLike box)
	{
		return box.Inner is null ? 0 : 1;
	}

	public static int Plus(this Order order, int value)
	{
		return order.Qty + value;
	}

	public static long Scaled(this Order order, long scale)
	{
		return order.Qty * scale;
	}

	public static T Same<T>(this Plain plain, T value)
	{
		return value;
	}

	public static Plain? Counted(this Box box)
	{
		Box.Calls++;

		return box.Other;
	}
}

public sealed class Holder
{
	public int Broken => throw new InvalidOperationException("no");
}

public sealed class Picky
{
	public int  Value { get; set; }
	public Kind Kind  { get; set; }

	// Throws on null, as an operator written for non-null operands does.
	public static bool operator ==(Picky a, Picky b)
	{
		return a.Value == b.Value;
	}

	public static bool operator !=(Picky a, Picky b)
	{
		return !(a == b);
	}

	public override bool Equals(object? obj)
	{
		return obj is Picky other && other.Value == Value;
	}

	public override int GetHashCode()
	{
		return Value;
	}
}

public sealed class Box : IBoxLike
{
	public static int Calls;

	public Picky? Inner { get; set; }
	public Plain? Other { get; set; }
}

public sealed class Plain
{
	public int  Value { get; set; }
	public Kind Kind  { get; set; }
}

public sealed class Boxes(Box[] rows)
{
	public IQueryable<Box> Rows { get; } = rows.AsQueryable();
}
