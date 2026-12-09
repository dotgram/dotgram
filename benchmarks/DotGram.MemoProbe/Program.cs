using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

// Scratch probe for the memo design.
//
//   dump <grammar file> <out directory> [engine] [lexical] [deferred] [maythrow] [trace] [counts]
//       writes what the generator writes for the grammar, one file a source, and its diagnostics.
//   run  <source directory> <host file or -> <method> <ladder> [symbols…]
//       compiles the sources of a directory (hand-patched or not) with a host declaration and runs a ladder.
//       ladder: name of a built-in input family, see Ladders below, then ":" and the sizes "4,8,16".
if (args.Length < 1)
	return Usage();

switch (args[0])
{
	case "dump": return Dump(args);
	case "run":  return Run(args);
	case "diff": return Diff(args);
	case "c0":   return MemoModel.C0Gate.Run(args);
	case "tokens": return TokenGate.Gate.Run(args);
	// model ladder <name> <sizes> <plain|armed|dedup> | model diff <grammars> <seed> [inputs] | model pump <grammars> <seed> [inputs]
	case "model":
		return args[1] == "ladder"
			? MemoModel.Driver.Ladder(args[2], args[3].Split(',').Select(static one => int.Parse(one, CultureInfo.InvariantCulture)).ToArray(), args.Length > 4 ? args[4] : "armed")
			: args[1] == "pump"
			? MemoModel.Driver.Pump(int.Parse(args[2], CultureInfo.InvariantCulture), int.Parse(args[3], CultureInfo.InvariantCulture), args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 20)
			: MemoModel.Driver.Differential(int.Parse(args[2], CultureInfo.InvariantCulture), int.Parse(args[3], CultureInfo.InvariantCulture), args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 30);
	default:     return Usage();
}

static int Usage()
{
	Console.Error.WriteLine("usage: dump <grammar> <out dir> [flags] | run <dir> <host|-> <method> <family:sizes> [symbols]");

	return 2;
}

static int Dump(string[] args)
{
	var text    = File.ReadAllText(args[1]);
	var outDir  = args[2];
	var flags   = args.Skip(3).ToHashSet(StringComparer.OrdinalIgnoreCase);
	var options = new GramCompilerOptions
	{
		ClassName             = "Grammar",
		Direct                = !flags.Contains("engine"),
		Lexical               = flags.Contains("lexical"),
		ConstructionsMayThrow = flags.Contains("maythrow"),
		Trace                 = flags.Contains("trace"),
		CountRules            = flags.Contains("counts"),
		BufferedInput         = flags.Contains("buffered"),
		SymbolResolver        = PermissiveSymbolResolver.Instance,
		CSharpScanner         = RoslynCSharpScanner.Instance,
	};

	if (flags.Contains("deferred"))
		options.Carrier = CarrierKind.Deferred;

	if (flags.Contains("immediate"))
		options.Carrier = CarrierKind.Immediate;

	if (flags.Contains("nomemo"))
	{
		options.MemoiseFailures  = false;
		options.MemoiseSuccesses = false;
	}

	DotGram.Grammar.Emit.Machine.PrototypePartMemo = flags.Contains("partmemo");
	DotGram.Grammar.Emit.Machine.PrototypeLookMemo = flags.Contains("lookmemo");
	DotGram.Grammar.Emit.Machine.PrototypeTurnMemo = flags.Contains("turnmemo");
	DotGram.Grammar.Emit.Machine.PrototypeBreak    = flags.FirstOrDefault(static one => one.StartsWith("break=", StringComparison.OrdinalIgnoreCase))?.Substring(6) ?? "";

	var result = GramCompiler.Compile(text, options);

	Directory.CreateDirectory(outDir);

	foreach (var diagnostic in result.Diagnostics)
		Console.WriteLine($"{diagnostic.Id} {diagnostic.Severity}: {diagnostic.Message}");

	var index = 0;

	foreach (var source in result.Sources)
	{
		var path = Path.Combine(outDir, $"{index++:00}-{source.HintName}");

		File.WriteAllText(path, source.Text);
		Console.WriteLine($"wrote {path} ({source.Text.Length} chars)");
	}

	File.WriteAllText(Path.Combine(outDir, "zz-markers.cs"), GramCompiler.EmitMarkerAttributes().Text);
	File.WriteAllText(Path.Combine(outDir, "zz-embedded.cs"), SupportEmitter.EmbeddedAttribute);

	return result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error) ? 1 : 0;
}

