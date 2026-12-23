using System;
using System.Collections.Generic;
using System.Threading;

using DotGram.Grammar;

using DotGram.Generation;

using System.Reflection;

using DotGram.Language;
using DotGram.Sql.Standard;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A deeply nested input is refused, on a thread far smaller than the one a test runner
/// happens to give, and at every depth rather than at one.
/// </summary>
/// <remarks>
/// <para>
/// The emitted reader probes the stack and, when it is low, carries the reading onto a stack
/// of its own. Until 2026-09-24 it probed once in sixty-four entries, and the arithmetic of
/// that never worked: <c>TryEnsureSufficientExecutionStack</c> reserves <b>128 KiB</b> — the
/// same 128 on a 256 KiB stack, a 1 MiB stack and a 4 MiB one — while one nesting level of
/// the SQL:2023 reader is ten frames and <b>2.38 KiB</b>. Sixty-four levels is 152 KiB, so
/// the guard was stepped over and the process died.
/// </para>
/// <para>
/// <b>What it cost is the reason this test is worth its time.</b> One of the refusal ladders
/// drives that reader to three hundred levels, so <c>DotGram.Tests.Slow</c> died on every run
/// — and the runner printed a summary of whatever had finished, "total: 28, failed: 0" beside
/// an exit code of 0xC00000FD. A suite that never completed was read as a suite that passed,
/// for months.
/// </para>
/// <para>
/// <b>Why a sweep and not a depth.</b> While the interval existed, survival did not track
/// depth: at 256 KiB, depth 250 died and 1,168 survived, because what mattered was the phase
/// of the probe counter, which the parse carried with it from every site it had already
/// passed. A test that picked a depth would have passed on the defect at most depths. The
/// counter is gone, so the phase is gone with it — and the sweep stays, because it is what
/// would catch an interval being reintroduced under any future constant.
/// </para>
/// <para>
/// <b>What this asserts, and what only the process can assert.</b> A stack overflow cannot be
/// caught: it tears the process down, and nothing here runs afterwards. So the assertion that
/// the guard holds is the suite still being alive to report — and, because that is invisible
/// when it passes, every reading is also held to a definite verdict, which catches a guard
/// that survives by answering something else. Run under either parallel mode: the stack that
/// matters is the one this test asks for, not the one the runner would have handed it.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
[Trait("Stack", "small")]
public sealed class StackDepthTests
{
	/// <summary>
	/// Small on purpose, and the smallest one is the part that does the work.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A runner's own thread is one or four megabytes, which is where this defect hid: the
	/// reserve is a constant, so a smaller stack only reaches the cliff sooner and never changes
	/// whether there is one.
	/// </para>
	/// <para>
	/// <b>64 KiB is what would catch an interval creeping back, and the larger sizes on their
	/// own would not.</b> On a stack that small the guard has to divert within a few levels,
	/// whatever the grammar and whatever the tier, so the reading either hands itself to
	/// <c>Deepen</c> and returns or it takes the process down. Measured by sql-47 on the fixed
	/// guard: a thousand levels on 64 KiB touches 44 KiB and answers the same refusal the
	/// recursive path gives; at 256 KiB it touches 164, which is the guard letting it recurse
	/// until the margin and only then switching. With the old interval the same input on 256 KiB
	/// died — so a test that only ran at 256 and above could pass while an interval that is 1.7x
	/// too loose sat in the generator, and a test at 64 could not.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData(64)]
	[InlineData(128)]
	[InlineData(256)]
	[InlineData(512)]
	[InlineData(1024)]
	public void A_deeply_nested_input_is_refused_rather_than_taking_the_process_with_it(int stackKb)
	{
		foreach (var depth in Depths())
		{
			var text    = new string('(', depth) + "a = 1";
			var refused = default(bool?);
			var thrown  = default(Exception);

			var thread = new Thread(
				() =>
				{
					try
					{
						refused = !SqlStandardParser.TryParseSearchCondition(text).IsSuccess;
					}
					catch (Exception caught)
					{
						thrown = caught;
					}
				},
				stackKb * 1024);

			thread.Start();
			thread.Join();

			Assert.True(
				thrown is null,
				$"{depth} levels on a {stackKb} KiB stack threw {thrown?.GetType().Name}: {thrown?.Message}");

			Assert.True(
				refused is true,
				$"{depth} levels on a {stackKb} KiB stack was {(refused is null ? "never answered" : "ACCEPTED")}; " +
				"an unclosed parenthesis is refused at every depth, and a reading that answers something " +
				"else here is a guard that saved the process by changing the verdict.");
		}
	}

