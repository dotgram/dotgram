using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary><see cref="QueryInfo.Fields"/>: the rows entry, then the fields the built query reads, in model order.</summary>
public sealed class FieldsTests
{
	static readonly QueryModel<Shop> Model = Shop.Model();

	[Theory]
	// Columns, in model order and once each, however the text writes them.
	[InlineData("from orders select total, id, total as again",                              "id total")]
	[InlineData("from orders o select o.total, Total as other",                              "total")]
	[InlineData("from orders select customer.Length as n, total + qty as sum",               "total qty customer")]
	// Filters and sorts.
	[InlineData("from orders where qty > 1 && status == \"paid\" select id",                   "id status qty")]
	[InlineData("from orders where total between qty and big select id",                     "id total qty big")]
	[InlineData("from orders where qty in (priority, 2) && customer like status select id",  "id status qty priority customer")]
	[InlineData("from orders where salary > 1 select id",                                    "id salary")]
	[InlineData("from orders order by rank, created desc nulls last select id",              "id created rank")]
	[InlineData("from orders where priority is null select id",                              "id priority")]
	// A `let` something reads, directly or through another.
	[InlineData("from orders let a = qty let b = a * 2 where b > 1 select id",               "id qty")]
	[InlineData("from orders let net = total order by net select id",                        "id total")]
	[InlineData("from orders let net = total select net",                                    "total")]
	[InlineData("from orders select id, qty as n where n > 1",                               "id qty")]
	// A `let` or a column nothing reads.
	[InlineData("from orders let net = total select id",                                     "id")]
	[InlineData("from orders let a = qty let b = a * 2 select id",                           "id")]
	[InlineData("from orders select id, total select id",                                    "id")]
	[InlineData("from orders select * select id",                                            "id")]
	// Aggregates.
	[InlineData("from orders select Count(*) as c",                                          "")]
	[InlineData("from orders select Sum(total) as t, Count(shipped) as s",                   "total shipped")]
	[InlineData("from orders where qty > 1 select Count(*) as c",                            "qty")]
	[InlineData("from orders select Count(*) as c, Max(total) as m select c",                "")]
	public void TheFieldsAQueryReads(string text, string fields)
	{
		Assert.Equal(Entries(fields), Read(Model.Describe(text)));
		AssertTreesReadTheListedFields(text);
	}

	/// <summary>The list is held to the trees the query is run by: the members of the entity their calls read.</summary>
	[Theory]
	// `let`s read by `let`s, and ones that shadow a field or each other's sources.
	[InlineData("from orders let a = qty let b = a + 1 let c = b * 2 where c > 1 select id")]
	[InlineData("from orders let a = qty let b = a + 1 let c = b * 2 select id")]
	[InlineData("from orders let total = qty select total")]
	[InlineData("from orders let id = qty order by id select id")]
	[InlineData("from orders let status = qty where status > 1")]
	// `*` in every position.
	[InlineData("from orders select * let n = qty")]
	[InlineData("from orders let n = total select *")]
	[InlineData("from orders let n = total select *, qty as q")]
	[InlineData("from orders select id, *")]
	[InlineData("from orders select *, 1 as one select id, total")]
	[InlineData("from orders select id as total, *")]
	// Order by the name a `select` gave.
	[InlineData("from orders select id, total as sum order by sum select id")]
	[InlineData("from orders o select o.id, o.qty as n order by n desc nulls first select n")]
	// Aggregates, over `let`s and columns too.
	[InlineData("from orders let net = total * 2 select Sum(net) as s")]
	[InlineData("from orders select id, qty as n select Max(n) as m, Count(*) as c")]
	[InlineData("from orders let unused = big select Count(*) as c")]
	[InlineData("from orders order by total take 3 select Count(*) as c")]
	[InlineData("from orders select Max(total) as m, Count(*) as c select c")]
	[InlineData("from orders select Max(qty) as m select m + 1 as n")]
	// Parameters and members.
	[InlineData("from orders where qty in @list && @one == priority select id take @n")]
	[InlineData("from orders where customer like status && customer.Length > 1 select id skip @n")]
	public void AQuerysFieldsAreThoseItsTreesRead(string text)
	{
		AssertTreesReadTheListedFields(text);
	}

