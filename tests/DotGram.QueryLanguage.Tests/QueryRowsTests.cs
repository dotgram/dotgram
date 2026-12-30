using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>
/// <see cref="QueryModel{TContext}.QueryRows{T}"/>: the text filters, the host orders, pages and projects the entity's
/// rows itself, on SQLite and SQL Server and in memory.
/// </summary>
[Collection(nameof(Databases))]
public sealed class QueryRowsTests(Databases databases)
{
	static readonly QueryModel<Shop> Model = Shop.Model();

	/// <summary>The tenant's own rows, as the source gives them.</summary>
	static readonly Order[] Mine = [.. Shop.Rows().Where(o => o.TenantId == 1)];

	Shop Context(string provider, int tenant = 1)
	{
		return provider == "Memory" ? Shop.InMemory(tenant) : Shop.Of(databases.Get(provider), tenant);
	}

	public static IEnumerable<TheoryDataRow<string>> Providers()
	{
		yield return new TheoryDataRow<string>("Memory");

		foreach (var provider in Databases.Providers())
			yield return provider;
	}

	static QueryError Refused(string text, QueryModel<Shop>? model = null)
	{
		return Assert.Throws<QueryException>(() => (model ?? Model).QueryRows<Order>(Shop.InMemory(), text)).Error;
	}

	[Theory]
	[MemberData(nameof(Providers))]
	public void TheHostOrdersAndPagesTheRowsTheTextKeeps(string provider)
	{
		var skip = 3;
		var take = 4;

		var rows = Model.QueryRows<Order>(Context(provider), "from orders where qty > @low && status is not null", Rows.Values(new { low = 1 }))
			.OrderByDescending(o => o.Total)
			.ThenBy(o => o.Id)
			.Skip(skip)
			.Take(take)
			.Select(o => o.Id)
			.ToList();

		var expected = Mine
			.Where(o => o.Qty > 1 && o.Status != null)
			.OrderByDescending(o => o.Total)
			.ThenBy(o => o.Id)
			.Skip(skip)
			.Take(take)
			.Select(o => o.Id);

		Assert.Equal(4, rows.Count);
		Assert.Equal(expected, rows);
	}

	[Theory]
	[MemberData(nameof(Providers))]
	public void ALetTheWheresReadLeavesTheEntityRows(string provider)
	{
		var rows = Model.QueryRows<Order>(Context(provider), "from orders let net = total - total / 5 where net > 100")
			.OrderBy(o => o.Id)
			.Take(3)
			.ToList();

		Assert.Equal(Mine.Where(o => o.Total - o.Total / 5 > 100).OrderBy(o => o.Id).Take(3).Select(o => o.Id), rows.Select(o => o.Id));
		Assert.Equal(rows[0].Customer, Mine.Single(o => o.Id == rows[0].Id).Customer);
	}

	[Theory]
	[MemberData(nameof(Providers))]
	public void TheSourceChoosesTheRows(string provider)
	{
		var mine   = Model.QueryRows<Order>(Context(provider, tenant: 2), "from orders").OrderBy(o => o.Id).Select(o => o.Id).ToList();
		var others = Shop.Rows().Where(o => o.TenantId == 2).Select(o => o.Id);

		Assert.Equal(others, mine);
	}

	[Fact]
	public void NoBoundOnTheRowsIsAdded()
	{
		var model = Shop.Model(new QueryOptions { MaxRows = 2 });

		Assert.Equal(20, model.QueryRows<Order>(Shop.InMemory(), "from orders").Count());
		Assert.DoesNotContain("Take", model.QueryRows<Order>(Shop.InMemory(), "from orders where id > 1").Expression.ToString(), StringComparison.Ordinal);
	}

	[Fact]
	public void WithoutTheTypeTheRowsAreTheEntitysAllTheSame()
	{
		var rows = Model.QueryRows(Shop.InMemory(), "from orders where id < 3");

		Assert.Equal(typeof(Order), rows.ElementType);
		Assert.Equal([1, 2], rows.Cast<Order>().OrderBy(o => o.Id).Select(o => o.Id));
	}

