using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

using Bench;

// bench icount <row,…|all>          instructions per level (slope between two sizes), PGO off, warmed
// bench deep <row> <n> [refused]     one reading at size n: time, hand-offs, threads, peak working set
// bench diff <maxlen>                every text up to maxlen over the rows' alphabets: recursion vs island/loop agree

var rows = new Dictionary<string, (Func<int, bool, string> Text, Func<string, bool>[] Sides, string[] Names, Func<int>? Hops)>
{
	["br"] = (Brackets, [t => Br.TryParseE(t).IsSuccess, t => BrIsland.TryParseE(t).IsSuccess], ["reader", "counter"], () => Br.Hops),
	["br-noprobe"] = (Brackets, [t => Br.TryParseE(t).IsSuccess, t => BrNoProbe.TryParseE(t).IsSuccess], ["reader", "reader-noprobe"], null),
	["kindsv-noprobe"] = (KindsText, [t => KindsV.TryParseV(t).IsSuccess, t => KindsVNoProbe.TryParseV(t).IsSuccess], ["reader", "reader-noprobe"], null),
	["brv"] = (Brackets, [t => BrV.TryParseE(t).IsSuccess], ["reader"], () => BrV.Hops),
	["nest"] = (NestText, [t => Nest.TryParseS(t).IsSuccess, t => NestIsland.TryParseS(t).IsSuccess], ["reader", "counter"], () => Nest.Hops),
	["kinds"] = (KindsText, [t => Kinds.TryParseV(t).IsSuccess, t => KindsIsland.TryParseV(t).IsSuccess], ["reader", "kindstack"], () => Kinds.Hops),
	["kindsv"] = (KindsText, [t => KindsV.TryParseV(t).IsSuccess, t => Hand.Recursive(t) >= 0, t => Hand.RecursiveProbed(t) >= 0, t => Hand.RecursiveAddressed(t) >= 0, t => Hand.Stacked(t) >= 0], ["reader", "hand-rec", "hand-rec+probe", "hand-rec+addr", "hand-stack"], () => KindsV.Hops),
	["door9"] = (Door9Text, [t => Door9.TryParseP(t).IsSuccess, t => Door9Island.TryParseP(t).IsSuccess], ["reader", "counter"], null),
	["right"] = (ListText, [t => RightRec.TryParseL(t).IsSuccess, t => RightLoop.TryParseL(t).IsSuccess], ["recursion", "loop"], () => RightRec.Hops),
	["rightv"] = (ListText, [t => RightRecV.TryParseL(t).IsSuccess, t => RightLoopV.TryParseL(t).IsSuccess], ["recursion", "loop"], () => RightRecV.Hops),
	["prefixv"] = (PrefixText, [t => PrefixRecV.TryParseU(t).IsSuccess, t => PrefixLoopV.TryParseU(t).IsSuccess], ["recursion", "loop"], () => PrefixRecV.Hops),
};