	/// <summary>The example on the reference page is what <c>Describe</c> lists.</summary>
	[Fact]
	public void TheFieldsOnTheReferencePageAreTheRealOnes()
	{
		const string text = "from orders where status == \"paid\" order by total select id";

		var directory = new DirectoryInfo(AppContext.BaseDirectory);

		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "docs", "query-language.md")))
			directory = directory.Parent;

		Assert.NotNull(directory);

		var page = File.ReadAllText(Path.Combine(directory.FullName, "docs", "query-language.md"));

		Assert.Contains("\n" + text + "\n→ " + string.Join(", ", Read(Model.Describe(text))) + "\n", page.Replace("\r\n", "\n"), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("from orders")]
	[InlineData("from orders select *")]
	[InlineData("from orders select 1 as one, *")]
	public void EveryFieldWithSelectIsReadWhereTheWholeRowIsReturned(string text)
	{
		var info = Model.Describe(text);

		Assert.Equal(Entries(string.Join(" ", info.Columns.Select(c => c.Name).Where(n => n != "one"))), Read(info));
		Assert.DoesNotContain(info.Fields, f => f.Name is "rank" or "salary");
	}

	[Fact]
	public void TheRowsEntryIsMarkedAndComesFirst()
	{
		var fields = Model.Describe("FROM ORDERS SELECT ID").Fields;

		Assert.Equal([("orders", "*", true), ("orders", "id", false)], fields.Select(f => (f.Entity, f.Name, f.IsRows)));
	}

	[Theory]
	[InlineData("from orders",                                                     "")]
	[InlineData("from orders where salary > 1 order by total take 2",              "total salary")]
	[InlineData("from orders let net = qty let unused = big where net > 1",        "qty")]
	public void ARowsQueryReadsWhatItsClausesRead(string text, string fields)
	{
		Assert.Equal(Entries(fields), Read(Model.DescribeRows(text)));
	}

	/// <summary>The list is held to the tree <c>QueryRows</c> builds: the members of the entity its calls read.</summary>
	[Theory]
	[InlineData("from orders")]
	[InlineData("from orders where salary > 1 && customer like status order by rank, total desc take 2")]
	[InlineData("from orders let net = qty let unused = big where net in (priority, 2)")]
	[InlineData("from orders let a = total let b = a * 2 order by b skip 1")]
	public void ARowsQuerysFieldsAreThoseItsTreeReads(string text)
	{
		AssertTreeReads(Model.QueryRows<Order>(Shop.InMemory(), text).Expression, Model.DescribeRows(text));
	}

	[Fact]
	public void AFilterOnlyFieldReadThroughALetIsDescribedForRows()
	{
		const string text = "from orders let pay = salary where pay > 1";

		Assert.Equal(QueryErrorCode.UnknownName, Assert.Throws<QueryException>(() => Model.Describe(text)).Error.Code);

		var info = Model.DescribeRows(text);

		Assert.Empty(info.Columns);
		Assert.Equal(Entries("salary"), Read(info));
	}

	[Theory]
	[InlineData("from orders select id")]
	[InlineData("from orders where qty > 1 select *")]
	[InlineData("from orders select Count(*) as c")]
	public void ASelectIsRefusedAsQueryRowsRefusesIt(string text)
	{
		var described = Assert.Throws<QueryException>(() => Model.DescribeRows(text)).Error;
		var run       = Assert.Throws<QueryException>(() => Model.QueryRows(Shop.InMemory(), text)).Error;

		Assert.Equal((run.Code, run.Position, run.Message), (described.Code, described.Position, described.Message));
	}

	[Fact]
	public void ARowsDescriptionAsJson()
	{
		Assert.Equal(
			"""{"status":"started","columns":[],"parameters":[{"name":"low","type":"Int","nullable":true,"list":false}],"fields":[{"entity":"orders","name":"*"},{"entity":"orders","name":"qty"}],"result":"completed"}""",
			Model.DescribeRows("from orders where qty > @low").ToJson());
	}

	[Fact]
	public void TheFieldsAsJson()
	{
		var json = Model.Describe("from orders where qty > 1 select id").ToJson();

		Assert.EndsWith(
			"""
			"parameters":[],"fields":[{"entity":"orders","name":"*"},{"entity":"orders","name":"id"},{"entity":"orders","name":"qty"}],"result":"completed"}
			""",
			json,
			StringComparison.Ordinal);
	}

	static void AssertTreesReadTheListedFields(string text)
	{
		var info   = Model.Describe(text);
		var values = info.Parameters.ToDictionary(p => p.Name, p => p.IsList ? (object?)new[] { 1, 2 } : 1);

		AssertTreeReads(Model.QueryData(Shop.InMemory(), text, values).Expression,    info);
		AssertTreeReads(Model.QueryJsonRow(Shop.InMemory(), text, values).Expression, info);
	}

	static void AssertTreeReads(Expression tree, QueryInfo info)
	{
		var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		Collect(tree, read);

		// The tenant is the source's own, and no field of the model.
		read.Remove(nameof(Order.TenantId));

		var listed = info.Fields.Where(f => !f.IsRows).Select(f => f.Name);

		Assert.Equal(read.Order(StringComparer.OrdinalIgnoreCase), listed.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
	}

	/// <summary>The names of the members of <see cref="Order"/> the tree reads, over the nodes a query of the language is made of.</summary>
	static void Collect(Expression? node, HashSet<string> read)
	{
		switch (node)
		{
			case MemberExpression member:
				if (member.Member.DeclaringType == typeof(Order))
					read.Add(member.Member.Name);

				Collect(member.Expression, read);
				break;

			case MethodCallExpression call:
				Collect(call.Object, read);

				foreach (var argument in call.Arguments)
					Collect(argument, read);

				break;

			case LambdaExpression lambda:
				Collect(lambda.Body, read);
				break;

			case UnaryExpression unary:
				Collect(unary.Operand, read);
				break;

			case BinaryExpression binary:
				Collect(binary.Left,  read);
				Collect(binary.Right, read);
				break;

			case ConditionalExpression conditional:
				Collect(conditional.Test,    read);
				Collect(conditional.IfTrue,  read);
				Collect(conditional.IfFalse, read);
				break;

			case MemberInitExpression init:
				foreach (var binding in init.Bindings)
					Collect(((MemberAssignment)binding).Expression, read);

				break;

			case NewArrayExpression array:
				foreach (var item in array.Expressions)
					Collect(item, read);

				break;

			case null or ConstantExpression or ParameterExpression or NewExpression { Arguments.Count: 0 }:
				break;

			default:
				throw new InvalidOperationException(node.NodeType.ToString());
		}
	}

	static string[] Entries(string fields)
	{
		return ["orders.*", .. fields.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => "orders." + f)];
	}

	static string[] Read(QueryInfo info)
	{
		return [.. info.Fields.Select(f => f.Entity + "." + f.Name)];
	}
}
