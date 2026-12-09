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

namespace TokenGate;

/// <summary>
/// The token half of the memo's gate: a family is a grammar aimed at one ingredient of a key, with witnesses and a
/// generator of inputs biased to its shape. Each family is read, on every carrier, by the parser with no memo, by
/// the design and by each control that leaves the ingredient out, and every answer is held to the first's: verdict,
/// value, position, length, the whole message and the outcome, or the exception thrown.
/// </summary>
/// <remarks>
///   tokens [family|all] [seed] [count]            the families; exit 0 only where every design row has no
///                                                 difference and every control row aimed at its family has one
///   tokens random [seed] [grammars] [inputs] [dir] grammars drawn from a pool of alternatives, design against no memo
///   tokens grammars dir                           writes the families' grammars
///   tokens answer family carrier input…           what each variant of a family answers, in full
/// </remarks>
static class Gate
{
	/// <summary>The carriers a family is read on where it names none.</summary>
	internal static readonly string[] Carriers = ["immediate", "deferred", "maythrow"];

	/// <summary>The scratch's switches that make the design: failure bits on units and turns, and the look class.</summary>
	const string DesignFlags = "partmemo lookmemo turnmemo";

	internal static int Run(string[] args)
	{
		if (args.Length > 1 && args[1] == "random")
			return RandomGrammars.Run(args);

		// tokens grammars <directory>: each family's grammar, with the C# its constructions call where it has any.
		if (args.Length > 2 && args[1] == "grammars")
		{
			Directory.CreateDirectory(args[2]);

			foreach (var family in Families.All())
			{
				var host = family.Host.Length > 0 ? $"// The parser's class holds: {family.Host}\n" : "";

				File.WriteAllText(Path.Combine(args[2], family.Name + ".gram"), $"// {family.Name}: {family.Aim}\n{host}\n{family.Grammar}\n");
			}

			return 0;
		}

		// tokens answer <family> <carrier> <input>…: what each variant of a family answers, in full.
		if (args.Length > 3 && args[1] == "answer")
			return Answers(args[2], args[3], args.Skip(4).ToArray());

		var name  = args.Length > 1 ? args[1] : "all";
		var seed  = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
		var count = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 20000;
		var known = Families.All();
		var chosen = name == "all" ? known : known.Where(family => family.Name == name).ToList();

		if (chosen.Count == 0)
		{
			Console.Error.WriteLine($"no family '{name}': {string.Join(", ", known.Select(static family => family.Name))}");

			return 2;
		}

		Console.WriteLine($"# tokens {name} seed={seed} count={count}; design = {DesignFlags}; carriers {string.Join(", ", Carriers)}");
		Console.WriteLine(Row.Header);

		var failures = new List<string>();
		var clock    = Stopwatch.StartNew();

		foreach (var family in chosen)
		{
			failures.AddRange(RunFamily(family, seed, count));

			// Unloaded between families: every parser of one is unreachable once its rows are written.
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();
		}

		Console.WriteLine();
		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"# {clock.Elapsed.TotalSeconds:0} s"));

		if (failures.Count == 0)
		{
			Console.WriteLine("gate: PASS (every design row 0 different, every aimed control row at least 1)");

			return 0;
		}

		Console.WriteLine("gate: FAIL");

		foreach (var failure in failures)
			Console.WriteLine("  " + failure);

		return 1;
	}

	/// <summary>What the parser with no memo, the design and each control of a family answer to the inputs given.</summary>
	static int Answers(string name, string carrier, string[] inputs)
	{
		var family = Families.All().Single(one => one.Name == name);
		var flags  = new List<(string Name, string Flags)> { ("nomemo", "nomemo"), ("design", DesignFlags) };

		foreach (var control in family.Controls.Concat(family.Informational))
			flags.Add(("break=" + control.Split('@')[0], DesignFlags + " break=" + control.Split('@')[0]));

		foreach (var (variant, set) in flags)
		{
			var parser = Parser.Load(family.Grammar, family.Host, carrier, set, out var why);

			foreach (var input in inputs)
				Console.WriteLine($"{family.Name} {carrier} {variant} [{input}]: {(parser is null ? "refused by the generator: " + why : parser.Answer(input).Said)}");
		}

		return 0;
	}

	/// <summary>One family on every carrier it names: its rows, and what the gate holds against them.</summary>
	static List<string> RunFamily(Family family, int seed, int count)
	{
		var failures = new List<string>();

		foreach (var carrier in family.Carriers ?? Carriers)
		{
			var variants = new List<(string Name, string Flags, bool Aimed)>
			{
				("nomemo", "nomemo", false),
				("design", DesignFlags, false),
			};

			// A control written `name@carrier` is aimed on that carrier alone: the ingredient is written nowhere else.
			foreach (var control in family.Controls)
			{
				var parts = control.Split('@');

				if (parts.Length == 1 || parts[1] == carrier)
					variants.Add(("break=" + parts[0], DesignFlags + " break=" + parts[0], true));
			}

			foreach (var control in family.Informational)
				variants.Add(("break=" + control + " (info)", DesignFlags + " break=" + control, false));

			var parsers = new List<Parser>();
			var refused = false;

			foreach (var variant in variants)
			{
				var parser = Parser.Load(family.Grammar, family.Host, carrier, variant.Flags, out var why);

				if (parser is null)
				{
					Console.WriteLine($"{family.Name,-10} {carrier,-9} {variant.Name,-28} refused by the generator: {why}");
					failures.Add($"{family.Name} {carrier} {variant.Name}: refused by the generator");
					refused = true;

					break;
				}

				parsers.Add(parser);
			}

			if (refused)
				continue;

			var rows = new Row[parsers.Count];

			for (var i = 0; i < rows.Length; i++)
				rows[i] = new Row(family.Name, carrier, variants[i].Name, Sites(family, parsers[i].Source));

			// The same inputs on every carrier, and in every process: the seed and the family's name, hashed by hand.
			var random  = new Random(Stable(seed, family.Name));
			var inputs  = family.Witnesses.Select(static one => (Text: one, Witness: true))
				.Concat(Enumerable.Range(0, count).Select(_ => (Text: family.Generate(random), Witness: false)));

			foreach (var (text, witness) in inputs)
			{
				var baseline = parsers[0].Answer(text);

				for (var i = 0; i < parsers.Count; i++)
				{
					var answer = i == 0 ? baseline : parsers[i].Answer(text);

					rows[i].Count(text, witness, baseline, answer);
				}
			}

			for (var i = 0; i < rows.Length; i++)
			{
				Console.WriteLine(rows[i]);

				if (variants[i].Name == "design" && rows[i].Different > 0)
					failures.Add($"{family.Name} {carrier} design: {rows[i].Different} different");

				if (variants[i].Aimed && rows[i].Different == 0)
					failures.Add($"{family.Name} {carrier} {variants[i].Name}: the control found no difference");
			}

			if (family.Ladder is { } ladder)
			{
				Ladder(family, carrier, "nomemo", parsers[0], ladder.Plain, ladder.Make, ladder.PlainLimitMs);
				Ladder(family, carrier, "design", parsers[1], ladder.Designed, ladder.Make, double.MaxValue);
			}

			parsers.Clear();
		}

		return failures;
	}

	/// <summary>A seed from a number and a name that every process computes alike (<see cref="HashCode"/> is salted per process).</summary>
	internal static int Stable(int seed, string name)
	{
		var hash = 2166136261u ^ (uint)seed;

		foreach (var c in name)
			hash = (hash ^ c) * 16777619u;

		return (int)(hash & 0x7FFFFFFF);
	}

	/// <summary>How many places of the design's parser the family's ingredient is written at, as the family counts them.</summary>
	static string Sites(Family family, string source)
	{
		if (family.Sites.Length == 0)
			return "";

		return string.Join(" ", family.Sites.Select(site => site.Label + "=" + Occurrences(source, site.Marker).ToString(CultureInfo.InvariantCulture)));
	}

	internal static int Occurrences(string text, string marker)
	{
		var found = 0;

		for (var at = text.IndexOf(marker, StringComparison.Ordinal); at >= 0; at = text.IndexOf(marker, at + marker.Length, StringComparison.Ordinal))
			found++;

		return found;
	}

	/// <summary>A ladder: one reading a rung, the best of five, until a rung takes longer than the limit.</summary>
	static void Ladder(Family family, string carrier, string variant, Parser parser, int[] sizes, Func<int, string> make, double limitMs)
	{
		foreach (var size in sizes)
		{
			var input = make(size);
			var best  = double.MaxValue;
			var said  = "";

			for (var turn = 0; turn < (limitMs == double.MaxValue ? 5 : 1); turn++)
			{
				var watch = Stopwatch.StartNew();

				said = parser.Answer(input).Said;
				watch.Stop();
				best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
			}

			if (said.Length > 40)
				said = said.Substring(0, 40) + "…";

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ladder {family.Name} {carrier} {variant} n={size} tokens={input.Length} ms={best:0.###} {said}"));

			if (best > limitMs)
			{
				Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ladder {family.Name} {carrier} {variant}: stopped, a rung took more than {limitMs} ms"));

				break;
			}
		}
	}
}