	[Fact]
	public void ATypeTheRowsConvertToIsTaken()
	{
		Assert.Equal(20, Model.QueryRows<object>(Shop.InMemory(), "from orders").Count());
	}

	/// <summary>The text chooses the entity: one whose rows are not the type asked for is a name the model does not have.</summary>
	[Fact]
	public void AnEntityOfAnotherTypeIsAnUnknownName()
	{
		var error = Assert.Throws<QueryException>(() => Model.QueryRows<Customer>(Shop.InMemory(), "from ORDERS where id > 1")).Error;

		Assert.Equal((QueryErrorCode.UnknownName, (int?)5, "Unknown entity `ORDERS`."), (error.Code, error.Position, error.Message));
	}

	[Theory]
	[InlineData("from orders where id > 1 order by id",     25, "The caller orders the rows: `order by` is not taken here.")]
	[InlineData("from orders orderby id descending",        12, "The caller orders the rows: `order by` is not taken here.")]
	[InlineData("from orders where id > 1 skip 10",         25, "The caller pages the rows: `skip` is not taken here.")]
	[InlineData("from orders take 10 where id > 1",         12, "The caller pages the rows: `take` is not taken here.")]
	[InlineData("from orders select id",                    12, "The rows are the entity's own: `select` is not taken here.")]
	[InlineData("from orders select *",                     12, "The rows are the entity's own: `select` is not taken here.")]
	[InlineData("from orders where id > 1 select Count(*)", 25, "The rows are the entity's own: `select` is not taken here.")]
	public void OrderingPagingAndProjectionAreRefusedAtTheirClause(string text, int position, string message)
	{
		var error = Refused(text);

		Assert.Equal((QueryErrorCode.Syntax, (int?)position, message), (error.Code, error.Position, error.Message));
	}

	/// <summary>The text is read and bound as for every other method: its own errors come first, the uses of fields hold.</summary>
	[Fact]
	public void TheTextIsHeldToTheSameRules()
	{
		Assert.Equal(QueryErrorCode.UnknownName, Refused("from orders where rank > 3").Code);
		Assert.Equal(QueryErrorCode.UnknownName, Refused("from orders where note == 'n1'").Code);
		Assert.Equal(QueryErrorCode.Limit, Refused("from orders where id > 1", Shop.Model(new QueryOptions { MaxTextLength = 10 })).Code);
		Assert.Equal(QueryErrorCode.Parameter, Assert.Throws<QueryException>(() => Model.QueryRows<Order>(Shop.InMemory(), "from orders where id > @low")).Error.Code);
	}

	/// <summary>The salary is Filter alone: a text filters by it, directly or through a `let`, and only the host reads it from the rows it returns.</summary>
	[Theory]
	[InlineData("from orders where salary > 1015")]
	[InlineData("from orders let s = salary where s > 1015")]
	[InlineData("from orders let s = salary let t = s - 15 where t > 1000")]
	public void AFieldTheTextMayFilterByFilters(string text)
	{
		var rows = Model.QueryRows<Order>(Shop.InMemory(), text).Select(o => o.Id).OrderBy(id => id);

		Assert.Equal([16, 17, 18, 19, 20], rows);
	}

	/// <summary>The text returns no columns: an entity with no field to return is a filter all the same.</summary>
	[Fact]
	public void AnEntityWithNoFieldWithSelectIsFiltered()
	{
		var builder = new QueryModelBuilder<Shop>();

		builder.Entity("orders", s => s.AllOrders.Where(o => o.TenantId == s.Tenant))
			.Column("id",     o => o.Id,     QueryUse.Filter)
			.Column("salary", o => o.Salary, QueryUse.Filter);

		var model = builder.Build();

		Assert.Equal(QueryErrorCode.Type, Assert.Throws<QueryException>(() => model.QueryData(Shop.InMemory(), "from orders where id > 18")).Error.Code);
		Assert.Equal([19, 20], model.QueryRows<Order>(Shop.InMemory(), "from orders where id > 18").Select(o => o.Id).OrderBy(id => id));
		Assert.Equal([20], model.QueryRows<Order>(Shop.InMemory(), "from orders let s = salary where s > 1019").Select(o => o.Id));
	}

