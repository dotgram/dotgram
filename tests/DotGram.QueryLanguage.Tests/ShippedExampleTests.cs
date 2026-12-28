using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using LinqToDB;
using LinqToDB.Data;
using LinqToDB.DataProvider.SQLite;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>
/// The examples of the package's README, skill and reference page, run rather than read: each
/// holds what the page says it gives, over the smallest context of the page's shape.
/// </summary>
public sealed class ShippedExampleTests
{
	public sealed class AppOrder
	{
		public int      Id       { get; set; }
		public int      TenantId { get; set; }
		public string   Status   { get; set; } = "";
		public decimal  Total    { get; set; }
		public DateTime Created  { get; set; }
		public decimal  Margin   { get; set; }
		public byte[]?  Blob     { get; set; }
	}

	public sealed class AppDb(int tenant)
	{
		public int TenantId { get; } = tenant;

		public IQueryable<AppOrder> Orders { get; } = new[]
		{
			new AppOrder { Id = 1, TenantId = 1, Status = "paid", Total = 120.50m, Created = new DateTime(2026, 11, 1), Margin = 10m, Blob = [1, 2, 3] },
			new AppOrder { Id = 2, TenantId = 1, Status = "new",  Total = 80.00m,  Created = new DateTime(2026, 11, 2), Margin = 30m },
			new AppOrder { Id = 3, TenantId = 1, Status = "paid", Total = 250.00m, Created = new DateTime(2026, 11, 3), Margin = 50m },
			new AppOrder { Id = 4, TenantId = 2, Status = "paid", Total = 999.00m, Created = new DateTime(2026, 11, 4), Margin = 90m },
		}.AsQueryable();
	}

	/// <summary>The README's model, as it declares it.</summary>
	static QueryModel<AppDb> Model()
	{
		var builder = new QueryModelBuilder<AppDb>();

		builder.Entity("orders", db => db.Orders.Where(o => o.TenantId == db.TenantId))
			.Column("id",      o => o.Id)
			.Column("status",  o => o.Status)
			.Column("total",   o => o.Total)
			.Column("created", o => o.Created)
			.Column("margin",  o => o.Margin, QueryUse.Filter);

		return builder.Build();
	}

	[Fact]
	public async Task TheFirstExampleOfTheReadme()
	{
		var json = await Model().ToJsonAsync(new AppDb(1), "from orders where total > 100 order by total desc take 2 select id, total", cancellationToken: TestContext.Current.CancellationToken);

		Assert.Equal("""{"status":"started","columns":["id","total"],"rows":[[3,250.00],[1,120.50]],"count":2,"truncated":false,"result":"completed"}""", json);
	}

	[Fact]
	public void ThePosterTextReads()
	{
		var info = Model().Describe(
			"""
			from orders
			where status in @statuses && total >= @min
			order by created desc, id
			take 20
			select id, total, created
			""");

		Assert.Equal(["id", "total", "created"], info.Columns.Select(c => c.Name));
		Assert.Equal(["statuses", "min"], info.Parameters.Select(p => p.Name));
	}

	/// <summary>The query drawn in docs/images/ql-flow.svg, over a model that declares `like`.</summary>
	[Fact]
	public void TheQueryOfThePictureReads()
	{
		var builder = new QueryModelBuilder<IQueryable<Book>>();

		builder.Entity("books", books => books)
			.Column("title",  b => b.Title)
			.Column("author", b => b.Author)
			.Column("year",   b => b.Year);
		builder.Like((s, p) => s == p);

		var info = builder.Build().Describe(
			"""
			from books
			where author like 'Strug%'
			order by year desc
			take 20
			select title, year
			""");

		Assert.Equal(["title", "year"], info.Columns.Select(c => c.Name));
	}

	public sealed record Book(string Title, string Author, int Year);