/// <summary>One row of the gate: a family, a carrier and a variant, held to the parser with no memo.</summary>
sealed class Row(string family, string carrier, string variant, string sites)
{
	internal const string Header = "family     carrier   variant                      inputs accepted    threw  starved different  verdict raw-diff  sites / first difference";

	int _inputs;
	int _accepted;
	int _threw;
	int _starved;
	int _verdict;
	int _raw;
	string? _first;
	string? _firstWitness;
	string? _firstRaw;

	internal int Different { get; private set; }

	internal void Count(string input, bool witness, (string Said, string Raw) baseline, (string Said, string Raw) answer)
	{
		_inputs++;

		if (baseline.Said.StartsWith("Success", StringComparison.Ordinal))
			_accepted++;

		if (baseline.Said.StartsWith("threw", StringComparison.Ordinal))
			_threw++;

		if (baseline.Said.StartsWith("Starved", StringComparison.Ordinal))
			_starved++;

		if (baseline.Raw != answer.Raw)
		{
			_raw++;

			// The message is made from these lists; where it is the same and they are not, the first such is shown.
			if (baseline.Said == answer.Said)
				_firstRaw ??= $"[{input}]\n      no memo: {baseline.Raw}\n      this:    {answer.Raw}";
		}

		if (baseline.Said == answer.Said)
			return;

		Different++;

		// The verdict alone: accepted, refused (either way), or thrown.
		if (Verdict(baseline.Said) != Verdict(answer.Said))
			_verdict++;

		var shown = $"[{input}]\n      no memo: {baseline.Said}\n      this:    {answer.Said}";

		if (witness && _firstWitness is null)
			_firstWitness = "witness " + shown;

		_first ??= (witness ? "witness " : "random ") + shown;
	}

