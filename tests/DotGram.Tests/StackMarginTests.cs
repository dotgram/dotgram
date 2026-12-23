using System;
using System.Reflection;
using System.Threading;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A list read at the depth where the stack first runs low is handed to another stack a few times, not once an item.
/// </summary>
/// <remarks>
/// <para>
/// A reading handed off comes back to the stack that ran low, as low as it was. If the probe found it just as low again,
/// every item of a list that begins at that depth would be handed off on its own: a hundred thousand items were a hundred
/// thousand hand-offs, two to five seconds where one level up or down took five milliseconds. The address probe leaves
/// room below the first hand-off (<c>Machine.Slack</c>), so the items after it are read where they stand.
/// </para>
/// <para>
/// This holds the first margin only. A list whose items stand where that room ends is still handed off once an item
/// (<c>Machine.Slack</c> says why no floor can close that); it is not held here.
/// </para>
/// <para>
/// Read on a thread of 256 KiB, so that the margin is a few hundred levels down rather than tens of thousands, and swept
/// over the depths around it: which depth a list of one first hands off at moves with the frames the runtime compiled, and
/// the window holds it wherever it moved. The count probe (below .NET 5) is left out: it asks again at every entry once it
/// has handed off once, and has no address to leave room by.
/// </para>
/// </remarks>
[Trait("Stack", "small")]
public sealed class StackMarginTests
{
	/// <summary>The scratch skeleton of JSON: two kinds of bracket, lists between them, and a leaf.</summary>
	const string Grammar =
		"trivia = none\n" +
		"V = '[' & (V & (',' & V)*)? & ']' | '{' & (V & (',' & V)*)? & '}' | 'x'\n" +
		"parse V\n";

	/// <summary>The hand-off hook, counting, and the reading the test calls.</summary>
	const string Members =
		"\n#nullable enable\n" +
		"public static int Handed;\n" +
		"static partial void OnHandingOff(ref object? state) { global::System.Threading.Interlocked.Increment(ref Handed); }\n" +
		"public static bool Read(string text) { return TryParseV(text).IsSuccess; }\n";

	/// <summary>How many hand-offs a list at the margin may take, whatever its length.</summary>
	/// <remarks>
	/// One where the first item's descent runs the stack low, and one more where the reading on the stack it went to is
	/// itself at a margin; a list that grew them by its length is what this test is for.
	/// </remarks>
	const int Few = 2;

	/// <summary>How many depths on either side of the margin are read.</summary>
	const int Window = 12;

	[Fact]
	public void A_list_at_the_depth_the_stack_runs_low_is_handed_off_a_few_times_and_not_once_an_item()
	{
		var host = Compile();

		// Settled first: the runtime promotes the readers once they are hot, and a promoted frame is thinner.
		for (var turn = 0; turn < 3; turn++)
			Read(host, Text(4_000, 1_000));

		foreach (var items in new[] { 1_000, 10_000, 100_000 })
		{
			var margin = Margin(host);

			for (var depth = Math.Max(1, margin - Window); depth <= margin + Window; depth++)
			{
				var (read, handed) = Read(host, Text(depth, items));

				Assert.True(read, $"{items} items at depth {depth} were refused");

				Assert.True(
					handed <= Few,
					$"{items} items at depth {depth} (the margin at {margin}) were handed off {handed} times; a list at the " +
					"margin is handed off where it runs the stack low and goes on where it stands, not once an item.");
			}
		}
	}

	/// <summary>The least depth at which a list of one is handed off.</summary>
	static int Margin(Type host)
	{
		var low  = 1;
		var high = 64_000;

		Assert.True(Read(host, Text(high, 1)).Handed > 0, $"a list of one at depth {high} was never handed off");

		while (high - low > 1)
		{
			var middle = (low + high) / 2;

			if (Read(host, Text(middle, 1)).Handed > 0)
				high = middle;
			else
				low = middle;
		}

		return high;
	}

	/// <summary><paramref name="items"/> leaves between commas, inside <paramref name="depth"/> brackets.</summary>
	static string Text(int depth, int items)
	{
		var text = new System.Text.StringBuilder(2 * depth + 2 * items);

		text.Append('[', depth).Append('x');

		for (var item = 1; item < items; item++)
			text.Append(",x");

		return text.Append(']', depth).ToString();
	}

	/// <summary>Reads the text on a thread of 256 KiB, and counts the hand-offs.</summary>
	static (bool Read, int Handed) Read(Type host, string text)
	{
		var field  = host.GetField("Handed")!;
		var read   = false;
		var thrown = default(Exception);

		field.SetValue(null, 0);

		var thread = new Thread(
			() =>
			{
				try
				{
					read = (bool)host.GetMethod("Read")!.Invoke(null, [text])!;
				}
				catch (TargetInvocationException caught)
				{
					thrown = caught.InnerException;
				}
			},
			256 * 1024);

		thread.Start();
		thread.Join();

		Assert.Null(thrown);

		return (read, (int)field.GetValue(null)!);
	}

	/// <summary>The grammar, compiled for .NET 5 and later, where the probe is an address.</summary>
	static Type Compile()
	{
		var result = GramCompiler.Compile(Grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var source = Assert.Single(result.Sources).Text;

		Assert.Contains("StackAt_DotGram() < this.stackFloor", source, StringComparison.Ordinal);

		return EmittedCode.Compile(source, declarationMembers: Members, symbols: ["NET5_0_OR_GREATER"]).GetType("Grammar")!;
	}
}
