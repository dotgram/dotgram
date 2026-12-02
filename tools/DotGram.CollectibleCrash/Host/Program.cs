using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

// Usage:
//   Host emit [static]                    a dynamic collectible assembly with one [ThreadStatic] int (or, with
//                                         `static`, a plain static int), touched on pool threads, dropped, collected
//   Host plugin <dll> <type> <method>     loads <dll> into a collectible load context, calls the static
//                                         int <method>(string) of <type> on pool threads, unloads, collects
// Environment:
//   REPRO_SECONDS=<n>    stop after n seconds and exit 0 (default 60)
//   REPRO_MODE=dedicated the calls run on one thread of our own that has ended before the context is unloaded
// Exit 0 with "survived" when nothing crashed in the time given.
var mode    = args.Length > 0 ? args[0] : "emit";
var seconds = int.Parse(Environment.GetEnvironmentVariable("REPRO_SECONDS") ?? "60");
var started = DateTime.UtcNow;
var done    = 0;

Console.WriteLine($"{string.Join(' ', args)}; runtime {Environment.Version}, server GC {System.Runtime.GCSettings.IsServerGC}, mode {Environment.GetEnvironmentVariable("REPRO_MODE") ?? "pool"}");

using var stop = new Timer(
	_ =>
	{
		Console.WriteLine($"survived {seconds} s, {done} rounds");
		Environment.Exit(0);
	},
	null,
	seconds * 1000,
	Timeout.Infinite);

var bytes = mode == "plugin" ? File.ReadAllBytes(args[1]) : [];

Parallel.For(0, int.MaxValue, new ParallelOptions { MaxDegreeOfParallelism = 8 }, round =>
{
	var alive = mode == "plugin" ? RunPlugin(bytes, args[2], args[3], round) : RunEmitted(args.Length > 1 && args[1] == "static", round);

	for (var i = 0; i < 10 && alive.IsAlive; i++)
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();
	}

	var n = Interlocked.Increment(ref done);

	if (n % 1000 == 0)
	{
		Console.WriteLine($"{n} rounds, {(DateTime.UtcNow - started).TotalSeconds:F0} s, alive {alive.IsAlive}");
	}
});

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference RunEmitted(bool plain, int round)
{
	var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Emitted" + round), AssemblyBuilderAccess.RunAndCollect);
	var type     = assembly.DefineDynamicModule("Emitted").DefineType("Counter", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
	var field    = type.DefineField("count", typeof(int), FieldAttributes.Private | FieldAttributes.Static);

	if (!plain)
	{
		field.SetCustomAttribute(new CustomAttributeBuilder(typeof(ThreadStaticAttribute).GetConstructor(Type.EmptyTypes)!, []));
	}

	var method = type.DefineMethod("Touch", MethodAttributes.Public | MethodAttributes.Static, typeof(int), Type.EmptyTypes);
	var il     = method.GetILGenerator();

	il.Emit(OpCodes.Ldsfld, field);
	il.Emit(OpCodes.Ldc_I4_1);
	il.Emit(OpCodes.Add);
	il.Emit(OpCodes.Dup);
	il.Emit(OpCodes.Stsfld, field);
	il.Emit(OpCodes.Ret);

	var touch = type.CreateType().GetMethod("Touch")!.CreateDelegate<Func<int>>();

	Call(64, _ => touch());

	return new WeakReference(touch.Method.DeclaringType!.Assembly);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference RunPlugin(byte[] bytes, string typeName, string methodName, int round)
{
	var context = new AssemblyLoadContext("Plugin" + round, isCollectible: true);
	var parse   = context.LoadFromStream(new MemoryStream(bytes)).GetType(typeName, throwOnError: true)!.GetMethod(methodName, [typeof(string)])!.CreateDelegate<Func<string, int>>();

	Call(64, i => parse(string.Join("+", Enumerable.Repeat("12*(3+4)", 1 + (i % 16)))));
	context.Unload();

	return new WeakReference(context);
}

static void Call(int calls, Func<int, int> call)
{
	if (Environment.GetEnvironmentVariable("REPRO_MODE") == "dedicated")
	{
		var thread = new Thread(() =>
		{
			for (var i = 0; i < calls; i++)
			{
				call(i);
			}
		});

		thread.Start();
		thread.Join();

		return;
	}

	Parallel.For(0, calls, i =>
	{
		call(i);
	});
}
