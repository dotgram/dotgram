using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;

using DotGram.Grammar;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A compile the caller no longer wants ends soon after the caller says so, not when its analyses and
/// its emission have run to the end: the editor starts a compile on every edit, and one it has replaced
/// must not keep its processor and its memory for the tens of seconds a slow grammar takes.
/// </summary>
public sealed class CompileCancellationTests
{
	/// <summary>
	/// How long a compile of the grammar may go on after it was told to stop: a few times what the same
	/// machine takes, at this moment, to read and bind that grammar and stop there. Not a figure of seconds:
	/// the checkpoints are a fraction of a second of work apart, and what that is in time depends on how
	/// loaded the machine is (a compile took five seconds to stop at a load of a hundred and thirty and a
	/// third of a second on an idle one), so the bound is held to the machine's own pace as the test runs.
	/// </summary>
	internal static TimeSpan Bound(string grammar)
	{
		using var cancellation = new CancellationTokenSource();

		var read    = Stopwatch.StartNew();
		var options = new GramCompilerOptions { CancellationToken = cancellation.Token, Bound = _ => cancellation.Cancel() };

		Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile(grammar, options));

		return read.Elapsed * 12;
	}

	/// <summary>
	/// A statement list of that many statements, each its own keyword, in groups of forty, over values
	/// that end in a word nobody else spells, so that no compile kept from another test can answer for
	/// it. Every statement is a rule of its own, emitted as code of its own, so the compile is long for
	/// what it has to write and not for some analysis that a later generator may make fast: three
	/// thousand statements write over fifteen million characters and take seconds. A compile that ends
	/// before it is told to stop fails the tests that read this one: make the list longer, then.
	/// </summary>
	internal static string Statements(int count)
	{
		const int Group = 40;

		var text = new StringBuilder("Start = Statement*\nStatement = ");

		for (var group = 0; group * Group < count; group++)
			text.Append(group == 0 ? $"G{group}" : $" | G{group}");

		text.Append('\n');

		for (var group = 0; group * Group < count; group++)
		{
			text.Append($"G{group} = ");

			for (var statement = group * Group; statement < Math.Min(count, (group + 1) * Group); statement++)
				text.Append(statement == group * Group ? $"S{statement}" : $" | S{statement}");

			text.Append('\n');
		}

		for (var statement = 0; statement < count; statement++)
			text.Append($"S{statement} = \"kw{statement}\" & ' ' & Value & (',' & Value)* & ';' | \"op{statement}\" & '(' & Value & ')' & ';'\n");

		text.Append($"Value = ['0'..'9']+ | ['a'..'z']+ | \"w{Guid.NewGuid():N}\"\nparse Start\n");

		return text.ToString();
	}

	[Fact]
	public void A_compile_told_to_stop_ends_within_the_bound()
	{
		using var cancellation = new CancellationTokenSource();

		var grammar = Statements(3000);
		var bound   = Bound(grammar);
		var stopped = Stopwatch.StartNew();

		cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));

		using var registration = cancellation.Token.Register(stopped.Restart);

		var thrown = Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile(grammar, new GramCompilerOptions { CancellationToken = cancellation.Token }));

		Assert.Equal(cancellation.Token, thrown.CancellationToken);
		Assert.True(cancellation.IsCancellationRequested);
		Assert.True(stopped.Elapsed < bound, $"The compile went on for {stopped.Elapsed.TotalSeconds:F1} s after it was told to stop; the bound was {bound.TotalSeconds:F1} s.");

		// Wherever it stopped, in an analysis or in the emitter, nothing of the file being written or of
		// the compile's token is left on the thread.
		Assert.Null(Ambient.Current.Emission);
		Assert.False(Ambient.Current.Cancellation.CanBeCanceled);
	}

	/// <summary>
	/// A cancel that comes between two stages is seen at the start of the next, not only in the loops: told
	/// once the grammar is bound, the compile ends before it is normalized; told once the analyses are done,
	/// it ends before anything is emitted.
	/// </summary>
	[Theory]
	[InlineData("bound")]
	[InlineData("analysed")]
	public void A_cancel_between_stages_ends_the_compile_at_the_next_stage(string when)
	{
		using var cancellation = new CancellationTokenSource();

		var options = new GramCompilerOptions { CancellationToken = cancellation.Token };

		if (when == "bound")
			options.Bound = _ => cancellation.Cancel();
		else
			options.SharedRecursionSearched = _ => cancellation.Cancel();

		var thrown = Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile("Start = 'a' & Start | 'b'\nparse Start", options));

		Assert.Equal(cancellation.Token, thrown.CancellationToken);

		// Thrown by the compiler between its stages, and by none of the loops below it.
		var thrower = thrown.StackTrace!.Split('\n')
			.Select(static line => line.Trim())
			.First(static line => !line.StartsWith("at System.", StringComparison.Ordinal));

		Assert.StartsWith("at DotGram.Grammar.GramCompiler.Compile(", thrower, StringComparison.Ordinal);
	}

	[Fact]
	public void A_compile_told_to_stop_before_it_starts_does_nothing()
	{
		Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile("Start = 'a'\nparse Start", new GramCompilerOptions { CancellationToken = new CancellationToken(canceled: true) }));
	}

	/// <summary>The token is the compile's for as long as it runs, and no later compile on the thread inherits it.</summary>
	[Fact]
	public void A_compile_after_a_stopped_one_on_the_same_thread_runs_to_the_end()
	{
		Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile("Start = 'a'\nparse Start", new GramCompilerOptions { CancellationToken = new CancellationToken(canceled: true) }));

		var result = GramCompiler.Compile("Start = 'a'\nparse Start");

		Assert.NotEmpty(result.Sources);
	}
}
