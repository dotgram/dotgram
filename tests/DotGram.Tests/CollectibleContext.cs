using System;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Threading;

namespace DotGram;

/// <summary>
/// Runs code that was compiled during a test inside a collectible context, on a thread that ends before the context is
/// unloaded.
/// </summary>
/// <remarks>
/// Emitted parsers keep <c>[ThreadStatic]</c> pools. From .NET 9 on, threads that touched a thread-static of a
/// collectible assembly and exit while that assembly's context is being collected corrupt the managed heap: the
/// process dies in the garbage collector (an internal CLR error <c>0x80131506</c> or an access violation on Windows,
/// SIGSEGV on Linux), or goes on with a damaged heap and reads wrong. Thread-pool threads are such threads: the pool
/// retires idle ones at any moment. .NET 8 is not affected, and neither is a thread that has ended before
/// <see cref="AssemblyLoadContext.Unload"/>: so every call into the loaded code is made on a thread of its own, which is
/// joined before the context is let go of. Nothing loaded may be touched from another thread, the caller's included:
/// a value of a type from the context is read inside the callback, not after it.
/// </remarks>
static class CollectibleContext
{
	/// <summary>
	/// Creates a collectible context, hands it to <paramref name="use"/> on a thread of its own, waits for that thread to
	/// end and unloads the context; what <paramref name="use"/> throws is thrown here.
	/// </summary>
	/// <param name="name">The context's name.</param>
	/// <param name="use">Loads what it runs into the context it is given, and runs it.</param>
	/// <param name="stackSize">The thread's stack in bytes; 0 is the runtime's default.</param>
	public static void Run(string name, Action<AssemblyLoadContext> use, int stackSize = 0)
	{
		var                    context = new AssemblyLoadContext(name, isCollectible: true);
		ExceptionDispatchInfo? failure = null;

		var thread = new Thread(
			() =>
			{
				try
				{
					use(context);
				}
				catch (Exception exception)
				{
					failure = ExceptionDispatchInfo.Capture(exception);
				}
			},
			stackSize);

		try
		{
			thread.Start();
			thread.Join();
		}
		finally
		{
			context.Unload();
		}

		failure?.Throw();
	}

	/// <summary>The same, for one assembly image: loaded into the context on that thread and handed to <paramref name="use"/>.</summary>
	public static void Run(string name, byte[] image, Action<Assembly> use, int stackSize = 0)
	{
		Run(
			name,
			context =>
			{
				using var stream = new MemoryStream(image, writable: false);

				use(context.LoadFromStream(stream));
			},
			stackSize);
	}
}