	/// <summary>More fields than MaxColumns are not counted: none of them is returned by the text.</summary>
	[Theory]
	[MemberData(nameof(Providers))]
	public void AnEntityWiderThanMaxColumnsIsFiltered(string provider)
	{
		var model = Shop.Model(new QueryOptions { MaxColumns = 5 });

		Assert.Equal(QueryErrorCode.Limit, Assert.Throws<QueryException>(() => model.QueryData(Context(provider), "from orders where id > 18")).Error.Code);
		Assert.Equal([19, 20], model.QueryRows<Order>(Context(provider), "from orders where id > 18").OrderBy(o => o.Id).Select(o => o.Id).ToList());
	}

	/// <summary>A `let` read by a `where` needs only Filter, and still every bit of it: a field with Select or Sort alone is not there.</summary>
	[Theory]
	[InlineData("from orders let n = note where n == 'n1'")]
	[InlineData("from orders let r = rank where r > 3")]
	public void ALetTheWheresReadNeedsFilter(string text)
	{
		Assert.Equal((QueryErrorCode.UnknownName, (int?)20), (Refused(text).Code, Refused(text).Position));
	}

	/// <summary>The clause is refused before the rest of the text is checked, and the entity's type before the values.</summary>
	[Fact]
	public void TheRefusalsOfThisMethodComeFirst()
	{
		var model = Shop.Model(new QueryOptions { MaxSkip = 5 });

		Assert.Equal((QueryErrorCode.Syntax, (int?)12), (Refused("from orders skip 10", model).Code, Refused("from orders skip 10", model).Position));
		Assert.Equal((QueryErrorCode.Syntax, (int?)30), (Refused("from orders where nothing > 1 order by id").Code, Refused("from orders where nothing > 1 order by id").Position));
		Assert.Equal(QueryErrorCode.UnknownName, Assert.Throws<QueryException>(() => Model.QueryRows<Customer>(Shop.InMemory(), "from orders where id > @low")).Error.Code);
	}

	/// <summary>The same text binds as a filter here and as a query elsewhere: the two bindings are cached apart.</summary>
	[Fact]
	public void TheBindingOfAFilterIsNotTheBindingOfAQuery()
	{
		var model = Shop.Model(new QueryOptions { MaxColumns = 5 });
		var text  = "from orders let s = salary where s > 1015";

		Assert.Equal(5, model.QueryRows<Order>(Shop.InMemory(), text).Count());
		Assert.Throws<QueryException>(() => model.QueryData(Shop.InMemory(), text));
		Assert.Equal(5, model.QueryRows<Order>(Shop.InMemory(), text).Count());
	}

	/// <summary>
	/// QL's <c>nulls first</c> and <c>nulls last</c> as a host writes them: a key that ranks the nulls, ahead of the value.
	/// The rows agree with the text's own <c>order by</c>.
	/// </summary>
	[Theory]
	[MemberData(nameof(Providers))]
	public void NullsFirstAndLastAsTheHostWritesThem(string provider)
	{
		var context = Context(provider);
		var rows    = Model.QueryRows<Order>(context, "from orders");

		var last  = rows.OrderBy(o => o.Priority == null ? 1 : 0).ThenBy(o => o.Priority).ThenBy(o => o.Id).Select(o => o.Id).ToList();
		var first = rows.OrderBy(o => o.Priority == null ? 0 : 1).ThenByDescending(o => o.Priority).ThenBy(o => o.Id).Select(o => o.Id).ToList();

		Assert.Equal(Model.QueryData(context, "from orders order by priority nulls last, id select id").Select(r => (int)r[0]!), last);
		Assert.Equal(Model.QueryData(context, "from orders order by priority desc nulls first, id select id").Select(r => (int)r[0]!), first);
	}
}