	static string Verdict(string said)
	{
		return said.StartsWith("Success", StringComparison.Ordinal) ? "accepted" : said.StartsWith("threw", StringComparison.Ordinal) ? "threw" : "refused";
	}

	public override string ToString()
	{
		var line = string.Create(CultureInfo.InvariantCulture, $"{family,-10} {carrier,-9} {variant,-28} {_inputs,6} {_accepted,8} {_threw,8} {_starved,8} {Different,9} {_verdict,8} {_raw,8}  {sites}");

		if (_firstWitness is not null)
			line += "\n    first witness that differs: " + _firstWitness;

		if (_first is not null && !ReferenceEquals(_first, _firstWitness) && !_first.Equals(_firstWitness, StringComparison.Ordinal))
			line += "\n    first that differs: " + _first;

		if (_firstRaw is not null && Different == 0)
			line += "\n    first raw lists that differ under the same message: " + _firstRaw;

		return line;
	}
}

/// <summary>A generated parser compiled in a collectible context, and how its answers are read.</summary>
sealed class Parser
{
	MethodInfo _entry = null!;
	PropertyInfo _length = null!;
	FieldInfo? _expected;
	FieldInfo? _tied;

	/// <summary>What the generator wrote, for counting the places an ingredient is written at.</summary>
	internal string Source { get; private set; } = "";

