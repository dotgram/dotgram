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

	/// <summary>A `select` makes the rows something else than the entity: `*` too, after which names read its columns, and aggregates.</summary>
	[Theory]
	[InlineData("from orders select id",                              12)]
	[InlineData("from orders select *",                               12)]
	[InlineData("from orders where id > 1 select Count(*)",           25)]
	[InlineData("from orders order by id take 5 select * where id > 1", 31)]
	public void ASelectIsRefusedAtItsClause(string text, int position)
	{
		var error = Refused(text);

		Assert.Equal((QueryErrorCode.Syntax, (int?)position, "The rows are the entity's own: `select` is not taken here."), (error.Code, error.Position, error.Message));
	}

	/// <summary>The author's order and page are the author's: kept as written, under the uses and bounds of every method.</summary>
	[Theory]
	[MemberData(nameof(Providers))]
	public void TheAuthorsOrderAndPageAreKept(string provider)
	{
		var rows = Model.QueryRows<Order>(Context(provider), "from orders where qty > 0 orderby rank descending skip 2 take 3").Select(o => o.Id).ToList();

		Assert.Equal(Mine.Where(o => o.Qty > 0).OrderByDescending(o => o.Rank).Skip(2).Take(3).Select(o => o.Id), rows);
		Assert.Equal([1, 2, 3], Model.QueryRows<Order>(Context(provider), "from orders let r = rank order by r desc take 3").Select(o => o.Id).ToList());
		Assert.Equal(QueryErrorCode.UnknownName, Refused("from orders order by salary").Code);
		Assert.Equal(QueryErrorCode.UnknownName, Refused("from orders let s = salary order by s").Code);
		Assert.Equal(QueryErrorCode.Limit, Refused("from orders skip 10", Shop.Model(new QueryOptions { MaxSkip = 5 })).Code);
	}

	/// <summary>
	/// The host's calls after the author's: its Take gives the smaller of the two, its Skip skips on from the author's,
	/// or within the author's page, and its order sorts the rows the author's page kept.
	/// </summary>
	[Theory]
	[MemberData(nameof(Providers))]
	public void TheHostsCallsComposeWithTheAuthors(string provider)
	{
		var context = Context(provider);

		List<int> Ids(string text, Func<IQueryable<Order>, IQueryable<Order>> host)
		{
			return host(Model.QueryRows<Order>(context, text)).Select(o => o.Id).ToList();
		}

		Assert.Equal([1, 2, 3, 4, 5],                  Ids("from orders order by id take 10", q => q.Take(5)));
		Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10],  Ids("from orders order by id take 10", q => q.Take(20)));
		Assert.Equal([9, 10, 11],                      Ids("from orders order by id skip 5", q => q.Skip(3).Take(3)));
		Assert.Equal([4, 5, 6, 7, 8, 9, 10],           Ids("from orders order by id take 10", q => q.Skip(3).Take(20)));
		Assert.Equal([16, 17, 18],                     Ids("from orders order by id desc take 5", q => q.OrderBy(o => o.Id).Take(3)));
		Assert.Equal([.. Enumerable.Range(1, 20)],     Ids("from orders order by id desc", q => q.OrderBy(o => o.Id)));

		// LINQ to Objects sorts stably, and linq2db writes the author's keys after the host's: they break the host's ties.
		Assert.Equal(Mine.OrderBy(o => o.Customer).ThenByDescending(o => o.Id).Select(o => o.Id), Ids("from orders order by id desc", q => q.OrderBy(o => o.Customer)));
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

		Assert.Equal((QueryErrorCode.Syntax, (int?)20), (Refused("from orders skip 10 select id", model).Code, Refused("from orders skip 10 select id", model).Position));
		Assert.Equal((QueryErrorCode.Syntax, (int?)30), (Refused("from orders where nothing > 1 select id").Code, Refused("from orders where nothing > 1 select id").Position));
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
