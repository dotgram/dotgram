using System;
using System.Runtime.InteropServices;
using System.Threading;

using DotGram.Tests;

using Xunit;

[assembly: AssemblyFixture(typeof(NativeHeapTrim))]

namespace DotGram.Tests;

/// <summary>
/// On Linux, hands the native heap's free memory back to the system every few seconds while the tests run.
/// </summary>
/// <remarks>
/// The run compiles and jits thousands of generated parsers on dozens of threads at once. The runtime's native
/// allocations for that are short-lived, but glibc keeps what they free in its per-thread arenas and does not return
/// it: in a full run the arenas held 16 GB of free memory beside under 1 GB in use, and the process grew past 20 GB.
/// <c>malloc_trim</c> releases the free pages of every arena. Elsewhere, or on a C library without it, nothing is done.
/// </remarks>
public sealed class NativeHeapTrim : IDisposable
{
	readonly Timer? _timer;

	public NativeHeapTrim()
	{
		if (OperatingSystem.IsLinux())
			_timer = new Timer(static _ => Trim(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
	}

	public void Dispose()
	{
		_timer?.Dispose();
	}

	static int _unavailable;

	static void Trim()
	{
		if (Volatile.Read(ref _unavailable) != 0)
			return;

		try
		{
			_ = malloc_trim(UIntPtr.Zero);
		}
		catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
		{
			Volatile.Write(ref _unavailable, 1);
		}
	}

	[DllImport("libc", EntryPoint = "malloc_trim")]
	static extern int malloc_trim(UIntPtr pad);
}