	/// <summary>
	/// And on both carriers, because the guard is the reader's and each carrier writes its own.
	/// </summary>
	/// <remarks>
	/// The sweep above reads SQL:2023, which is carried on the tape; a grammar whose values are
	/// built where they are read goes through a different emitted reader, with its own probe
	/// sites and its own frames. A grammar small enough to compile here stands in for both: what
	/// is being tested is that the guard fires and the reading is handed on, not how wide any
	/// particular frame is — <c>StackFrameBudgetTests</c> holds the widths.
	/// <para>
	/// 64 KiB again, for the reason given above: on a stack that small the guard has to divert
	/// within a few levels whatever the carrier, so either the reading returns or the process is
	/// gone and there is nothing to argue about.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData(CarrierKind.Deferred, false)]
	[InlineData(CarrierKind.Immediate, false)]
	[InlineData(CarrierKind.Deferred, true)]
	[InlineData(CarrierKind.Immediate, true)]
	public void Either_carrier_hands_a_deep_reading_on_rather_than_running_out(CarrierKind carrier, bool address)
	{
		var host = Compile(carrier, address: address);

		foreach (var depth in new[] { 50, 200, 300, 800, 1_500 })
		{
			var text    = new string('(', depth) + "x";
			var refused = default(bool?);
			var thrown  = default(Exception);

			var thread = new Thread(
				() =>
				{
					try
					{
						refused = !EmittedCode.Match(host, "Carried.Probe", "TryParseStart", text).IsSuccess;
					}
					catch (Exception caught)
					{
						thrown = caught;
					}
				},
				64 * 1024);

			thread.Start();
			thread.Join();

			Assert.True(
				thrown is null,
				$"{carrier} at {depth} levels on 64 KiB threw {thrown?.GetType().Name}: {thrown?.Message}");

			Assert.True(
				refused is true,
				$"{carrier} at {depth} levels on 64 KiB was " +
				$"{(refused is null ? "never answered" : "ACCEPTED")}; an unclosed parenthesis is refused " +
				"at every depth on every carrier.");
		}
	}

	/// <summary>
	/// A grammar that recurses on its own opening bracket, carried as asked, and probed by the address of the entry, as
	/// on .NET 5 and later, or by a count of entries, as below.
	/// </summary>
	static Assembly Compile(CarrierKind carrier, string grammar = Nested, string? members = null, bool address = false)
	{
		var result = GramCompiler.Compile(
			grammar,
			new GramCompilerOptions
			{
				ClassName     = "Probe",
				Namespace     = "Carried",
				Carrier       = carrier,
				CSharpScanner = RoslynCSharpScanner.Instance,
			});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(
			Assert.Single(result.Sources).Text, "Probe", "Carried", members, symbols: address ? ["NET5_0_OR_GREATER"] : null);
	}

	const string Nested =
		"""
		Start : @int = '(' & n: Start & ')' => @(n + 1)
			 | 'x' => @(1)
		parse Start
		""";

	/// <summary>
	/// A level that enters the probing rule three times — twice for something small beside the
	/// recursion, once for the recursion — is handed on wherever the stack runs low, on every carrier.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The probe fires once in four entries (<c>Machine.Interval</c>), and a reading carried onto
	/// another stack enters its rule there once more, so a level of three entries and one carried
	/// is four: once the probe has found the stack low on one of the small readings beside the
	/// recursion, it finds it there again every level after, the small reading is carried off and
	/// comes back, and the recursion goes on down the low stack until it overflows. T-SQL's
	/// <c>CASE … ELSE CASE …</c> did exactly this at ten thousand levels on a megabyte.
	/// </para>
	/// <para>
	/// Where the probe first finds the stack low decides whether it locks onto a small reading, and
	/// that is the depth the stack runs out at, so the size of the stack is swept rather than chosen.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData(CarrierKind.Deferred, false)]
	[InlineData(CarrierKind.Immediate, false)]
	[InlineData(CarrierKind.Deferred, true)]
	[InlineData(CarrierKind.Immediate, true)]
	public void A_level_the_probe_keeps_missing_is_still_handed_on(CarrierKind carrier, bool address)
	{
		var host  = Compile(carrier, Beside, address: address);
		var depth = 5_000;
		var text  = "x;" + string.Concat(System.Linq.Enumerable.Repeat("cxtxe", depth)) + "x";

		foreach (var stackKb in new[] { 64, 80, 96, 112, 128, 160, 192, 256 })
		{
			var levels = default(int?);
			var thrown = default(Exception);

			var thread = new Thread(
				() =>
				{
					try
					{
						levels = (int)EmittedCode.Match(host, "Carried.Probe", "TryParseTop", text).Value!;
					}
					catch (Exception caught)
					{
						thrown = caught;
					}
				},
				stackKb * 1024);

			thread.Start();
			thread.Join();

			Assert.True(
				thrown is null,
				$"{carrier} at {depth} levels on {stackKb} KiB threw {thrown?.GetType().Name}: {thrown?.Message}");

			Assert.Equal(depth, levels);
		}
	}