	/// <summary>
	/// Generates the parser of a grammar over tokens on a carrier, with the scratch's switches the flags name, and
	/// compiles it in-process; null, with the reason, where the generator or the compiler refuses.
	/// </summary>
	internal static Parser? Load(string grammar, string host, string carrier, string flags, out string? why)
	{
		var set     = flags.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
		var options = new GramCompilerOptions
		{
			ClassName             = "Grammar",
			Direct                = true,
			Lexical               = true,
			ConstructionsMayThrow = carrier == "maythrow",
			SymbolResolver        = PermissiveSymbolResolver.Instance,
			CSharpScanner         = RoslynCSharpScanner.Instance,
			Carrier               = carrier == "deferred" ? CarrierKind.Deferred : CarrierKind.Immediate,
		};

		if (set.Contains("nomemo"))
		{
			options.MemoiseFailures  = false;
			options.MemoiseSuccesses = false;
		}

		GramCompilation result;

		Machine.PrototypePartMemo = set.Contains("partmemo");
		Machine.PrototypeLookMemo = set.Contains("lookmemo");
		Machine.PrototypeTurnMemo = set.Contains("turnmemo");
		Machine.PrototypeBreak    = set.FirstOrDefault(static one => one.StartsWith("break=", StringComparison.Ordinal))?.Substring(6) ?? "";

		try
		{
			result = GramCompiler.Compile(grammar, options);
		}
		finally
		{
			Machine.PrototypePartMemo = false;
			Machine.PrototypeLookMemo = false;
			Machine.PrototypeTurnMemo = false;
			Machine.PrototypeBreak    = "";
		}

		var errors = result.Diagnostics.Where(static one => one.Severity == GramSeverity.Error).ToList();

		if (errors.Count > 0 || result.Sources.Count == 0)
		{
			why = errors.Count > 0 ? string.Join("; ", errors.Take(3).Select(static one => $"{one.Id}: {one.Message}")) : "no sources";

			return null;
		}

		var parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
		var trees = new List<SyntaxTree>
		{
			CSharpSyntaxTree.ParseText($"public partial class Grammar {{ {host} }}", parse),
			CSharpSyntaxTree.ParseText(GramCompiler.EmitMarkerAttributes().Text, parse),
			CSharpSyntaxTree.ParseText(SupportEmitter.EmbeddedAttribute, parse),
		};

		var source = new StringBuilder();

		foreach (var one in result.Sources)
		{
			trees.Add(CSharpSyntaxTree.ParseText(one.Text, parse, one.HintName, Encoding.UTF8));
			source.Append(one.Text);
		}

		var compilation = CSharpCompilation.Create(
			"DotGram.TokenGate.Emitted" + Guid.NewGuid().ToString("N"),
			trees,
			Basic.Reference.Assemblies.Net100.References.All,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, allowUnsafe: true));

		using var image = new MemoryStream();

		var emitted = compilation.Emit(image);

		if (!emitted.Success)
		{
			why = "C#: " + string.Join("; ", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(3));

			return null;
		}

		image.Position = 0;

		var assembly = new AssemblyLoadContext("tokengate" + Guid.NewGuid().ToString("N"), isCollectible: true).LoadFromStream(image);
		var entry    = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string)]);

		if (entry is null)
		{
			why = "no TryParseStart(string)";

			return null;
		}

		var match = entry.ReturnType;

		why = null;

		return new Parser
		{
			_entry    = entry,
			_length   = match.GetProperty("Length")!,
			_expected = match.GetField("_expected", BindingFlags.NonPublic | BindingFlags.Instance),
			_tied     = match.GetField("_tied", BindingFlags.NonPublic | BindingFlags.Instance),
			Source    = source.ToString(),
		};
	}

	/// <summary>
	/// What the parser answers: the match as it says itself (outcome, position, value or the whole message) and its
	/// length, or the exception it threw; and, beside it, the raw lists the message was made from.
	/// </summary>
	internal (string Said, string Raw) Answer(string input)
	{
		object match;

		try
		{
			match = _entry.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [input], CultureInfo.InvariantCulture)!;
		}
		catch (Exception thrown)
		{
			var said = "threw " + thrown.GetType().Name + ": " + thrown.Message;

			return (said, said);
		}

		string text;

		try
		{
			text = match.ToString() + " len=" + Convert.ToString(_length.GetValue(match), CultureInfo.InvariantCulture);
		}
		catch (Exception thrown)
		{
			text = "threw while saying it " + thrown.GetType().Name + ": " + thrown.Message;
		}

		var expected = _expected?.GetValue(match) as string[];
		var tied     = _tied?.GetValue(match) as string[][];
		var raw      = text + " | " + (expected is null ? "-" : string.Join("|", expected)) + " | " +
			(tied is null ? "-" : string.Join("/", tied.Select(static one => string.Join("|", one))));

		return (text, raw);
	}
}
