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
	/// What the machine takes, at this moment, to read and bind the grammar and stop there: a compile of it
	/// may go on for twelve times that after it was told to stop (<see cref="AssertStoppedWithinBound"/>).
	/// Not a figure of seconds: the checkpoints are a fraction of a second of work apart, and what that is in
	/// time depends on how loaded the machine is (a compile took five seconds to stop at a load of a hundred
	/// and thirty and a third of a second on an idle one), so the bound is held to the machine's own pace as
	/// the test runs.
	/// </summary>
	internal static OwnClock.Spent ReadAndBind(string grammar)
	{
		using var cancellation = new CancellationTokenSource();

		var options = new GramCompilerOptions { CancellationToken = cancellation.Token, Bound = _ => cancellation.Cancel() };
		var read    = OwnClock.Start();

		Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile(grammar, options));

		return OwnClock.Since(read);
	}

	/// <summary>
	/// Holds what a compile took after it was told to stop to twelve times <paramref name="read"/>, both less the
	/// process's pauses for collections. Every collection stands the compiling thread still with the rest, and in
	/// a full run beside other test classes the pauses after the cancel came to seconds, once to all but a second
	/// of a 26 s span, while the compile itself had asked for the token within a fifth of a second: on the wall
	/// clock the test read the collector, not the compile.
	/// </summary>
	internal static void AssertStoppedWithinBound(OwnClock.Spent stopped, OwnClock.Spent read, string seen = "")
	{
		var bound = read.Unpaused * 12;

		Assert.True(
			stopped.Unpaused < bound,
			$"The compile went on for {stopped.Unpaused.TotalSeconds:F2} s after it was told to stop{seen} " +
			$"({stopped.Wall.TotalSeconds:F2} s on the wall, {stopped.Paused.TotalSeconds:F2} s paused for collections); " +
			$"the bound was {bound.TotalSeconds:F2} s, twelve times a read-and-bind of {read.Unpaused.TotalSeconds:F3} s " +
			$"({read.Wall.TotalSeconds:F3} s on the wall, {read.Paused.TotalSeconds:F3} s paused).");
	}

	/// <summary>
	/// Cancels a compile after a delay, from a thread of its own that waits the delay out. Not
	/// <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/>: its timer's callback is run by the thread
	/// pool, and in a full run, with tens of items queued before it, the pool ran it only after the compile
	/// had ended, sixteen compiles in a row, so that no cancel came while the parser was being written.
	/// </summary>
	internal sealed class Canceller : IDisposable
	{
		readonly ManualResetEventSlim _ended = new();
		readonly Thread               _thread;

		public Canceller(CancellationTokenSource cancellation, TimeSpan delay)
		{
			_thread = new Thread(() =>
			{
				if (!_ended.Wait(delay))
					cancellation.Cancel();
			})
			{
				IsBackground = true,
			};

			_thread.Start();
		}

		/// <summary>
		/// Stands the thread down if it is still waiting, and waits for it if it is cancelling, so that what
		/// the token's callbacks took is taken by the time this returns.
		/// </summary>
		public void Dispose()
		{
			_ended.Set();
			_thread.Join();
			_ended.Dispose();
		}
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
		var read    = ReadAndBind(grammar);
		var told    = OwnClock.Start();

		var registration = cancellation.Token.Register(() => told = OwnClock.Start());
		var thrown       = default(OperationCanceledException);

		// Once the compile has ended, waits for the canceller to have taken the mark, if it is still at it.
		using (new Canceller(cancellation, TimeSpan.FromMilliseconds(500)))
			thrown = Assert.ThrowsAny<OperationCanceledException>(() => GramCompiler.Compile(grammar, new GramCompilerOptions { CancellationToken = cancellation.Token }));

		registration.Dispose();

		var stopped = OwnClock.Since(told);

		Assert.Equal(cancellation.Token, thrown.CancellationToken);
		Assert.True(cancellation.IsCancellationRequested);
		AssertStoppedWithinBound(stopped, read);

		// Wherever it stopped, in an analysis or in the emitter, nothing of the file being written or of
		// the compile's token is left on the thread.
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
		// The machine's pace read off the long statement list: a ladder is a few lines, read and bound in
		// a moment that says nothing of how far apart the checkpoints of its walks are.
		var read    = ReadAndBind(Statements(3000));
		var told    = default(OwnClock.Mark);
		var reads   = 0;

		// Far enough in to be past reading the grammar, and a moment before a ladder's walk runs away.
		const int CancelAt = 64;

		var thrown = CompiledPolled(grammar, cancellation.Token, () =>
		{
			if (++reads == CancelAt)
			{
				told = OwnClock.Start();
				cancellation.Cancel();
			}
		});

		var stopped = OwnClock.Since(told);

		Assert.Equal(CancelAt, reads);
		Assert.Equal(cancellation.Token, thrown.CancellationToken);
		AssertStoppedWithinBound(stopped, read, $", and saw it {Thrower(thrown)}");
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
	/// A cancel that comes while the parser is being written is seen within a fifth of a second on an idle
	/// machine, wherever in the writing it comes. One publication is one machine, and a grammar of a thousand
	/// statements spends most of its compile in that machine: compiling it rule by rule, settling and printing
	/// its readers, and the passes over the finished text. A compile asked only before each machine and in its
	/// rules wrote everything after them whatever it was told, so the cancel is timed late: from the end of the
	/// analyses, at a share of the shortest emission seen so far on the same grammar. A compile that ends
	/// before it is told says how long its own emission took, and the next is told at a share of that: a
	/// machine whose pace changes while the test runs (a suite running beside it) moves the cancel with it.
	/// The cancel comes from a <see cref="Canceller"/>, for the reason it gives.
	/// Two compiles must be stopped by the emitter. Read by methods, as the grammar is by default, and by the
	/// engine, whose states are laid out and printed after the rules are compiled, which is most of its
	/// emission: three hundred statements are enough for that.
	/// </summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_cancel_during_emission_ends_the_compile_at_once(bool direct)
	{
		var grammar = Statements(direct ? 1000 : 300);

		// Once for the JIT, then once for the time the emitter takes after the analyses.
		GramCompiler.Compile(grammar, new GramCompilerOptions { Direct = direct });

		var watch    = Stopwatch.StartNew();
		var analysed = TimeSpan.Zero;

		GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			Direct                  = direct,
			SharedRecursionSearched = _ => analysed = analysed == TimeSpan.Zero ? watch.Elapsed : analysed,
		});

		var emission = watch.Elapsed - analysed;
		var share    = 0.9;
		var stopped  = 0;

		for (var attempt = 0; attempt < 16 && stopped < 2; attempt++)
		{
			using var cancellation = new CancellationTokenSource();

			var since     = Stopwatch.StartNew();
			var begun     = OwnClock.Start();
			var read      = default(OwnClock.Spent);
			var told      = begun;
			var scheduled = TimeSpan.Zero;
			var canceller = default(Canceller);
			var options   = new GramCompilerOptions
			{
				CancellationToken = cancellation.Token,
				Direct            = direct,
				Bound             = _ => read = OwnClock.Since(begun),

				// The first end of the analyses: a compile that settles copies may run them twice.
				SharedRecursionSearched = _ =>
				{
					if (canceller is null)
					{
						scheduled = since.Elapsed;
						canceller = new Canceller(cancellation, TimeSpan.FromTicks((long)(emission.Ticks * share)));
					}
				},
			};

			var registration = cancellation.Token.Register(() => told = OwnClock.Start());

			OperationCanceledException? thrown = null;

			try
			{
				GramCompiler.Compile(grammar, options);
			}
			catch (OperationCanceledException exception)
			{
				thrown = exception;
			}
			finally
			{
				// Waits for the canceller to have taken the mark, if it is still at it.
				canceller?.Dispose();
			}

			registration.Dispose();

			var after = OwnClock.Since(told);

			// Ended before it was told: this emission was shorter than the one the cancel was timed by.
			if (!cancellation.IsCancellationRequested)
			{
				var took = since.Elapsed - scheduled;

				if (took < emission)
					emission = took;

				share *= 0.9;

				continue;
			}

			// A fifth of a second, or what the machine took, in this very compile, to read and bind the grammar
			// six times over, which on an idle one is less: the bound follows the machine's pace, for the reason
			// ReadAndBind gives. Both sides less the pauses for collections, for the reason AssertStoppedWithinBound
			// gives.
			var bound = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMilliseconds(200).Ticks, read.Unpaused.Ticks * 6));

			Assert.True(
				after.Unpaused < bound,
				$"The compile went on for {after.Unpaused.TotalMilliseconds:F0} ms after it was told to stop " +
				$"({after.Wall.TotalMilliseconds:F0} ms on the wall, {after.Paused.TotalMilliseconds:F0} ms paused for collections), " +
				$"at {share:P0} of an emission of {emission.TotalMilliseconds:F0} ms; the bound was {bound.TotalMilliseconds:F0} ms, " +
				$"six times a read-and-bind of {read.Unpaused.TotalMilliseconds:F0} ms ({read.Wall.TotalMilliseconds:F0} ms on the wall, " +
				$"{read.Paused.TotalMilliseconds:F0} ms paused).");

			// Ended within the bound of its own accord: told after the emitter had written the file.
			if (thrown is null)
				continue;

			Assert.Equal(cancellation.Token, thrown.CancellationToken);

			// Stopped by the emitter, not by an analysis that ran late.
			Assert.Contains(" DotGram.Grammar.Emit.", thrown.StackTrace!, StringComparison.Ordinal);

			Assert.Null(Ambient.Current.Emission);
			Assert.False(Ambient.Current.Cancellation.CanBeCanceled);

			stopped++;
		}

		Assert.True(stopped == 2, $"Only {stopped} of the compiles was stopped by the emitter; the shortest emission took {emission.TotalMilliseconds:F0} ms.");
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
