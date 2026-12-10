using System.Globalization;
using System.Runtime.Loader;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MemoModel;

/// <summary>What the generator's parser, compiled from a model grammar, answers: both renderings.</summary>
sealed class Real
{
	/// <summary>The parser read by methods, and the one read by the engine: null where the generator or the C# compiler refused the grammar.</summary>
	public Func<string, string>? ParseMethods, ParseEngine, FindMethods, FindEngine;

	/// <summary>Why a rendering is missing: the generator's error ids and first message, or the C# compiler's.</summary>
	public string? RefusedMethods, RefusedEngine;

	/// <summary>The warnings and notes the generator gave, ids only, each once.</summary>
	public string Notes = "";

	public string Gram = "";

	/// <summary>
	/// Whether the generator reads a rule of the grammar as the left recursion it is where its recognizer does not
	/// move (GRAM5021 says so): seeds in their order and then as many steps as fit, which is another order of
	/// readings than the rule as written with its entries counted, the only one the model has.
	/// </summary>
	public bool Rewritten;
}

/// <summary>What a generated parser answered, read back from the text the host's adapter writes.</summary>
readonly struct RealAnswer
{
	public readonly bool Accepted;
	public readonly int Start, End;
	public readonly string Derivation;
	public readonly int Position;
	public readonly string Outcome, Error;
	public readonly string? Threw;

	public RealAnswer(string text, bool find, int length)
	{
		Start      = -1;
		End        = -1;
		Derivation = "";
		Position   = -1;
		Outcome    = "";
		Error      = "";
		Threw      = null;

		var parts = text.Split('|', find ? 4 : 2);

		Accepted = parts[0] == "ok";

		if (parts[0] == "threw")
		{
			Threw = text;

			return;
		}

		if (!Accepted)
		{
			if (!find)
			{
				var refusal = text.Split('|', 4);

				Position = int.Parse(refusal[1], CultureInfo.InvariantCulture);
				Outcome  = refusal[2];
				Error    = refusal[3];
			}

			return;
		}

		if (find)
		{
			Start      = int.Parse(parts[1], CultureInfo.InvariantCulture);
			End        = int.Parse(parts[2], CultureInfo.InvariantCulture);
			Derivation = parts[3];
		}
		else
		{
			Start      = 0;
			End        = length;
			Derivation = parts[1];
		}
	}
}

