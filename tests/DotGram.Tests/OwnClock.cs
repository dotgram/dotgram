using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace DotGram.Tests;

/// <summary>
/// The time a piece of work takes of its own: the wall clock less what the process and the machine took from the
/// thread that ran it while it ran.
/// </summary>
/// <remarks>
/// <para>
/// A test host runs many classes at once, and they allocate gigabytes. Every collection stands every thread of the
/// process still, whoever caused it, and on a loaded machine the collector itself gets little processor, so a pause
/// can last seconds; and a thread that is ready to run waits for a processor as long again. Beside the rest of a full
/// run a reading of 30 ms measured 820 ms on the wall: 400 ms of it paused for collections, 370 ms waiting for a
/// processor, the two one after the other. Neither is the work's, and both come and go with the load, so a guard on
/// the wall clock fails on the machine and not on the code.
/// </para>
/// <para>
/// So the span is the wall clock less the process's pauses for collections in it (<see cref="GC.GetTotalPauseDuration"/>)
/// and less the time the thread stood in the run queue (Linux's <c>/proc/thread-self/schedstat</c>). What is left is
/// the time the thread ran, and the time it waited for something other than a collection — for a thread it handed the
/// work to, which a generated reader does when it runs its stack low, so that the work done there is counted too.
/// </para>
/// <para>
/// It is never less than the time the thread ran (the same file's first figure). A collection that began while the
/// thread stood in the queue is in both of what is taken off, and a pause the runtime adds to its total a moment
/// after the threads went on falls into the next span: either would take off more than was lost, and the least of
/// several readings, which is how a guard reads them, would pick exactly such a reading. What the thread ran is the
/// work's own, so the clock never reads less and a regression is never hidden.
/// </para>
/// <para>
/// Where there is no such file (Windows, macOS), only the pauses are taken off. Both of the thread's figures are those
/// of the thread that took the mark: a span that ends on another thread, after an <c>await</c>, takes off the pauses
/// alone, which stop every thread alike.
/// </para>
/// </remarks>
static class OwnClock
{
	/// <summary>Where a span began, on every clock.</summary>
	public readonly struct Mark
	{
		public Mark(long wall, TimeSpan paused, Scheduled scheduled, int thread)
		{
			Wall      = wall;
			Paused    = paused;
			Scheduled = scheduled;
			Thread    = thread;
		}

		public long      Wall      { get; }
		public TimeSpan  Paused    { get; }
		public Scheduled Scheduled { get; }
		public int       Thread    { get; }
	}

	/// <summary>What the scheduler says of the current thread: how long it has run, and how long it has stood ready to.</summary>
	public readonly struct Scheduled
	{
		public Scheduled(TimeSpan ran, TimeSpan queued)
		{
			Ran    = ran;
			Queued = queued;
		}

		public TimeSpan Ran    { get; }
		public TimeSpan Queued { get; }
	}

	/// <summary>What a span took on each clock, and of its own.</summary>
	public readonly struct Spent
	{
		public Spent(TimeSpan wall, TimeSpan paused, TimeSpan ran, TimeSpan queued)
		{
			Wall   = wall;
			Paused = paused;
			Ran    = ran;
			Queued = queued;
		}

		/// <summary>The span on the wall clock.</summary>
		public TimeSpan Wall   { get; }

		/// <summary>The process's pauses for collections in the span.</summary>
		public TimeSpan Paused { get; }

		/// <summary>The time the thread ran in the span; zero where it is not known.</summary>
		public TimeSpan Ran    { get; }

		/// <summary>The time the thread stood ready to run without a processor in the span; zero where it is not known.</summary>
		public TimeSpan Queued { get; }

		/// <summary>
		/// <see cref="Wall"/> less <see cref="Paused"/>: the span with the process running, the waits for a processor
		/// left in. For a span that starts on one thread and ends on another, and for a bound taken in the same
		/// figure, which scales with the machine's load and so covers those waits.
		/// </summary>
		public TimeSpan Unpaused => Wall - Paused;

		/// <summary><see cref="Wall"/> less <see cref="Paused"/> and <see cref="Queued"/>, and never less than <see cref="Ran"/>.</summary>
		public TimeSpan Own
		{
			get
			{
				var left = Wall - Paused - Queued;

				return left > Ran ? left : Ran;
			}
		}

		public override string ToString()
		{
			return string.Create(
				CultureInfo.InvariantCulture,
				$"{Own.TotalMilliseconds:F1} ms of its own ({Wall.TotalMilliseconds:F1} ms on the wall, {Paused.TotalMilliseconds:F1} ms paused for collections, " +
				$"{Queued.TotalMilliseconds:F1} ms waiting for a processor, {Ran.TotalMilliseconds:F1} ms run)");
		}
	}

	public static Mark Start()
	{
		// The slower readings first, so that the wall clock starts closest to the work.
		var scheduled = Now();
		var paused    = GC.GetTotalPauseDuration();

		return new Mark(Stopwatch.GetTimestamp(), paused, scheduled, Environment.CurrentManagedThreadId);
	}

	public static Spent Since(Mark mark)
	{
		var wall   = Stopwatch.GetElapsedTime(mark.Wall);
		var paused = GC.GetTotalPauseDuration() - mark.Paused;

		if (mark.Thread != Environment.CurrentManagedThreadId)
			return new Spent(wall, paused, TimeSpan.Zero, TimeSpan.Zero);

		var scheduled = Now();

		return new Spent(wall, paused, scheduled.Ran - mark.Scheduled.Ran, scheduled.Queued - mark.Scheduled.Queued);
	}

	/// <summary>The time <paramref name="run"/> took of its own.</summary>
	public static TimeSpan Time(Action run)
	{
		var mark = Start();

		run();

		return Since(mark).Own;
	}

	/// <summary>
	/// Waits with <paramref name="wait"/>, handed the time left, until it answers yes or <paramref name="limit"/> has
	/// passed on the wall clock less the process's pauses for collections, which stop the work waited for as well.
	/// </summary>
	/// <remarks>
	/// For a guard that gives up on work that does not end: a wait of seconds on the wall clock ran out beside the
	/// pauses of a full run on work that ended. The time the waiting thread stood in the queue is not taken off, since
	/// that is not the waited work's.
	/// </remarks>
	public static bool Within(TimeSpan limit, Func<TimeSpan, bool> wait)
	{
		var mark = Start();

		while (true)
		{
			var spent = Since(mark);
			var left  = limit - (spent.Wall - spent.Paused);

			if (left <= TimeSpan.Zero)
				return wait(TimeSpan.Zero);

			if (wait(left))
				return true;
		}
	}

	/// <summary>
	/// The first two figures of <c>/proc/thread-self/schedstat</c>, in nanoseconds: the time this thread has run, and
	/// the time it has stood in the run queue. Zero where there is no such file.
	/// </summary>
	static Scheduled Now()
	{
		if (!OperatingSystem.IsLinux())
			return default;

		string text;

		try
		{
			text = File.ReadAllText("/proc/thread-self/schedstat");
		}
		catch (IOException)
		{
			return default;
		}
		catch (UnauthorizedAccessException)
		{
			return default;
		}

		var fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

		if (fields.Length < 2
			|| !long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ran)
			|| !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var queued))
		{
			return default;
		}

		return new Scheduled(TimeSpan.FromTicks(ran / 100), TimeSpan.FromTicks(queued / 100));
	}
}