switch (args[0])
{
	case "icount":
		ICount(args.Length > 1 ? args[1] : "all", args.Length > 2 ? int.Parse(args[2]) : 10, args.Length > 3 ? int.Parse(args[3]) : 110);
		break;

	case "deep":
		Deep(args[1], int.Parse(args[2]), args.Length > 3 && args[3] == "refused", args.Length > 4 ? int.Parse(args[4]) : -1);
		break;

	case "diff":
		Diff(int.Parse(args[1]));
		break;

	case "margin":
		Margin(int.Parse(args[1]), args.Length > 2 ? args[2] : "");
		break;

	case "sweep":
	{
		var j = JsonReader(args[1]);
		var from = int.Parse(args[2]);
		var to = int.Parse(args[3]);
		var items = int.Parse(args[4]);

		for (var d = from; d <= to; d++)
		{
			var text = MarginText(d, items).Replace('x', '1');
			var w = Stopwatch.StartNew();
			var ok = j(text);
			var ms = w.Elapsed.TotalMilliseconds;

			if (ms > double.Parse(args[5]))
				Console.WriteLine($"sweep depth={d} items={items} {ok} {ms:F1} ms");
		}

		Console.WriteLine("sweep done");
		break;
	}

	case "messages":
	{
		var max = int.Parse(args[1]);
		var pairs = new (string Name, string Alphabet, Func<string, string> A, Func<string, string> B)[]
		{
			("right", ",xy", t => Show((object)RightRec.TryParseL(t)), t => Show(RightLoop.TryParseL(t))),
			("rightv", ",xy", t => Show(RightRecV.TryParseL(t)), t => Show(RightLoopV.TryParseL(t))),
			("prefixv", "-xy", t => Show(PrefixRecV.TryParseU(t)), t => Show(PrefixLoopV.TryParseU(t))),
			("br~island", "()x]", t => Show(Br.TryParseE(t)), t => Show(BrIsland.TryParseE(t))),
			("kinds~island", "[]{},x", t => Show(Kinds.TryParseV(t)), t => Show(KindsIsland.TryParseV(t))),
		};

		foreach (var (name, alphabet, a, b) in pairs)
		{
			int count = 0, position = 0, message = 0;

			foreach (var text in Texts(alphabet, max))
			{
				count++;

				var x = a(text).Split('|');
				var y = b(text).Split('|');

				if (x[1] != y[1])
				{
					if (position++ < 3)
						Console.WriteLine($"  {name} '{text}': {string.Join(" ", x)}  vs  {string.Join(" ", y)}");
				}
				else if (x[2] != y[2] && message++ < 3)
					Console.WriteLine($"  {name} '{text}': {x[2]}  vs  {y[2]}");
			}

			Console.WriteLine($"messages {name,-14} texts={count,-9} position-different={position,-6} message-different={message}");
		}

		break;
	}

	case "door9":
		Door9Ladder(int.Parse(args[1]));
		break;
}

return 0;

static string Show(dynamic match)
{
	return match.IsSuccess ? $"ok|{match.Position}|{match.Value}" : $"no|{match.Position}|{match.Error}";
}

static string Brackets(int n, bool refused)
{
	return new string('(', n) + "x" + new string(')', refused ? n - 1 : n) + (refused ? "]" : "");
}

static string NestText(int n, bool refused)
{
	return new string('(', n) + "ab" + new string(')', refused ? n - 1 : n);
}

// `[x,{x,[x, … x … ]}]`: every level a sibling and a comma before the next level, the kinds alternating.
static string KindsText(int n, bool refused)
{
	var text = new StringBuilder();

	for (var i = 0; i < n; i++)
		text.Append(i % 2 == 0 ? "[x," : "{x,");

	text.Append('x');

	for (var i = n - 1; i >= 0; i--)
		text.Append(refused && i == 0 ? ')' : i % 2 == 0 ? ']' : '}');

	return text.ToString();
}

static string Door9Text(int n, bool refused)
{
	var text = new StringBuilder();

	text.Append('(', n).Append('y');

	for (var i = 0; i < n; i++)
		text.Append(i % 2 == 0 ? ")x" : ")");

	if (refused)
		text.Append('z');

	return text.ToString();
}

static string ListText(int n, bool refused)
{
	return "x" + string.Concat(Enumerable.Repeat(",x", n - 1)) + (refused ? "," : "");
}

static string PrefixText(int n, bool refused)
{
	return new string('-', n) + (refused ? "y" : "x");
}

void ICount(string filter, int small, int large)
{
	using var instructions = new Counter(1);

	Console.WriteLine($"{"row",-10} {"side",-16} {"ins/level",10} {"ins@" + small,10} {"ins@" + large,10}");

	foreach (var (name, row) in rows)
	{
		if (filter != "all" && !filter.Split(',').Contains(name) || name == "door9")
			continue;

		for (var s = 0; s < row.Sides.Length; s++)
		{
			var side = row.Sides[s];
			var a    = row.Text(small, false);
			var b    = row.Text(large, false);

			if (!side(a) || !side(b))
			{
				Console.WriteLine($"{name,-10} {row.Names[s],-16} refuses its own text");
				continue;
			}

			var ia = Steady(side, a, instructions);
			var ib = Steady(side, b, instructions);

			Console.WriteLine($"{name,-10} {row.Names[s],-16} {(ib - ia) / (large - small),10:F1} {ia,10:F0} {ib,10:F0}");
		}
	}
}