/// <summary>The compile farm: model grammars written out, generated in both renderings, compiled a batch at a time and unloaded.</summary>
static class C0Farm
{
	static readonly CSharpParseOptions Parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);

	public static long GenerateMs, CompileMs;

	/// <summary>The parsers of a batch of grammars. Dispose of the context when they have been asked.</summary>
	public static Real[] Build(IReadOnlyList<Grammar> grammars, bool find, out AssemblyLoadContext? context, bool engine = true, bool methods = true)
	{
		var reals = new Real[grammars.Count];
		var trees = new List<SyntaxTree>
		{
			CSharpSyntaxTree.ParseText(GramCompiler.EmitMarkerAttributes().Text, Parse, "zz-markers.cs", Encoding.UTF8),
			CSharpSyntaxTree.ParseText(SupportEmitter.EmbeddedAttribute, Parse, "zz-embedded.cs", Encoding.UTF8),
		};

		var watch = System.Diagnostics.Stopwatch.StartNew();
		var host  = C0Convert.HostText(find);
		var built = new Dictionary<string, List<SyntaxTree>>(StringComparer.Ordinal);

		for (var i = 0; i < grammars.Count; i++)
		{
			var real = reals[i] = new Real { Gram = C0Convert.ToGram(grammars[i], find) };
			var notes = new SortedSet<string>(StringComparer.Ordinal);

			foreach (var byEngine in new[] { false, true })
			{
				if (byEngine ? !engine : !methods)
					continue;

				var name    = string.Create(CultureInfo.InvariantCulture, $"G{i}{(byEngine ? "E" : "M")}");
				var options = new GramCompilerOptions
				{
					ClassName      = name,
					Direct         = !byEngine,
					SymbolResolver = PermissiveSymbolResolver.Instance,
					CSharpScanner  = RoslynCSharpScanner.Instance,
				};

				string? refused = null;
				var mine = new List<SyntaxTree>();

				try
				{
					var result = GramCompiler.Compile(real.Gram, options);
					var errors = result.Diagnostics.Where(static one => one.Severity == GramSeverity.Error).ToList();

					foreach (var diagnostic in result.Diagnostics)
					{
						if (diagnostic.Severity != GramSeverity.Error)
							notes.Add(diagnostic.Id);

						if (diagnostic.Id == "GRAM5021" && diagnostic.Message.Contains("is read as the left recursion it is", StringComparison.Ordinal))
							real.Rewritten = true;
					}

					if (errors.Count > 0)
					{
						refused = string.Join(",", errors.Select(static one => one.Id).Distinct()) + ": " + errors[0].Message;
					}
					else
					{
						var index = 0;

						var keep = Environment.GetEnvironmentVariable("C0_SOURCES");

						if (keep != null)
						{
							Directory.CreateDirectory(keep);
							File.WriteAllText(Path.Combine(keep, name + ".gram"), real.Gram);

							foreach (var source in result.Sources)
								File.WriteAllText(Path.Combine(keep, name + "-" + mine.Count + ".cs"), source.Text);
						}

						foreach (var source in result.Sources)
							mine.Add(CSharpSyntaxTree.ParseText(source.Text, Parse, string.Create(CultureInfo.InvariantCulture, $"{name}-{index++}.cs"), Encoding.UTF8));

						mine.Add(CSharpSyntaxTree.ParseText($"public partial class {name} {{ {host} }}", Parse, name + "-host.cs", Encoding.UTF8));
					}
				}
				catch (Exception thrown) when (thrown is not OutOfMemoryException)
				{
					refused = "GENERATOR THREW " + thrown.GetType().Name + ": " + thrown.Message;
				}

				if (byEngine)
					real.RefusedEngine = refused;
				else
					real.RefusedMethods = refused;

				if (refused == null)
					built[name] = mine;
			}

			real.Notes = string.Join(",", notes);
		}

		GenerateMs += watch.ElapsedMilliseconds;
		watch.Restart();
		context = null;

		// Compiled together; what the C# compiler refuses is taken out, said, and the rest compiled again.
		for (var attempt = 0; attempt < 4 && built.Count > 0; attempt++)
		{
			var all = new List<SyntaxTree>(trees);

			foreach (var mine in built.Values)
				all.AddRange(mine);

			var compilation = CSharpCompilation.Create(
				"DotGram.MemoProbe.Farm" + Guid.NewGuid().ToString("N"),
				all,
				Basic.Reference.Assemblies.Net100.References.All,
				new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, allowUnsafe: true, concurrentBuild: false));

			using var image = new MemoryStream();

			var emitted = compilation.Emit(image);

			if (!emitted.Success)
			{
				var bad = new Dictionary<string, string>(StringComparer.Ordinal);

				foreach (var diagnostic in emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error))
				{
					var path = diagnostic.Location.SourceTree?.FilePath ?? "";
					var name = path.Split('-')[0];

					if (built.ContainsKey(name) && !bad.ContainsKey(name))
						bad[name] = "CSHARP " + diagnostic.Id + ": " + diagnostic.GetMessage(CultureInfo.InvariantCulture);
				}

				if (bad.Count == 0)
					throw new InvalidOperationException("the farm's own text does not compile: " + string.Join("\n", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(5)));

				foreach (var (name, why) in bad)
				{
					var index = int.Parse(name.AsSpan(1, name.Length - 2), CultureInfo.InvariantCulture);

					if (name.EndsWith('E'))
						reals[index].RefusedEngine = why;
					else
						reals[index].RefusedMethods = why;

					built.Remove(name);
				}

				continue;
			}

			image.Position = 0;
			context = new AssemblyLoadContext("farm" + Guid.NewGuid().ToString("N"), isCollectible: true);

			var assembly = context.LoadFromStream(image);

			foreach (var name in built.Keys)
			{
				var index = int.Parse(name.AsSpan(1, name.Length - 2), CultureInfo.InvariantCulture);
				var type  = assembly.GetType(name) ?? throw new InvalidOperationException("no class " + name);
				var parse = Guarded(type.GetMethod("C0Parse")!.CreateDelegate<Func<string, string>>());
				var found = find ? Guarded(type.GetMethod("C0Find")!.CreateDelegate<Func<string, string>>()) : null;

				if (name.EndsWith('E'))
				{
					reals[index].ParseEngine = parse;
					reals[index].FindEngine  = found;
				}
				else
				{
					reals[index].ParseMethods = parse;
					reals[index].FindMethods  = found;
				}
			}

			break;
		}

		CompileMs += watch.ElapsedMilliseconds;

		return reals;
	}

	/// <summary>What the generator says of a grammar, as it is written out for it: every diagnostic, once.</summary>
	public static List<(string Id, string Severity, string Message)> Diagnostics(Grammar g, bool engine)
	{
		var options = new GramCompilerOptions
		{
			ClassName      = "Told",
			Direct         = !engine,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		};

		var result = GramCompiler.Compile(C0Convert.ToGram(g, find: false), options);
		var told   = new List<(string, string, string)>();

		foreach (var diagnostic in result.Diagnostics)
			if (!told.Any(one => one.Item1 == diagnostic.Id && one.Item3 == diagnostic.Message))
				told.Add((diagnostic.Id, diagnostic.Severity.ToString(), diagnostic.Message));

		return told;
	}

	/// <summary>A parser that throws answers with what it threw: that is an answer to compare, not the farm's failure.</summary>
	static Func<string, string> Guarded(Func<string, string> ask)
	{
		return input =>
		{
			try
			{
				return ask(input);
			}
			catch (Exception thrown) when (thrown is not OutOfMemoryException)
			{
				return "threw|" + thrown.GetType().Name + ": " + thrown.Message;
			}
		};
	}
}
