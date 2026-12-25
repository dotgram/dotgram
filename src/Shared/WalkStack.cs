using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace DotGram;

/// <summary>
/// The stack a walk of a deep tree runs on: whether it has room for one more level, and a stack of
/// its own to go on with where it has not.
/// </summary>
/// <remarks>
/// <para>
/// The generated parsers read a nest of any depth — a chain of a hundred thousand <c>+</c>, ten
/// thousand <c>CASE</c> one inside the next, a <c>?.</c> after every member — because a generated
/// reader that runs its stack low carries the reading onto a thread of its own and goes on there.
/// What the generator writes is all that does: the code a library writes around a parser — the
/// actions that build a value from what was read, and whatever walks the value afterwards — recurses
/// on whatever stack it is called on, and a deep enough input ends the process. A stack overflow is
/// not an exception and nothing catches it, so a walk that recurses as deep as its input has to do
/// what the reader does. The recursive walks of DotGram.Sql, DotGram.ExpressionLanguage and
/// DotGram.QueryLanguage do it through this class, and a test of each package's sources fails on a
/// cycle of calls that does not pass a check.
/// </para>
/// <para>
/// One source, compiled into every package that sets <c>DotGramWalksDeep</c>
/// (Directory.Build.targets), internal to each.
/// </para>
/// <para>
/// The check is the runtime's, and what it leaves is the 128 KiB it asks for, which is a good deal
/// more than one level of such a walk costs, so checking at every node that can hold another of its
/// kind is enough: no cycle of calls goes round without passing one.
/// </para>
/// </remarks>
static class WalkStack
{
	/// <summary>The stack a walk is carried onto, as much as a generated reader takes for its own.</summary>
	const int Size = 16 * 1024 * 1024;

	/// <summary>Whether there is stack left for one more level.</summary>
	/// <remarks>
	/// <c>TryEnsureSufficientExecutionStack</c> is .NET Core's and .NET Standard 2.1's. Where it is not
	/// there, the older call answers the same question by throwing, which is caught here and taken as
	/// a no — once, on the check that finds the margin gone, and the walk goes on elsewhere.
	/// </remarks>
	public static bool Enough()
	{
#if NETCOREAPP2_0_OR_GREATER || NETSTANDARD2_1_OR_GREATER
		return RuntimeHelpers.TryEnsureSufficientExecutionStack();
#else
		try
		{
			RuntimeHelpers.EnsureSufficientExecutionStack();

			return true;
		}
		catch (InsufficientExecutionStackException)
		{
			return false;
		}
#endif
	}

	/// <summary>
	/// Runs <paramref name="walk"/> over <paramref name="first"/> and <paramref name="second"/> on a
	/// stack of its own and waits for it, throwing what it threw.
	/// </summary>
	/// <remarks>
	/// The walk is handed its arguments rather than capturing them, so that a caller's lambda is
	/// <c>static</c> and the caller allocates nothing on the path that does not go deeper.
	/// </remarks>
	public static void Deeper<T1, T2>(T1 first, T2 second, Action<T1, T2> walk)
	{
		Hand(() => walk(first, second));
	}

	/// <inheritdoc cref="Deeper{T1, T2}(T1, T2, Action{T1, T2})"/>
	public static void Deeper<T1, T2, T3>(T1 first, T2 second, T3 third, Action<T1, T2, T3> walk)
	{
		Hand(() => walk(first, second, third));
	}

	/// <summary>
	/// Runs <paramref name="walk"/> over <paramref name="state"/> on a stack of its own, waits for it and
	/// answers with what it answered, throwing what it threw.
	/// </summary>
	/// <remarks>
	/// For a walk that gives back a value. Its arguments travel as one <paramref name="state"/> — a tuple
	/// where there are several — so that the caller's lambda is <c>static</c>, as above.
	/// </remarks>
	public static TResult Deeper<TState, TResult>(TState state, Func<TState, TResult> walk)
	{
		var result = default(TResult)!;

		Hand(() => result = walk(state));

		return result;
	}