static int Run(string[] args)
{
	var directory = args[1];
	var host      = args[2] == "-" ? "" : File.ReadAllText(args[2]);
	var method    = args[3];
	var ladder    = args[4];
	var symbols   = args.Skip(5).ToArray();
	var parse     = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest).WithPreprocessorSymbols(symbols);
	var trees     = new List<SyntaxTree>
	{
		CSharpSyntaxTree.ParseText($"public partial class Grammar {{ {host} }}", parse),
	};

	foreach (var path in Directory.GetFiles(directory, "*.cs").OrderBy(static path => path, StringComparer.Ordinal))
		trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(path), parse, path, Encoding.UTF8));

	var compilation = CSharpCompilation.Create(
		"DotGram.MemoProbe.Emitted",
		trees,
		Basic.Reference.Assemblies.Net100.References.All,
		new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, allowUnsafe: true));

	using var image = new MemoryStream();

	var emitted = compilation.Emit(image);

	if (!emitted.Success)
	{
		foreach (var diagnostic in emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(30))
			Console.WriteLine(diagnostic.ToString());

		return 1;
	}

	image.Position = 0;

	var assembly = new AssemblyLoadContext("probe", isCollectible: true).LoadFromStream(image);
	var type     = assembly.GetType("Grammar")!;
	var entry    = type.GetMethod(method, [typeof(string)]) ?? throw new InvalidOperationException($"no {method}(string)");
	var counters = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
		.Where(static field => field.FieldType == typeof(long) && (field.Name.StartsWith("Count", StringComparison.Ordinal) || field.Name.StartsWith("Probe", StringComparison.Ordinal) || field.Name == "Calls"))
		.ToArray();

	var parts  = ladder.Split(':');
	var family = parts[0];
	var sizes  = parts[1].Split(',').Select(static one => int.Parse(one, CultureInfo.InvariantCulture)).ToArray();
	var limit  = double.Parse(Environment.GetEnvironmentVariable("PROBE_LIMIT_MS") ?? "20000", CultureInfo.InvariantCulture);
	var repeat = int.Parse(Environment.GetEnvironmentVariable("PROBE_REPEAT") ?? "1", CultureInfo.InvariantCulture);

	foreach (var size in sizes)
	{
		var input = Ladders.Make(family, size);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		object? match = null;
		var best = double.MaxValue;
		var before = GC.GetAllocatedBytesForCurrentThread();
		long allocated = 0;

		for (var turn = 0; turn < repeat; turn++)
		{
			if (turn == 1)
				foreach (var counter in counters)
					counter.SetValue(null, 0L);

			var watch = Stopwatch.StartNew();

			match = entry.Invoke(null, [input]);
			watch.Stop();

			if (turn == 0)
				allocated = GC.GetAllocatedBytesForCurrentThread() - before;

			best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
		}

		var matched = match!.GetType();
		var success = (bool)matched.GetProperty("IsSuccess")!.GetValue(match)!;
		var error   = (string?)matched.GetProperty("Error")!.GetValue(match);
		var at      = Convert.ToInt64(matched.GetProperty("Position")!.GetValue(match), CultureInfo.InvariantCulture);
		var value   = success && matched.GetProperty("Value") is { } property ? Convert.ToString(property.GetValue(match), CultureInfo.InvariantCulture) : null;
		var counts  = string.Join(" ", counters.Select(static counter => $"{counter.Name}={counter.GetValue(null)}"));

		if (value is { Length: > 40 })
			value = value.Substring(0, 40) + "…";

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{family} n={size} len={input.Length} ok={success} at={at} ms={best:0.###} alloc={allocated} {counts} value={value} error={error}"));

		if (best > limit)
		{
			Console.WriteLine($"{family}: stopped, a rung took more than {limit} ms");

			break;
		}
	}

	return 0;
}

// diff <dir A> <dir B> <method> <seed> <count> <alphabet, tokens separated by |> <max tokens> : random inputs through both, compared.
static int Diff(string[] args)
{
	var method   = args[3];
	var seed     = int.Parse(args[4], CultureInfo.InvariantCulture);
	var count    = int.Parse(args[5], CultureInfo.InvariantCulture);
	var alphabet = args[6].Split('|');
	var longest  = int.Parse(args[7], CultureInfo.InvariantCulture);
	var a        = Load(args[1], method);
	var b        = Load(args[2], method);
	var random   = new Random(seed);
	var differ   = 0;
	var accepted = 0;
	var shown    = 0;

	for (var i = 0; i < count; i++)
	{
		var length = 1 + random.Next(longest);
		var text   = new StringBuilder();

		for (var t = 0; t < length; t++)
			text.Append(alphabet[random.Next(alphabet.Length)]).Append(random.Next(4) == 0 ? " " : "");

		var input = text.ToString();
		var one   = Answer(a, input);
		var other = Answer(b, input);

		if (one.StartsWith("ok", StringComparison.Ordinal))
			accepted++;

		if (one != other)
		{
			differ++;

			if (shown++ < 12)
				Console.WriteLine($"DIFF on [{input}]\n  A: {one}\n  B: {other}");
		}
	}

	Console.WriteLine($"seed={seed} inputs={count} accepted={accepted} different={differ}");

	return differ == 0 ? 0 : 1;
}