	/// <summary>
	/// A reading handed to another thread runs in the context of the parse that handed it over — its
	/// <c>AsyncLocal</c> values and its culture — and nothing of one parse is seen by the next, though the
	/// thread it is handed to is the same one.
	/// </summary>
	/// <remarks>
	/// The thread a reading is handed to lingers and takes the next hand-off from the same thread. Made
	/// by the first parse, it began in that parse's context; without the context captured at every
	/// hand-off, the second parse's semantic actions read the first one's values. On the tape the
	/// values are built after the reading, on the caller's own thread, so only the carrier that builds
	/// them where it reads them can see the difference; both are held to it.
	/// </remarks>
	[Theory]
	[InlineData(CarrierKind.Deferred)]
	[InlineData(CarrierKind.Immediate)]
	public void A_reading_handed_off_runs_in_the_context_of_the_parse_that_handed_it(CarrierKind carrier)
	{
		var host    = Compile(carrier, Seeing, SeeingMembers);
		var ambient = (AsyncLocal<string>)host.GetType("Carried.Probe")!.GetField("Ambient")!.GetValue(null)!;
		var text    = new string('(', 2_000) + "x" + new string(')', 2_000);
		var seen    = new List<object?>();
		var thrown  = default(Exception);

		var thread = new Thread(
			() =>
			{
				try
				{
					foreach (var (value, culture) in new[] { ("first", "fr-FR"), ("second", "de-DE"), (null, "") })
					{
						ambient.Value = value!;
						System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);

						seen.Add(EmittedCode.Match(host, "Carried.Probe", "TryParseStart", text).Value);
					}
				}
				catch (Exception caught)
				{
					thrown = caught;
				}
			},
			128 * 1024);

		thread.Start();
		thread.Join();