	/// <summary>
	/// Runs <paramref name="step"/> over <paramref name="state"/> on a stack of at least <paramref name="stack"/> bytes,
	/// waits for it and answers with what it answered, throwing what it threw.
	/// </summary>
	/// <remarks>
	/// For a step that is not a walk of ours and cannot check as it goes — the runtime's own, which recurses in native
	/// code over the depth of what it is handed — and whose need the caller has measured before it starts. Up to the
	/// usual size it goes to the usual thread; past that to a thread made for it alone, which ends once it is done.
	/// </remarks>
	public static TResult Deeper<TState, TResult>(TState state, Func<TState, TResult> step, long stack)
	{
		var result = default(TResult)!;

		if (stack <= Size)
			Hand(() => result = step(state));
		else
			new Worker((int)Math.Min(stack, Largest)).Run(() => result = step(state));

		return result;
	}

	/// <summary>The most a thread is asked for: what its size can say, in whole 64 KiB.</summary>
	const int Largest = int.MaxValue & ~0xFFFF;

	/// <summary>The thread this one hands its walks to, while it is still there to take them.</summary>
	[ThreadStatic]
	static Worker? _worker;

	static void Hand(Action walk)
	{
		var worker = _worker;

		if (worker is null || !worker.Take())
			_worker = worker = new Worker();

		worker.Run(walk);
	}

	/// <summary>
	/// A thread with a stack of its own that takes one walk after another from the thread that made it,
	/// and ends when it has been left idle a while.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <b>Why one thread for many walks.</b> A walk that runs a stack low hands over the node it is at,
	/// and when that comes back the stack is as low as it was, so every sibling after it is handed over
	/// too: a list of a hundred thousand values that begins at the margin is a hundred thousand walks.
	/// A thread made for each took 150 microseconds, and such a list was written in fifteen seconds
	/// where it takes a tenth of one; handed to a thread that is already there, each costs a wake-up.
	/// </para>
	/// <para>
	/// <b>Why it ends.</b> It holds a stack, and the pages a deep walk touched stay with it, so it does
	/// not outlive the work by more than <see cref="Linger"/>. The thread that made it may ask again at
	/// the moment it decides to go; the state says which of the two came first, and a thread that finds
	/// it gone makes another.
	/// </para>
	/// <para>
	/// <b>Whose context a walk runs in.</b> The caller's: its execution context — every
	/// <c>AsyncLocal</c> — and its cultures are captured at every hand-off and the walk runs under
	/// them, and the thread goes back to its own afterwards, so nothing one caller set is seen by the
	/// next. What does stay with the thread from one walk to the next is its thread-static state, which
	/// in these libraries is the generated parsers' spare stores — kept per thread for reuse by design, so a
	/// thread that is reused is what they are for. Nothing here assumes a fresh thread.
	/// </para>
	/// <para>
	/// <b>What the walk cannot count on.</b> The thread it was called on: thread-static state the caller set
	/// is not there, and a lock the caller holds is not held there — the caller waits for the walk while
	/// holding it, so a walk that waits for that lock waits for ever. That reaches whatever the walk calls,
	/// a host's code among it, as it reaches the code a generated reader runs after carrying a reading over.
	/// </para>
	/// <para>
	/// <b>How many there are.</b> One for every thread that has handed a walk off in the last
	/// <see cref="Linger"/> milliseconds, and one more for every level of hand-off below that: threads
	/// walking at once times the depth of their trees in stacks, each with 16 MiB of address space and
	/// as much of it in use as the walk touched, and one more, larger, for a step that asked for more. There
	/// is no cap; a reading or a walk this deep is rare, and each such thread ends a tenth of a second
	/// after its last.
	/// </para>
	/// <para>
	/// <b>A wait interrupted.</b> The thread that handed a walk off waits for it to end however the wait
	/// is disturbed: <see cref="Thread.Interrupt"/> is held until the walk is done and then thrown, since
	/// returning early would leave a completion behind for the next walk to take as its own. (One that
	/// meets the walk's end may instead find the wait already over, and is then left pending for the
	/// thread's next wait, as the runtime leaves any interrupt that comes too late.) The interrupt
	/// retires the thread too, and so does anything else that ends the wait early, so that it
	/// is never handed another: a <see cref="SemaphoreSlim"/> whose waiter is interrupted as it is
	/// released does not count that waiter as woken, and never wakes the next one, so the next walk
	/// handed to that thread would wait for ever. The hand-over itself waits for the semaphore's lock
	/// when the worker holds it, and an interrupt there is held the same way rather than leaving the
	/// worker claimed with nothing sent; an interrupt the walk's own code leaves pending on the worker
	/// is dropped, there as in its wait for the next walk, rather than thrown where nothing catches it.
	/// </para>
	/// </remarks>
	sealed class Worker
	{
		const int Idle = 0;
		const int Busy = 1;
		const int Gone = 2;