static MethodInfo Load(string directory, string method)
{
	var parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
	var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText("public partial class Grammar { }", parse) };

	foreach (var path in Directory.GetFiles(directory, "*.cs").OrderBy(static path => path, StringComparer.Ordinal))
		trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(path), parse, path, Encoding.UTF8));

	var compilation = CSharpCompilation.Create(
		"DotGram.MemoProbe.Emitted" + Guid.NewGuid().ToString("N"),
		trees,
		Basic.Reference.Assemblies.Net100.References.All,
		new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, allowUnsafe: true));

	using var image = new MemoryStream();

	var emitted = compilation.Emit(image);

	if (!emitted.Success)
		throw new InvalidOperationException(string.Join("\n", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(10)));

	image.Position = 0;

	var assembly = new AssemblyLoadContext("probe" + Guid.NewGuid().ToString("N"), isCollectible: true).LoadFromStream(image);

	return assembly.GetType("Grammar")!.GetMethod(method, [typeof(string)]) ?? throw new InvalidOperationException($"no {method}(string)");
}

static string Answer(MethodInfo entry, string input)
{
	try
	{
		var match   = entry.Invoke(null, [input])!;
		var matched = match.GetType();
		var success = (bool)matched.GetProperty("IsSuccess")!.GetValue(match)!;
		var error   = (string?)matched.GetProperty("Error")!.GetValue(match);
		var at      = Convert.ToInt64(matched.GetProperty("Position")!.GetValue(match), CultureInfo.InvariantCulture);
		var value   = success && matched.GetProperty("Value") is { } property ? Convert.ToString(property.GetValue(match), CultureInfo.InvariantCulture) : null;

		return success ? "ok " + value : "no at=" + at + " " + error;
	}
	catch (TargetInvocationException thrown)
	{
		return "threw " + thrown.InnerException!.GetType().Name + ": " + thrown.InnerException.Message;
	}
}

static class Ladders
{
	internal static string Make(string family, int n)
	{
		switch (family)
		{
			// A choice that reads a recursion in both alternatives: C = 'b'? & A | A; A = 'a' | 'h' & C. Refused.
			case "h-ax":        return new string('h', n) + "ax";
			case "h-a":         return new string('h', n) + "a";
			// A repetition that reads a run two ways: ('a' | 'a' & 'a')+ & 'b'. Refused / accepted.
			case "a-c":         return new string('a', n) + "c";
			case "a-b":         return new string('a', n) + "b";
			case "a":           return new string('a', n);
			// nests
			case "paren-open":  return new string('(', n) + "1";
			case "paren-x":     return new string('(', n) + "1" + new string(')', n) + "x";
			case "paren-ok":    return new string('(', n) + "1" + new string(')', n);
			case "sum-ok":      return string.Concat(Enumerable.Repeat("1+", n)) + "1";
			case "sum-bad":     return string.Concat(Enumerable.Repeat("1+", n)) + "1!";
			case "b":           return new string('b', n);
			case "bx":          return new string('b', n) + "x";
			case "words":       return string.Concat(Enumerable.Repeat("ab ", n));
			case "spaces-x":    return new string(' ', n) + "x" + new string(' ', n);
			case "digits":      return string.Concat(Enumerable.Repeat("12-", n));
			default:
				if (family.StartsWith("lit=", StringComparison.Ordinal))
					return family.Substring(4).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

				if (family.StartsWith("rep=", StringComparison.Ordinal))
				{
					// rep=<prefix>|<unit>|<suffix>: the unit n times.
					var pieces = family.Substring(4).Split('|');

					return pieces[0] + string.Concat(Enumerable.Repeat(pieces[1], n)) + pieces[2];
				}

				if (family.StartsWith("nest=", StringComparison.Ordinal))
				{
					// nest=<open>|<middle>|<close>|<suffix>: open n times, the middle, close n times, the suffix.
					var pieces = family.Substring(5).Split('|');

					return string.Concat(Enumerable.Repeat(pieces[0], n)) + pieces[1] + string.Concat(Enumerable.Repeat(pieces[2], n)) + pieces[3];
				}

				throw new ArgumentException($"no ladder '{family}'");
		}
	}
}