		Assert.Null(thrown);
		Assert.Equal(["first/fr-FR", "second/de-DE", "/"], seen);
	}

	/// <summary>
	/// A thread interrupted while it waits for a reading it handed off still waits for it to end, and
	/// the next hand-off from that thread reads its own input rather than taking the last one's end.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The interrupt used to end the wait at once. The reading went on over there, and when it ended it
	/// left its completion behind; the next hand-off, reusing the same thread within its linger, took
	/// that completion as its own, came back before anything had been read, and cleared fields the
	/// reading still had in hand. Now the interrupt is held until the reading is done and thrown then,
	/// which is what is held first: when it is thrown, the reading it interrupted has ended.
	/// </para>
	/// <para>
	/// After that, the thread is not handed another. An interrupt that meets the end of the reading
	/// leaves the semaphore the wait was on unable to wake its next waiter, and the next hand-off
	/// waited for ever on a reading that had already ended. Whether the two meet is a matter of
	/// microseconds; the next hand-off is held to its answer, and to its leaf having been read by the
	/// time it came back, and the bounds on the waits turn a hang into a failure.
	/// </para>
	/// <para>
	/// Nothing here is timed: see <see cref="InterruptWhileWaiting"/>. The interrupt is sent while the
	/// reading is held at its leaf, so it cannot be thrown before the reading ends unless the wait
	/// gives it up early.
	/// </para>
	/// </remarks>
	[Fact]
	public void An_interrupted_hand_off_leaves_nothing_behind_for_the_next()
	{
		var host     = Compile(CarrierKind.Immediate, Seeing, SeeingMembers);
		var probe    = host.GetType("Carried.Probe")!;
		var pause    = probe.GetField("Pause")!;
		var hold     = probe.GetField("Hold")!;
		var reached  = (ManualResetEventSlim)probe.GetField("Reached")!.GetValue(null)!;
		var release  = (ManualResetEventSlim)probe.GetField("Release")!.GetValue(null)!;
		var left     = (ManualResetEventSlim)probe.GetField("Left")!.GetValue(null)!;
		var leaf     = (Thread[])probe.GetField("Leaf")!.GetValue(null)!;
		var first    = default(Exception);
		var next     = default((bool IsSuccess, object? Value, string? Error, long Position));
		var other    = default(Exception);
		var ended    = false;
		var answered = false;
		var read     = default(Thread);

		hold.SetValue(null, true);

		var thread = new Thread(
			() =>
			{
				System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

				try
				{
					EmittedCode.Match(host, "Carried.Probe", "TryParseStart", new string('(', 2_000) + "x" + new string(')', 2_000));
				}
				catch (TargetInvocationException caught)
				{
					first = caught.InnerException;
					ended = left.IsSet;
				}

				first ??= Pending(left, ref ended);
				read    = leaf[0];

				hold.SetValue(null, false);
				pause.SetValue(null, 50);
				left.Reset();

				try
				{
					next     = EmittedCode.Match(host, "Carried.Probe", "TryParseStart", new string('(', 1_500) + "x" + new string(')', 1_500));
					answered = left.IsSet;
				}
				catch (Exception caught)
				{
					other = caught;
				}
			},
			128 * 1024);

		InterruptWhileWaiting(thread, reached, release);

		Assert.IsType<ThreadInterruptedException>(first);
		Assert.True(ended, "the interrupt came back before the reading it interrupted had ended" + Told(read, thread, first));
		Assert.Null(other);
		Assert.True(next.IsSuccess, next.Error);
		Assert.Equal("/", next.Value);
		Assert.True(answered, "the next hand-off came back before its reading had ended");
	}

	/// <summary>
	/// The same of DotGram.Sql's own hand-off, which the writer and the walkers of a deep tree go
	/// through: the interrupt is thrown once the walk has ended, and the next walk handed off from that
	/// thread is walked and waited for.
	/// </summary>
	[Fact]
	public void An_interrupted_walk_leaves_nothing_behind_for_the_next()
	{
		var deeper = typeof(SqlStandardParser).Assembly.GetType("DotGram.WalkStack")!
			.GetMethods(BindingFlags.Public | BindingFlags.Static)
			.Single(method => method.Name == "Deeper" && method.GetGenericArguments().Length == 2 && method.GetParameters() is [_, _, { ParameterType.Name: "Action`2" }])
			.MakeGenericMethod(typeof(ManualResetEventSlim), typeof(ManualResetEventSlim));

		var reached  = new ManualResetEventSlim();
		var release  = new ManualResetEventSlim();
		var left     = new ManualResetEventSlim();
		var first    = default(Exception);
		var other    = default(Exception);
		var ended    = false;
		var answered = false;

		var held = new Action<ManualResetEventSlim, ManualResetEventSlim>(
			(arrived, letGo) =>
			{
				arrived.Set();
				letGo.Wait();
				left.Set();
			});

		var quick = new Action<ManualResetEventSlim, ManualResetEventSlim>(
			(_, _) =>
			{
				Thread.Sleep(50);
				left.Set();
			});

		var thread = new Thread(
			() =>
			{
				try
				{
					deeper.Invoke(null, [reached, release, held]);
				}
				catch (TargetInvocationException caught)
				{
					first = caught.InnerException;
					ended = left.IsSet;
				}

				first ??= Pending(left, ref ended);

				left.Reset();

				try
				{
					deeper.Invoke(null, [reached, release, quick]);
					answered = left.IsSet;
				}
				catch (Exception caught)
				{
					other = caught;
				}
			});

		InterruptWhileWaiting(thread, reached, release);

		Assert.IsType<ThreadInterruptedException>(first);
		Assert.True(ended, "the interrupt came back before the walk it interrupted had ended");
		Assert.Null(other);
		Assert.True(answered, "the next walk came back before it had ended");
	}

	/// <summary>
	/// Starts <paramref name="thread"/>, which hands off work that sets <paramref name="reached"/> and
	/// then waits for <paramref name="release"/>; interrupts it while it waits for that work; lets the
	/// work end; and waits for the thread.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Once the work has been reached, the thread that handed it off has nothing left to do but wait
	/// for it, and a semaphore only spins before it blocks, so once that thread is seen blocked it is
	/// blocked in that wait, and the work cannot end before the interrupt has been sent. An interrupt
	/// sent any sooner could find the thread not yet waiting, and be left for whatever it waits on
	/// next.
	/// </para>
	/// <para>
	/// Even so, a wait that is interrupted and released at nearly the same moment may wake as
	/// released and leave the interrupt pending, which the runtime then throws from the thread's next
	/// wait; on Linux that is most of the time when nothing comes between the two. The interrupt is
	/// therefore looked for in both places (<see cref="Pending"/>): thrown by the hand-off, once the
	/// work has ended, or still pending after it, and never lost. The bounds only keep a broken
	/// hand-off from hanging the run; nothing depends on how long anything takes.
	/// </para>
	/// </remarks>
	static void InterruptWhileWaiting(Thread thread, ManualResetEventSlim reached, ManualResetEventSlim release)
	{
		thread.IsBackground = true;
		thread.Start();

		try
		{
			Assert.True(reached.Wait(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken), "the handed-off work was never reached");
			Assert.True(
				SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromMinutes(1)),
				"the thread that handed the work off never waited for it");

			thread.Interrupt();
		}
		finally
		{
			release.Set();
		}

		Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "the thread is still waiting a minute after the work was let go");
	}

	/// <summary>
	/// For a failure that came back before the reading ended: which thread read the leaf, and where the
	/// interrupt was thrown, which tell a hand-off that let go early from a reading that never went.
	/// </summary>
	static string Told(Thread? leaf, Thread caller, Exception? thrown)
	{
		var where = leaf is null ? "nobody" : ReferenceEquals(leaf, caller) ? "the interrupted thread itself" : "another thread";

		return $"; the leaf was read by {where}; thrown: {thrown}";
	}

	/// <summary>
	/// The interrupt still pending on this thread, after a hand-off that returned as though it had not
	/// been interrupted: thrown by the next wait, which a sleep of no time is.
	/// </summary>
	static ThreadInterruptedException? Pending(ManualResetEventSlim left, ref bool ended)
	{
		ended = left.IsSet;

		try
		{
			Thread.Sleep(0);
		}
		catch (ThreadInterruptedException caught)
		{
			return caught;
		}

		return null;
	}

	/// <summary>
	/// A hand-off whose wait was interrupted retires the thread it went to, and the next hand-off from
	/// the same thread goes to a new one.
	/// </summary>
	/// <remarks>
	/// The wait is certain to be interrupted, not merely likely: the thread interrupts itself before
	/// it hands the reading off, and the reading ends only once that thread is seen blocked, so the
	/// interrupt is pending when its wait begins with nothing yet to take, and a wait that begins with
	/// an interrupt pending throws it. (An interrupt sent from outside may meet the reading's end, and
	/// then the wait can come back as though it had not been interrupted; see
	/// <see cref="InterruptWhileWaiting"/>.)
	/// </remarks>
	[Fact]
	public void An_interrupted_hand_off_retires_the_thread_it_went_to()
	{
		var host      = Compile(CarrierKind.Immediate, Seeing, SeeingMembers);
		var probe     = host.GetType("Carried.Probe")!;
		var caller    = (Thread[])probe.GetField("Caller")!.GetValue(null)!;
		var left      = (ManualResetEventSlim)probe.GetField("Left")!.GetValue(null)!;
		var deep      = probe.GetNestedTypes(BindingFlags.NonPublic).Single(type => type.GetField("deepLingering", BindingFlags.NonPublic | BindingFlags.Static) != null);
		var lingering = deep.GetField("deepLingering", BindingFlags.NonPublic | BindingFlags.Static)!;
		var retired   = deep.GetField("deepRetired", BindingFlags.NonPublic | BindingFlags.Instance)!;
		var leaf      = (Thread[])probe.GetField("Leaf")!.GetValue(null)!;
		var first     = default(Exception);
		var ended     = false;
		var went      = default(object);
		var next      = default((bool IsSuccess, object? Value, string? Error, long Position));
		var nextWent  = default(object);
		var self      = default(Thread);
		var firstLeaf = default(Thread);

		OnThread(
			() =>
			{
				self      = Thread.CurrentThread;
				caller[0] = self;
				Thread.CurrentThread.Interrupt();

				try
				{
					EmittedCode.Match(host, "Carried.Probe", "TryParseStart", new string('(', 2_000) + "x" + new string(')', 2_000));
				}
				catch (TargetInvocationException caught)
				{
					first = caught.InnerException;
					ended = left.IsSet;
				}

				firstLeaf = leaf[0];

				went      = lingering.GetValue(null);
				caller[0] = null!;
				next      = EmittedCode.Match(host, "Carried.Probe", "TryParseStart", new string('(', 1_500) + "x" + new string(')', 1_500));
				nextWent  = lingering.GetValue(null);
			},
			128 * 1024);

		Assert.IsType<ThreadInterruptedException>(first);
		Assert.True(ended, "the interrupt came back before the reading it interrupted had ended" + Told(firstLeaf, self!, first));
		Assert.NotNull(went);
		Assert.True((bool)retired.GetValue(went)!, "the thread the interrupted hand-off went to was not retired");
		Assert.True(next.IsSuccess, next.Error);
		Assert.NotSame(went, nextWent);
	}

	/// <summary>
	/// The same of DotGram.Sql's own hand-off: a walk whose wait was interrupted retires its worker,
	/// and the next walk from the same thread goes to a new one.
	/// </summary>
	/// <remarks>Certain to be interrupted in the same way as the reading of the test above.</remarks>
	[Fact]
	public void An_interrupted_walk_retires_its_worker()
	{
		var worker  = SqlStackType.GetField("_worker", BindingFlags.NonPublic | BindingFlags.Static)!;
		var deeper  = SqlDeeper(typeof(Thread), typeof(int));
		var first   = default(Exception);
		var ended   = false;
		var went    = default(object);
		var nextWent = default(object);

		var held = new Action<Thread, int>(
			(caller, _) =>
			{
				SpinWait.SpinUntil(() => (caller.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromMinutes(1));
				ended = true;
			});

		OnThread(
			() =>
			{
				Thread.CurrentThread.Interrupt();

				try
				{
					deeper.Invoke(null, [Thread.CurrentThread, 0, held]);
				}
				catch (TargetInvocationException caught)
				{
					first = caught.InnerException;
				}

				went = worker.GetValue(null);

				deeper.Invoke(null, [Thread.CurrentThread, 0, new Action<Thread, int>((_, _) => { })]);

				nextWent = worker.GetValue(null);
			});

		Assert.IsType<ThreadInterruptedException>(first);
		Assert.True(ended, "the interrupt came back before the walk it interrupted had ended");
		Assert.NotNull(went);
		Assert.True(SqlRetired(went!), "the worker of the interrupted walk was not retired");
		Assert.NotSame(went, nextWent);
	}

	/// <summary>
	/// A walk handed to a worker while the worker's semaphore is held elsewhere, by a thread that is
	/// interrupted while it waits for that semaphore's lock, is still handed over and walked, and the
	/// interrupt is thrown once the walk has ended, as one in the wait for it would be.
	/// </summary>
	/// <remarks>
	/// The lock is the semaphore's own, held here through reflection on <see cref="SemaphoreSlim"/>'s
	/// private field, which is the only way to make that wait happen at will; if the runtime renames
	/// the field, this test fails to find it rather than passing. The thread interrupts itself before
	/// it hands the walk over, and the lock is let go only once that thread is seen blocked, which is
	/// in the release: a lock waited for with an interrupt pending throws it. The interrupt used to
	/// leave the release undone, the worker claimed with nothing sent, and its thread waiting for ever.
	/// </remarks>
	[Fact]
	public void A_hand_over_interrupted_while_it_waits_for_the_lock_is_still_made()
	{
		var worker   = NewSqlWorker();
		var run      = SqlWorker.GetMethod("Run")!;
		var go       = SemaphoreLock(SqlWorker.GetField("_go", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!);
		var walked   = false;
		var first    = default(Exception);
		var ended    = false;
		var going    = false;
		var thread   = default(Thread);

		thread = new Thread(
			() =>
			{
				Thread.CurrentThread.Interrupt();
				Volatile.Write(ref going, true);

				try
				{
					run.Invoke(worker, [new Action(() => walked = true)]);
				}
				catch (TargetInvocationException caught)
				{
					first = caught.InnerException;
					ended = walked;
				}
			})
		{
			IsBackground = true,
		};

		lock (go)
		{
			thread.Start();

			// Or until it has given up, which is what the interrupt used to make it do.
			Assert.True(
				SpinWait.SpinUntil(
					() => Volatile.Read(ref going) && ((thread.ThreadState & ThreadState.WaitSleepJoin) != 0 || !thread.IsAlive),
					TimeSpan.FromMinutes(1)),
				"the thread never waited for the semaphore's lock");
		}

		Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "the thread is still waiting a minute after the lock was let go");
		Assert.IsType<ThreadInterruptedException>(first);
		Assert.True(ended, "the interrupt came back before the walk had been made");
		Assert.True(SqlRetired(worker), "the worker of the interrupted walk was not retired");
	}

	/// <summary>
	/// A walk that leaves an interrupt pending on its worker does not take the process down when the
	/// worker, publishing its end, waits for the semaphore's lock: the interrupt is dropped, the caller
	/// has its walk back, and the worker takes the next one.
	/// </summary>
	/// <remarks>
	/// The lock is held as in the test above, and let go only once the walk has interrupted its own
	/// thread and that thread is seen blocked, which after the walk is only in the release. The
	/// interrupt used to be thrown from the release, outside every catch of the worker's thread, and an
	/// exception unhandled on any thread ends the process.
	/// The worker is asked for the next walk while the lock of the semaphore it waits on for walks is
	/// held here, taken before it could begin that wait: it cannot give up waiting, however long the
	/// caller takes to ask, until the next walk is claimed.
	/// </remarks>
	[Fact]
	public void A_walk_that_leaves_its_worker_interrupted_still_ends()
	{
		var worker    = NewSqlWorker();
		var run       = SqlWorker.GetMethod("Run")!;
		var take      = SqlWorker.GetMethod("Take")!;
		var done      = SemaphoreLock(SqlWorker.GetField("_done", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!);
		var go        = SemaphoreLock(SqlWorker.GetField("_go", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!);
		var reached   = new ManualResetEventSlim();
		var letGo     = new ManualResetEventSlim();
		var walker    = default(Thread);
		var returning = false;
		var thrown    = default(Exception);
		var again     = false;
		var taken     = false;
		var asked     = false;

		var thread = new Thread(
			() =>
			{
				try
				{
					run.Invoke(
						worker,
						[
							new Action(
								() =>
								{
									walker = Thread.CurrentThread;
									reached.Set();
									letGo.Wait();
									Thread.CurrentThread.Interrupt();
									Volatile.Write(ref returning, true);
								}),
						]);

					taken = (bool)take.Invoke(worker, null)!;
					Volatile.Write(ref asked, true);

					if (taken)
						run.Invoke(worker, [new Action(() => again = true)]);
				}
				catch (Exception caught)
				{
					thrown = caught;
				}
			})
		{
			IsBackground = true,
		};

		thread.Start();

		Assert.True(reached.Wait(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken), "the walk was never reached");

		var parked = false;

		try
		{
			lock (done)
			{
				letGo.Set();

				Assert.True(
					SpinWait.SpinUntil(() => Volatile.Read(ref returning) && (walker!.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromMinutes(1)),
					"the worker never waited for the semaphore's lock");

				Monitor.Enter(go, ref parked);
			}

			Assert.True(
				SpinWait.SpinUntil(() => Volatile.Read(ref asked) || !thread.IsAlive, TimeSpan.FromMinutes(1)),
				"the walk did not come back a minute after the lock was let go");
		}
		finally
		{
			if (parked)
				Monitor.Exit(go);
		}

		Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "the walk did not come back a minute after the lock was let go");
		Assert.Null(thrown);
		Assert.True(taken, "the worker could not be claimed for the next walk");
		Assert.True(again, "the worker did not take the next walk");
	}

	/// <summary>DotGram.Sql's hand-off, which is internal to it.</summary>
	static readonly Type SqlStackType = typeof(SqlStandardParser).Assembly.GetType("DotGram.WalkStack")!;

	/// <summary>The thread DotGram.Sql hands a walk to.</summary>
	static readonly Type SqlWorker = SqlStackType.GetNestedType("Worker", BindingFlags.NonPublic)!;

	/// <summary><c>WalkStack.Deeper</c> of two arguments.</summary>
	static MethodInfo SqlDeeper(Type first, Type second)
	{
		return SqlStackType
			.GetMethods(BindingFlags.Public | BindingFlags.Static)
			.Single(method => method.Name == "Deeper" && method.GetGenericArguments().Length == 2 && method.GetParameters() is [_, _, { ParameterType.Name: "Action`2" }])
			.MakeGenericMethod(first, second);
	}

	/// <summary>A worker of its own, made claimed, as a hand-off makes one, so it waits for its first walk.</summary>
	static object NewSqlWorker()
	{
		return Activator.CreateInstance(SqlWorker, nonPublic: true)!;
	}

	static bool SqlRetired(object worker)
	{
		return (bool)SqlWorker.GetField("_retired", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!;
	}

	/// <summary>The object a <see cref="SemaphoreSlim"/> locks.</summary>
	static object SemaphoreLock(object semaphore)
	{
		var field = typeof(SemaphoreSlim).GetField("m_lockObjAndDisposed", BindingFlags.NonPublic | BindingFlags.Instance);

		Assert.True(field != null, "SemaphoreSlim no longer keeps its lock in m_lockObjAndDisposed; find where it does");

		return field!.GetValue(semaphore)!;
	}

	/// <summary>Runs <paramref name="body"/> on a thread of its own and waits a bounded time for it.</summary>
	static void OnThread(Action body, int stackSize = 0)
	{
		var thrown = default(Exception);

		var thread = new Thread(
			() =>
			{
				try
				{
					body();
				}
				catch (Exception caught)
				{
					thrown = caught;
				}
			},
			stackSize)
		{
			IsBackground = true,
		};

		thread.Start();

		Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "the thread is still running after a minute");
		Assert.Null(thrown);
	}

	/// <summary>A nest whose innermost value says what it saw of its caller's context.</summary>
	const string Seeing =
		"""
		Start : @string = '(' & n: Start & ')' => @(n)
			 | 'x' => @(Seen())
		parse Start
		""";

	const string SeeingMembers =
		"""
		public static readonly global::System.Threading.AsyncLocal<string> Ambient = new global::System.Threading.AsyncLocal<string>();
		public static bool Hold;
		public static int Pause;
		public static readonly global::System.Threading.ManualResetEventSlim Reached = new global::System.Threading.ManualResetEventSlim();
		public static readonly global::System.Threading.ManualResetEventSlim Release = new global::System.Threading.ManualResetEventSlim();
		public static readonly global::System.Threading.ManualResetEventSlim Left    = new global::System.Threading.ManualResetEventSlim();
		public static readonly global::System.Threading.Thread[] Caller = new global::System.Threading.Thread[1];
		public static readonly global::System.Threading.Thread[] Leaf   = new global::System.Threading.Thread[1];
		static string Seen()
		{
			Leaf[0] = global::System.Threading.Thread.CurrentThread;

			var caller = Caller[0];

			if (caller != null)
			{
				global::System.Threading.SpinWait.SpinUntil(() => (caller.ThreadState & global::System.Threading.ThreadState.WaitSleepJoin) != 0, global::System.TimeSpan.FromMinutes(1));
				Left.Set();
			}
			else if (Hold)
			{
				Reached.Set();
				Release.Wait();
				Left.Set();
			}
			else if (Pause > 0)
			{
				global::System.Threading.Thread.Sleep(Pause);
				Left.Set();
			}

			return Ambient.Value + "/" + global::System.Globalization.CultureInfo.CurrentCulture.Name;
		}
		""";

	/// <summary>A recursion with two small readings of the same rule beside it at every level.</summary>
	const string Beside =
		"""
		Top : @int = a: Start & ';' & b: Start => @(a + b)
		Start : @int = 'c' & s: Start & 't' & u: Start & 'e' & n: Start => @(n + 1)
			 | 'x' => @(0)
		parse Top
		""";

	/// <summary>
	/// Around and far past where the old form died, and up the far side of it. 250 and 300 are
	/// the two depths that were measured dying; 1,168 is the one that was measured surviving,
	/// and it is here so that a future interval cannot be tuned to pass the small end alone.
	/// </summary>
	static IEnumerable<int> Depths()
	{
		// 200 and 300 are not part of the sweep's rhythm, they are the two that killed an
		// interval of 16 -- 200 on a 512 KiB stack and 300 on a 1 MiB one -- while the depths
		// either side of each lived. They are named so that a future sweep cannot step over
		// them, since what decides is the phase and not the depth.
		yield return 200;
		yield return 300;

		for (var depth = 50; depth <= 400; depth += 25)
			yield return depth;

		yield return 600;
		yield return 800;
		yield return 1_168;
		yield return 1_500;
	}
}