static double Steady(Func<string, bool> read, string text, Counter counter)
{
	const int Batch = 2000;

	var warm   = Stopwatch.StartNew();
	var last   = 0.0;
	var steady = 0;

	while (steady < 8 && warm.Elapsed.TotalSeconds < 20)
	{
		var now = Measure(read, text, Batch, counter);

		steady = Math.Abs(now - last) <= last * 0.001 ? steady + 1 : 0;
		last   = now;

		Thread.Sleep(30);
	}

	var all = new List<double>();

	for (var i = 0; i < 11; i++)
		all.Add(Measure(read, text, Batch, counter));

	all.Sort();

	return all[all.Count / 2];
}

static double Measure(Func<string, bool> read, string text, int batch, Counter counter)
{
	var before = counter.Read();

	for (var i = 0; i < batch; i++)
		read(text);

	return (counter.Read() - before) / (double)batch;
}

void Deep(string name, int n, bool refused, int sideOnly)
{
	var row  = rows[name];
	var text = row.Text(n, refused);

	for (var s = 0; s < row.Sides.Length; s++)
	{
		if (sideOnly >= 0 && s != sideOnly)
			continue;

		var threads = Process.GetCurrentProcess().Threads.Count;
		var hops    = row.Hops?.Invoke() ?? 0;
		var watch   = Stopwatch.StartNew();
		string answer;

		try
		{
			answer = row.Sides[s](text) ? "accepted" : "refused";
		}
		catch (Exception e)
		{
			answer = e.GetType().Name;
		}

		var ms = watch.Elapsed.TotalMilliseconds;

		Console.WriteLine($"{name} {row.Names[s],-16} n={n,-9} {(refused ? "refused-input" : "accepted-input"),-15} {answer,-30} {ms,10:F2} ms  hops={(row.Hops?.Invoke() ?? 0) - hops}  threads+={Process.GetCurrentProcess().Threads.Count - threads}  peakWS={Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
	}
}

// A list of `items` siblings inside `depth` brackets: `[`×depth x,x,…,x `]`×depth.
static string MarginText(int depth, int items)
{
	var text = new StringBuilder();

	text.Append('[', depth).Append('x');

	for (var i = 1; i < items; i++)
		text.Append(",x");

	text.Append(']', depth);

	return text.ToString();
}

void Margin(int items, string json)
{
	Func<string, bool> read = json.Length > 0 ? JsonReader(json) is var j ? t => j(t.Replace('x', '1')) : null! : t => Kinds.TryParseV(t).IsSuccess;
	Func<int> hops = () => Kinds.Hops;

	// Where the first hand-off happens for a list of one: the depth the margin is at.
	var low = 1000;
	var high = 2000000;

	read(MarginText(low, 1));

	while (high - low > 1)
	{
		var mid = (low + high) / 2;
		var before = Process.GetCurrentProcess().Threads.Count;
		var h = hops();
		var watch = Stopwatch.StartNew();

		read(MarginText(mid, 1));

		var hopped = json.Length > 0 ? Process.GetCurrentProcess().Threads.Count > before : hops() > h;

		if (hopped)
			high = mid;
		else
			low = mid;

		if (json.Length > 0)
			Thread.Sleep(300);
	}

	Console.WriteLine($"first hand-off at depth {high}");

	foreach (var depth in Enumerable.Range(high - 12, 24).Where(d => d > 0).Concat([high / 2, high + 1000]))
	{
		var text = MarginText(depth, items);
		var h = hops();
		var watch = Stopwatch.StartNew();
		var ok = read(text);

		Console.WriteLine($"margin depth={depth,-8} items={items,-8} {ok,-5} {watch.Elapsed.TotalMilliseconds,10:F1} ms  hops={hops() - h}");
	}
}

static Func<string, bool> JsonReader(string dll)
{
	var assembly = System.Reflection.Assembly.LoadFrom(dll);
	var type = assembly.GetType("DotGram.Web.JsonValue")!;
	var parse = type.GetMethod("TryParse", [typeof(string), type.MakeByRefType()])!;

	return t =>
	{
		var args = new object?[] { t, null };

		return (bool)parse.Invoke(null, args)!;
	};
}

void Door9Ladder(int max)
{
	foreach (var n in new[] { 4, 8, 12, 14, 16, 18, 20, 22, 24 }.Where(n => n <= max))
	{
		foreach (var refused in new[] { false, true })
		{
			var text = Door9Text(n, refused);
			var w1   = Stopwatch.StartNew();
			var a1   = Door9.TryParseP(text).IsSuccess;
			var t1   = w1.Elapsed.TotalMilliseconds;
			var w2   = Stopwatch.StartNew();
			var a2   = Door9Island.TryParseP(text).IsSuccess;
			var t2   = w2.Elapsed.TotalMilliseconds;

			Console.WriteLine($"door9 n={n,-3} {(refused ? "refused" : "accepted"),-9} reader {a1,-5} {t1,10:F3} ms   counter {a2,-5} {t2,8:F4} ms");
		}
	}

	foreach (var n in new[] { 1000, 100000, 1000000 })
	{
		var text = Door9Text(n, true);
		var w2   = Stopwatch.StartNew();
		var a2   = Door9Island.TryParseP(text).IsSuccess;

		Console.WriteLine($"door9 n={n,-8} refused   counter {a2,-5} {w2.Elapsed.TotalMilliseconds,8:F3} ms");
	}
}

void Diff(int max)
{
	var alphabets = new Dictionary<string, string>
	{
		["br"] = "()x]", ["nest"] = "()ab", ["kinds"] = "[]{},x", ["door9"] = "()xy", ["right"] = ",xy", ["rightv"] = ",xy", ["prefixv"] = "-xy",
	};

	foreach (var (name, alphabet) in alphabets)
	{
		var row    = rows[name];
		var count  = 0;
		var differ = 0;
		var yes    = 0;

		foreach (var text in Texts(alphabet, max))
		{
			count++;

			var a = row.Sides[0](text);
			var b = row.Sides[1](text);

			if (a)
				yes++;

			if (a != b && differ++ < 5)
				Console.WriteLine($"  {name}: '{text}' {row.Names[0]}={a} {row.Names[1]}={b}");
		}

		Console.WriteLine($"diff {name,-8} texts={count,-9} accepted={yes,-7} different={differ}");
	}

	// The observed skeleton: the value of every accepted text, generated reader against the hand-written explicit stack.
	{
		var count  = 0;
		var differ = 0;

		foreach (var text in Texts("[]{},x", max))
		{
			count++;

			var match = KindsV.TryParseV(text);
			var a     = match.IsSuccess ? match.Value : -1;
			var b     = Hand.Stacked(text);
			var c     = Hand.Recursive(text);

			if ((a != b || a != c) && differ++ < 5)
				Console.WriteLine($"  kindsv: '{text}' reader={a} stack={b} rec={c}");
		}

		Console.WriteLine($"diff kindsv   texts={count,-9} values different={differ}");
	}
}

static IEnumerable<string> Texts(string alphabet, int max)
{
	yield return "";

	var current = new List<string> { "" };

	for (var length = 1; length <= max; length++)
	{
		var next = new List<string>(current.Count * alphabet.Length);

		foreach (var prefix in current)
			foreach (var c in alphabet)
			{
				var text = prefix + c;

				next.Add(text);

				yield return text;
			}

		current = next;
	}
}

/// <summary>One hardware counter of the calling thread, user mode only (perf_event_open).</summary>
sealed unsafe class Counter : IDisposable
{
	readonly int _fd;

	public Counter(ulong config, uint type = 0)
	{
		var attr = stackalloc byte[128];

		new Span<byte>(attr, 128).Clear();

		*(uint*)attr         = type;
		*(uint*)(attr + 4)   = 112;
		*(ulong*)(attr + 8)  = config;
		*(ulong*)(attr + 40) = (1UL << 5) | (1UL << 6);

		_fd = (int)syscall(298, (IntPtr)attr, 0, -1, -1, 0UL);

		if (_fd < 0)
			throw new InvalidOperationException("perf_event_open failed: " + Marshal.GetLastPInvokeError());
	}

	public long Read()
	{
		long value;

		if (read(_fd, &value, 8) != 8)
			throw new InvalidOperationException("reading the counter failed");

		return value;
	}

	public void Dispose()
	{
		close(_fd);
	}

	[DllImport("libc", SetLastError = true)]
	static extern long syscall(long number, IntPtr attr, int pid, int cpu, int group, ulong flags);

	[DllImport("libc", SetLastError = true)]
	static extern nint read(int fd, void* buffer, nint count);

	[DllImport("libc")]
	static extern int close(int fd);
}