	[Fact]
	public void AFilterOnlyFieldIsTestedNeverReturned()
	{
		var model = Model();

		Assert.Single(model.QueryData(new AppDb(1), "from orders where margin > 40 select id").ToList());
		Assert.Equal(QueryErrorCode.UnknownName, Assert.Throws<QueryException>(() => model.QueryData(new AppDb(1), "from orders select margin")).Error.Code);
	}

	// ── The web endpoint ──

	sealed record QueryRequest(string Text, Dictionary<string, JsonElement>? Values);

	/// <summary>The README's <c>Values</c> and <c>Read</c>, as they are written there.</summary>
	static Dictionary<string, object?>? Values(QueryInfo info, Dictionary<string, JsonElement>? given)
	{
		return given?.ToDictionary(v => v.Key, v => Read(v.Value, info.Parameters.FirstOrDefault(p => string.Equals(p.Name, v.Key, StringComparison.OrdinalIgnoreCase))?.Type));
	}

	static object? Read(JsonElement value, QueryValueType? type)
	{
		switch (value.ValueKind)
		{
			case JsonValueKind.Number:
				return type switch
				{
					QueryValueType.Int     => value.TryGetInt32(out var small)   ? small : (object)value.GetDouble(),
					QueryValueType.Long    => value.TryGetInt64(out var large)   ? large : (object)value.GetDouble(),
					QueryValueType.Decimal => value.TryGetDecimal(out var exact) ? exact : (object)value.GetDouble(),
					_              => (object)value.GetDouble(),
				};

			case JsonValueKind.String: return value.GetString();
			case JsonValueKind.True:   return true;
			case JsonValueKind.False:  return false;
			case JsonValueKind.Array:  return value.EnumerateArray().Select(item => Read(item, type)).ToList();
			default:                   return null;
		}
	}

	/// <summary>What the endpoint does with a request: the document, or the refusal it answers 400 with.</summary>
	static async Task<string> Endpoint(string body)
	{
		var request = JsonSerializer.Deserialize<QueryRequest>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
		var model   = Model();

		try
		{
			var values = Values(model.Describe(request.Text), request.Values);

			return await model.ToJsonAsync(new AppDb(1), request.Text, values);
		}
		catch (QueryException e)
		{
			return e.Error.ToJson();
		}
	}

	[Fact]
	public async Task TheEndpointTakesValuesFromJson()
	{
		var json = await Endpoint("""{"text":"from orders where status in @statuses && total >= @min order by id select id","values":{"statuses":["paid","new"],"min":100.5}}""");

		Assert.Equal("""{"status":"started","columns":["id"],"rows":[[1],[3]],"count":2,"truncated":false,"result":"completed"}""", json);

		// A JSON integer is read as the int its parameter is; a fraction stays a double, which an int does not take.
		Assert.Equal("""{"status":"started","columns":["id"],"rows":[[3]],"count":1,"truncated":false,"result":"completed"}""", await Endpoint("""{"text":"from orders where id == @id select id","values":{"id":3}}"""));
		Assert.Contains("\"code\":\"Parameter\"", await Endpoint("""{"text":"from orders where id == @id select id","values":{"id":3.5}}"""), StringComparison.Ordinal);

		var refused = await Endpoint("""{"text":"from orders where price > 1"}""");

		Assert.Equal("""{"status":"error","error":{"code":"UnknownName","message":"Unknown name `price`.","position":18}}""", refused);
	}

