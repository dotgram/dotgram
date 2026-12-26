using System;
using System.Linq;
using System.Text;
using System.Threading;

using Xunit;

namespace DotGram.QueryLanguage.Tests;

/// <summary>
/// A host that raises the bounds on nesting as far as they go is answered as it asked: a query nested
/// twenty thousand levels deep is read, checked, bound and translated on a thread of 256 KiB, because
/// every walk of the text and of what it binds to goes on on a stack of its own where the one it is on
/// runs low.
/// </summary>
/// <remarks>
/// By default the bounds keep a query a few dozen levels deep and none of this is reached. A stack
/// overflow is not an exception, so a walk that stops checking takes the test host down with it, as
/// every test of this trait does.
/// </remarks>
[Trait("Stack", "small")]
public sealed class DeepQueryTests
{
	const int Depth = 20_000;

	[Fact]
	public void A_query_as_deep_as_the_host_allows_is_read_on_a_small_stack()
	{
		var options = QueryOptions.Default with
		{
			MaxTextLength  = int.MaxValue,
			MaxSyntaxDepth = int.MaxValue,
			MaxNodes       = int.MaxValue,
			MaxTreeDepth   = int.MaxValue,
		};

		var model = Shop.Model(options);
		var text  = "from orders where " + Repeated("!(", Depth) + "active" + Repeated(")", Depth) + " select id";

		Exception? failed = null;
		var        read   = default(IQueryable<object?[]>);

		var thread = new Thread(
			() =>
			{
				try
				{
					read = model.QueryData(Shop.InMemory(), text);
				}
				catch (Exception thrown)
				{
					failed = thrown;
				}
			},
			256 * 1024);

		thread.Start();
		thread.Join();

		Assert.Null(failed);
		Assert.NotNull(read);
	}

	static string Repeated(string piece, int count)
	{
		var built = new StringBuilder(piece.Length * count);

		for (var at = 0; at < count; at++)
			built.Append(piece);

		return built.ToString();
	}
}
