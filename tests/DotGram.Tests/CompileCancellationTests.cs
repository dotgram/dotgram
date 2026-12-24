using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;

using DotGram.Grammar;
using DotGram.Language;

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
	/// How long a compile may go on after it was told to stop. Generous, for a loaded machine: the
	/// compile it is held to takes tens of seconds to the end, and a checkpoint is a moment apart.
	/// </summary>
	internal static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

	/// <summary>
	/// A tower of left-recursive precedence levels, each its own operator, over parentheses, digits
	/// and a word nobody else spells, so that no compile kept from another test can answer for it. At
	/// twelve levels it compiles for over a minute: what a stop that is not asked for looks like.
	/// </summary>
	internal static string Tower(int levels)
	{
		const string Operators = "+-*/%^&|<>=!";

		var text = new StringBuilder();

		for (var level = 0; level < levels; level++)
			text.Append($"E{level} = E{level} & '{Operators[level]}' & E{level + 1} | E{level + 1}\n");

		text.Append($"E{levels} = '(' & E0 & ')' | ['0'..'9']+ | \"w{Guid.NewGuid():N}\"\nparse E0\n");

		return text.ToString();
	}

	[Fact]
	public void A_compile_told_to_stop_ends_within_the_bound()
	{
		using var cancellation = new CancellationTokenSource();

		var grammar = Tower(12);
		var stopped = Stopwatch.StartNew();

		cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));

		using var registration = cancellation.Token.Register(stopped.Restart);

		var thrown = Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile(grammar, new GramCompilerOptions { CancellationToken = cancellation.Token }));

		Assert.Equal(cancellation.Token, thrown.CancellationToken);
		Assert.True(cancellation.IsCancellationRequested);
		Assert.True(stopped.Elapsed < Bound, $"The compile went on for {stopped.Elapsed.TotalSeconds:F1} s after it was told to stop.");

		// Stopped inside the emitter, which leaves nothing of the file it was writing on the thread.
		Assert.Null(Ambient.Current.Emission);
		Assert.False(Ambient.Current.Cancellation.CanBeCanceled);
	}

	/// <summary>
	/// Ladders that grow exponentially in the generator's walks over the grammar, each of which stood where
	/// no walk asked for the token: a lookback under a word boundary, a <c>when A is B</c> listing, and left
	/// recursion through a diamond of valued forwarders with a context. Each is large enough that its compile
	/// does not end by itself within the bound.
	/// </summary>
	internal static string Ladder(string kind)
	{
		var text = new StringBuilder();

		switch (kind)
		{
			case "last":
			{
				text.Append("wordboundary = ['a'..'z']\n");

				for (var level = 0; level < 30; level++)
					text.Append($"R{level} = 'q' & R{level + 1} | 'r' & R{level + 1}\n");

				text.Append("R30 = ['a'..'z']+ | '(' & S & ')'\nS = R0 & ['a'..'z']* & \"if\" & ';'\nparse S\n");

				break;
			}

			case "when-is":
			{
				for (var level = 0; level < 30; level++)
					text.Append($"R{level} = R{level + 1} & R{level + 1}\n");

				text.Append("R30 = 'a'\nStart = \"xq\" & when R0 is R1 | \"zq\"\nparse Start\n");

				break;
			}

			default:
				return Diamond(16);
		}

		return text.ToString();
	}

	/// <summary>
	/// Left recursion through a diamond of valued forwarders with a context: every level doubles the
	/// alternatives the recursive rule is unfolded into, and every one of them builds its value.
	/// </summary>
	internal static string Diamond(int levels)
	{
		var text = new StringBuilder();

		text.Append("context : @Ctx\nN : @string = 'n' & when @(context.Yes()) => @(\"+n\")\nQ : @string = 'q' => @(\"q\")\n");
		text.Append("P0 : @string = e: E => @(e) | q: Q => @(q)\n");

		for (var level = 0; level < levels; level++)
			text.Append($"P{level + 1} : @string = x: P{level} => @(x) | y: P{level} => @(y)\n");

		text.Append($"E : @string = l: P{levels} & '+' & n: N => @(l + n) | 'n' => @(\"n\")\nStart : @string = e: E & eof => @(e)\nparse Start\n");

		return text.ToString();
	}

	static GramCompilerOptions LadderOptions(CancellationToken token)
	{
		return new GramCompilerOptions
		{
			ClassName         = "Probe",
			SymbolResolver    = PermissiveSymbolResolver.Instance,
			CSharpScanner     = RoslynCSharpScanner.Instance,
			CancellationToken = token,
		};
	}

	/// <summary>
	/// Compiles a ladder with <paramref name="polled"/> called at every read of the token that finds it not
	/// cancelled, and hands back what the compile threw.
	/// </summary>
	static OperationCanceledException CompiledPolled(string grammar, CancellationToken token, Action polled)
	{
		DeepStack.Polled.Value = polled;

		try
		{
			return Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile(grammar, LadderOptions(token)));
		}
		finally
		{
			DeepStack.Polled.Value = null;
		}
	}

	/// <summary>The first frame of the generator's own in a stack trace: where the cancel was seen.</summary>
	static string Thrower(OperationCanceledException thrown)
	{
		return thrown.StackTrace!.Split('\n')
			.Select(static line => line.Trim())
			.First(static line => !line.StartsWith("at System.", StringComparison.Ordinal));
	}

	/// <remarks>
	/// The cancel comes at a counted read of the token (<see cref="DeepStack.Polled"/>) rather than at a
	/// moment, so it lands at the same step of the compile on every machine; what is held is how long the
	/// compile runs after it, and that the token seen is the caller's.
	/// </remarks>
	[Theory]
	[InlineData("last")]
	[InlineData("when-is")]
	[InlineData("leftrec-diamond")]
	public void A_compile_told_to_stop_on_a_ladder_ends_within_the_bound(string kind)
	{
		using var cancellation = new CancellationTokenSource();

		var grammar = Ladder(kind);
		var stopped = new Stopwatch();
		var reads   = 0;

		// Far enough in to be past reading the grammar, and a moment before a ladder's walk runs away.
		const int CancelAt = 64;

		var thrown = CompiledPolled(grammar, cancellation.Token, () =>
		{
			if (++reads == CancelAt)
			{
				stopped.Start();
				cancellation.Cancel();
			}
		});

		Assert.Equal(CancelAt, reads);
		Assert.Equal(cancellation.Token, thrown.CancellationToken);
		Assert.True(stopped.Elapsed < Bound, $"The compile went on for {stopped.Elapsed.TotalSeconds:F1} s after it was told to stop, and saw it {Thrower(thrown)}.");
		Assert.StartsWith("at DotGram.Grammar.", Thrower(thrown), StringComparison.Ordinal);
		Assert.Null(Ambient.Current.Emission);
		Assert.False(Ambient.Current.Cancellation.CanBeCanceled);
	}

	/// <summary>
	/// The check that every <c>=&gt;</c> is on an alternative of its rule sees the token while it walks the
	/// rule: a diamond unfolds its recursive rule into an alternative per path, each with a construction,
	/// and the check once compared each construction with the alternatives one by one, for minutes,
	/// without asking. Told to stop while it walks, the compile ends inside the checks.
	/// </summary>
	[Fact]
	public void A_cancel_in_the_construction_check_ends_the_compile_there()
	{
		using var cancellation = new CancellationTokenSource();

		var thrown = CompiledPolled(Diamond(8), cancellation.Token, () =>
		{
			if (!cancellation.IsCancellationRequested &&
				new StackTrace().GetFrames().Any(static frame => frame.GetMethod()?.Name == "CheckConstruction"))
				cancellation.Cancel();
		});

		Assert.Equal(cancellation.Token, thrown.CancellationToken);
		Assert.Contains("at DotGram.Grammar.Model.GrammarNormalizer.Check", thrown.StackTrace, StringComparison.Ordinal);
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
		Assert.StartsWith("at DotGram.Grammar.GramCompiler.Compile(", Thrower(thrown), StringComparison.Ordinal);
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