	[Fact]
	public void FormatsAsTheReadmeRegistersThem()
	{
		var builder = new QueryModelBuilder<AppDb>()
			.Format<byte[]>(b => Convert.ToBase64String(b))
			.Format<DateTime>(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

		builder.Entity("orders", db => db.Orders.Where(o => o.TenantId == db.TenantId)).Column("id", o => o.Id).Column("created", o => o.Created).Column("blob", o => o.Blob);

		var rows = builder.Build().QueryJsonRow(new AppDb(1), "from orders order by id take 2").ToList();

		Assert.Equal(["[1,\"2026-11-01\",\"AQID\"]", "[2,\"2026-11-02\",null]"], rows);
	}

	// ── The reference page ──

	public sealed class ShopOrder
	{
		public int     Id       { get; set; }
		public int     TenantId { get; set; }
		public decimal Total    { get; set; }
	}

	public sealed class ShopAttribute
	{
		public int    OrderId { get; set; }
		public string Name    { get; set; } = "";
		public string Value   { get; set; } = "";
	}

	public sealed class ShopLine
	{
		public int OrderId { get; set; }
	}

	public sealed class ShopDb(IDataContext db, int tenant)
	{
		public int TenantId { get; } = tenant;

		public IQueryable<ShopOrder>     Orders     { get; } = db.GetTable<ShopOrder>();
		public IQueryable<ShopAttribute> Attributes { get; } = db.GetTable<ShopAttribute>();
		public IQueryable<ShopLine>      Lines      { get; } = db.GetTable<ShopLine>();
	}

	[Fact]
	public void AComputedValueComesFromTheSource()
	{
		using var db = new DataConnection(new DataOptions().UseSQLite("Data Source=:memory:"));

		db.CreateTable<ShopOrder>();
		db.CreateTable<ShopAttribute>();
		db.CreateTable<ShopLine>();

		db.Insert(new ShopOrder { Id = 1, TenantId = 1, Total = 120m });
		db.Insert(new ShopOrder { Id = 2, TenantId = 1, Total = 80m });
		db.Insert(new ShopOrder { Id = 3, TenantId = 2, Total = 999m });
		db.Insert(new ShopAttribute { OrderId = 1, Name = "color", Value = "red" });
		db.Insert(new ShopAttribute { OrderId = 2, Name = "color", Value = "blue" });
		db.Insert(new ShopLine { OrderId = 2 });
		db.Insert(new ShopLine { OrderId = 2 });

		var builder = new QueryModelBuilder<ShopDb>();

		builder.Entity("orders", db => db.Orders
				.Where(o => o.TenantId == db.TenantId)
				.Select(o => new
				{
					o.Id,
					o.Total,
					Color = db.Attributes.Where(a => a.OrderId == o.Id && a.Name == "color").Select(a => a.Value).FirstOrDefault(),
					Lines = db.Lines.Count(l => l.OrderId == o.Id),
				}))
			.Column("id",    o => o.Id)
			.Column("total", o => o.Total)
			.Column("color", o => o.Color)
			.Column("lines", o => o.Lines);

		var model   = builder.Build();
		var context = new ShopDb(db, 1);

		var rows = model.QueryJsonRow(context, "from orders where color != 'green' order by lines desc select id, color, lines").ToList();

		Assert.Equal(["[2,\"blue\",2]", "[1,\"red\",0]"], rows);

		// A field the text does not use is not in the statement.
		var sql = LinqExtensions.ToSqlQuery(model.QueryData(context, "from orders select id")).Sql;

		Assert.DoesNotContain(nameof(ShopAttribute), sql, StringComparison.Ordinal);
		Assert.DoesNotContain(nameof(ShopLine), sql, StringComparison.Ordinal);
		Assert.Contains(nameof(ShopOrder), sql, StringComparison.Ordinal);
	}

	// ── The skill ──

	[Fact]
	public void TheSkillsValues()
	{
		var values = new Dictionary<string, object?> { ["min"] = 100, ["statuses"] = new[] { "paid", "new" } };

		var rows = Model().QueryData(new AppDb(1), "from orders where total > @min && status in @statuses select id", values).ToList();

		Assert.Equal([1, 3], rows.Select(r => (int)r[0]!));
	}

	[Fact]
	public void CountAndAnyFollowTheRows()
	{
		var rows = Model().QueryJsonRow(new AppDb(1), "from orders where total > 100 select id");

		Assert.Equal(2, rows.Count());
		Assert.True(rows.Any());
	}
}
