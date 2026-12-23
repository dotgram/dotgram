using System;
using System.Linq;
using System.Threading.Tasks;

using LinqToDB.Internal.Linq;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>The databases for the tests that read linq2db's process-wide query cache counters.</summary>
/// <remarks>
/// A collection that runs with nothing beside it: the counters are static, so a query another test class runs at
/// the same time would count as a miss here. It has its own <see cref="Databases"/>, built after the parallel collections are done.
/// </remarks>
[CollectionDefinition(DisableParallelization = true)]
public sealed class AloneDatabases : ICollectionFixture<Databases>;

/// <summary>What reads the query cache's counters: it has the process to itself (<see cref="AloneDatabases"/>).</summary>
[Collection(typeof(AloneDatabases))]
public sealed class CachedQueryTests(Databases databases)
{
	/// <summary>
	/// Two models, one text: the provider caches one query for both, and each prints with its own formats and names,
	/// whether their calls take turns or run at once.
	/// </summary>
	[Theory]
	[MemberData(nameof(Databases.Providers), MemberType = typeof(Databases))]
	public void TwoModelsUnderOneCachedQueryPrintTheirOwn(string provider)
	{
		var a    = JsonQueryTests.Formatted("A:");
		var b    = JsonQueryTests.Formatted("B:");
		var mine = Shop.Rows().Where(o => o.TenantId == 1).OrderBy(o => o.Id).ToArray();

		const string text = "from orders order by id";

		void Check(QueryModel<Shop> model, string tag, bool asObject, LinqToDB.Data.DataConnection db)
		{
			var rows = model.QueryJsonRow(Shop.Of(db, 1), text, format: asObject ? QueryJsonFormat.Object : QueryJsonFormat.Array).ToList();

			Assert.Equal(mine.Select(o => JsonQueryTests.ExpectedFormatted(o, tag, asObject)), rows);
		}

		var shared = databases.Get(provider);

		Check(a, "A:", false, shared);
		Check(a, "A:", true, shared);

		var misses = Query<string>.CacheMissCount;

		for (var i = 0; i < 6; i++)
		{
			Check(i % 2 == 0 ? b : a, i % 2 == 0 ? "B:" : "A:", i % 3 == 0, shared);
		}

		Assert.Equal(misses, Query<string>.CacheMissCount);

		Parallel.For(0, 8, i =>
		{
			using var db = databases.Open(provider);

			for (var j = 0; j < 4; j++)
				Check((i + j) % 2 == 0 ? a : b, (i + j) % 2 == 0 ? "A:" : "B:", j % 2 == 0, db);
		});
	}
}