		/// <summary>How long, in milliseconds, it waits for another walk before it ends.</summary>
		const int Linger = 100;

		readonly SemaphoreSlim _go   = new(0, 1);
		readonly SemaphoreSlim _done = new(0, 1);

		int               _state = Busy;
		volatile bool     _retired;
		Action?           _walk;
		ExecutionContext? _context;
		CultureInfo?      _culture;
		CultureInfo?      _uiCulture;
		Exception?        _thrown;

		/// <summary>The walk, under the context it was handed with.</summary>
		static readonly ContextCallback Walk = static worker => ((Worker)worker!).Walked();

		public Worker()
			: this(Size)
		{
		}

		public Worker(int size)
		{
			var thread = new Thread(Loop, size)
			{
				IsBackground = true,
				Name         = "DotGram deep walk",
			};

			thread.Start();
		}

		/// <summary>Claims it for one more walk, unless it has already ended.</summary>
		public bool Take()
		{
			return !_retired && Interlocked.CompareExchange(ref _state, Busy, Idle) == Idle;
		}

		/// <summary>Runs <paramref name="walk"/> there and waits for it, throwing what it threw.</summary>
		public void Run(Action walk)
		{
			_walk      = walk;
			_context   = ExecutionContext.Capture();
			_culture   = CultureInfo.CurrentCulture;
			_uiCulture = CultureInfo.CurrentUICulture;

			ThreadInterruptedException? interrupted = null;

			// A release waits for the semaphore's lock when another thread holds it, and that wait can be
			// interrupted before the walk is handed over: the interrupt is held like one in the wait below.
			while (true)
			{
				try
				{
					_go.Release();

					break;
				}
				catch (ThreadInterruptedException caught)
				{
					interrupted = caught;
				}
			}

			while (true)
			{
				try
				{
					_done.Wait();

					break;
				}
				catch (ThreadInterruptedException caught)
				{
					interrupted = caught;
				}
				catch
				{
					_retired = true;

					throw;
				}
			}

			if (interrupted is not null)
			{
				// An interrupt that meets the release leaves _done unable to wake its next waiter.
				_retired = true;
				_thrown  = null;

				ExceptionDispatchInfo.Capture(interrupted).Throw();
			}

			var thrown = _thrown;

			_thrown = null;

			if (thrown is not null)
				ExceptionDispatchInfo.Capture(thrown).Throw();
		}

		void Loop()
		{
			while (true)
			{
				try
				{
					if (!_go.Wait(Linger))
					{
						if (Interlocked.CompareExchange(ref _state, Gone, Idle) == Idle)
							return;

						// Claimed in the moment before it could go: the walk is on its way.
						_go.Wait();
					}
				}
				catch (ThreadInterruptedException)
				{
					// Nobody outside holds this thread, but a walk's own code can interrupt it.
					continue;
				}

				var context = _context;

				_context = null;

				if (context is null)
					Walked();
				else
					ExecutionContext.Run(context, Walk, this);

				_walk      = null;
				_culture   = null;
				_uiCulture = null;

				Volatile.Write(ref _state, Idle);

				// An interrupt the walk's own code left pending here is dropped, as the wait above drops it,
				// rather than thrown by a release that waits for the semaphore's lock, where nothing would
				// catch it and the process would go down with this thread.
				while (true)
				{
					try
					{
						_done.Release();

						break;
					}
					catch (ThreadInterruptedException)
					{
					}
				}
			}
		}

		/// <summary>The walk, in the caller's cultures, and the thread's own put back afterwards.</summary>
		void Walked()
		{
			var culture   = CultureInfo.CurrentCulture;
			var uiCulture = CultureInfo.CurrentUICulture;

			try
			{
				CultureInfo.CurrentCulture   = _culture!;
				CultureInfo.CurrentUICulture = _uiCulture!;

				_walk!();
			}
			catch (Exception thrown)
			{
				_thrown = thrown;
			}
			finally
			{
				CultureInfo.CurrentCulture   = culture;
				CultureInfo.CurrentUICulture = uiCulture;
			}
		}
	}
}
