using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A grammar compiled for one machine and read through every form it publishes: what each form answered, and which machine
/// the compilation's plan says read it.
/// </summary>
/// <remarks>
/// <para>
/// The machine asked for is a compilation's switches: methods (<c>Direct</c>, no flat lowering), the engine (neither) and
/// the flat machine (both, as a build compiles it), with the prefix and word tables on or off. Which machine read a form is
/// not assumed from the switches: the plan says it, by the machine whose publications hold the publication — the string
/// form's own, a buffer's (<c>Buf</c>), bytes' (<c>BufBytes</c>) — and a cell read by another machine than the one asked
/// for is not counted for it.
/// </para>
/// </remarks>
static class RefusalParityMatrix
{
	public const string Methods = "methods";
	public const string Engine  = "engine";
	public const string Flat    = "flat";

	public static readonly string[] Machines = [Methods, Engine, Flat];

	/// <summary>One compilation: the machine asked for, the switches, the image, and each host's plan by the host's full name.</summary>
	public sealed record Build(string Machine, bool PrefixTables, bool WordTables, byte[] Image, IReadOnlyDictionary<string, IReadOnlyList<MachinePlan>> Plans)
	{
		/// <summary>The graph each host's grammar compiled from, by the host's full name: what its machines read.</summary>
		public IReadOnlyDictionary<string, RecognitionGraph> Graphs { get; init; } = new Dictionary<string, RecognitionGraph>();

		/// <summary>
		/// The hosts whose grammar was asked to be read as tokens: what their machines say names kinds, not characters. A grammar
		/// that cannot be cut in two is read over characters all the same, and is here too: it is only not held to the model.
		/// </summary>
		public IReadOnlySet<string> OverKinds { get; init; } = new HashSet<string>();

		public string Label => LabelOf(Machine, PrefixTables, WordTables);
	}

	/// <summary>What a report calls a build: the machine, and the tables it was compiled without.</summary>
	public static string LabelOf(string machine, bool prefixTables, bool wordTables)
	{
		return $"{machine}{(prefixTables ? "" : " -prefix")}{(wordTables ? "" : " -words")}";
	}

	/// <summary>What one form answered: whether it read, how it refused, and the machine the plan says read it.</summary>
	public sealed record Cell(string Read, string Form, string Ran, bool Success, string Outcome, long Position, string? Error, string? Value);

	public static GramCompilerOptions Options(string machine, bool prefixTables = true, bool wordTables = true, bool buffered = true)
	{
		return new GramCompilerOptions
		{
			ClassName      = "Grammar",
			Direct         = machine != Engine,
			Flat           = machine == Flat,
			PrefixTables   = prefixTables,
			WordTables     = wordTables,
			BufferedInput  = buffered,
			BufferedBytes  = buffered,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		};
	}

	/// <summary>The grammar compiled for a machine; null where the compiler refuses it, or the buffered forms where it cannot read them.</summary>
	public static Build? Compile(string grammar, string machine, bool prefixTables = true, bool wordTables = true)
	{
		var result = GramCompiler.Compile(grammar, Options(machine, prefixTables, wordTables));

		// A grammar whose buffered forms cannot be had is read through the string alone.
		if (result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error && one.Id == GramCompiler.BufferedUnsupported))
			result = GramCompiler.Compile(grammar, Options(machine, prefixTables, wordTables, buffered: false));

		if (result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error) || result.Sources.Count == 0 || result.Plan is null)
			return null;

		var image = EmittedCode.Image(result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		return new Build(machine, prefixTables, wordTables, image, new Dictionary<string, IReadOnlyList<MachinePlan>> { ["Grammar"] = result.Plan.Machines })
		{
			Graphs = new Dictionary<string, RecognitionGraph> { ["Grammar"] = result.Graph! },
		};
	}

	/// <summary>
	/// A package of the repository compiled whole through the generator, as its build compiles it — its grammar files
	/// beside its sources — with the switches of a machine set on every grammar it holds; the plan each host's grammar
	/// compiled to is kept by the host's name. Where <paramref name="overCharacters"/> is set, a grammar its host asks to be
	/// read as tokens is compiled over characters instead.
	/// </summary>
	public static Build Package(string directory, string machine, bool prefixTables = true, bool wordTables = true, bool overCharacters = false)
	{
		// The newest language the compiler here has: a package's build reads its sources with the newest its SDK has, which
		// may be newer than what this compiler calls latest.
		var parse   = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var removed = Removed(directory);
		var sources = Directory.EnumerateFiles(Path.Combine(SourceRoot.Directory, directory), "*.cs", SearchOption.AllDirectories)
			.Where(one => !one.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
				!one.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
				!removed.Contains(Path.GetFullPath(one)))
			.Order(StringComparer.Ordinal)
			.ToArray();
		var trees   = sources
			.Select(source => CSharpSyntaxTree.ParseText(File.ReadAllText(source), parse, source, cancellationToken: TestContext.Current.CancellationToken))
			.Append(CSharpSyntaxTree.ParseText(Usings, parse, "Usings.cs", cancellationToken: TestContext.Current.CancellationToken))
			.ToList();

		// What the package's build adds from the repository's one source of each (Directory.Build.targets): the walk of deep
		// trees where the package walks deep, and the bound on what a refusal quotes where its own refusals quote the input.
		var project = File.ReadAllText(Directory.EnumerateFiles(Path.Combine(SourceRoot.Directory, directory), "*.csproj").Single());

		foreach (var (property, shared) in new[]
		{
			("<DotGramWalksDeep>true</DotGramWalksDeep>",     Path.Combine(SourceRoot.Directory, "src", "Shared", "WalkStack.cs")),
			("<DotGramQuotesInput>true</DotGramQuotesInput>", Path.Combine(SourceRoot.Directory, "src", "DotGram", "Grammar", "RefusalText.cs")),
		})
		{
			if (project.Contains(property, StringComparison.Ordinal))
				trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(shared), parse, shared, cancellationToken: TestContext.Current.CancellationToken));
		}

		var files   = Directory.EnumerateFiles(Path.Combine(SourceRoot.Directory, directory), "*.gram", SearchOption.AllDirectories)
			.Order(StringComparer.Ordinal)
			.Select(static path => (AdditionalText)new GrammarFile(path))
			.ToArray();
		var name    = Path.GetFileName(directory);
		var plans   = new Dictionary<string, IReadOnlyList<MachinePlan>>(StringComparer.Ordinal);
		var graphs  = new Dictionary<string, RecognitionGraph>(StringComparer.Ordinal);
		var kinds   = new HashSet<string>(StringComparer.Ordinal);

		var compilation = CSharpCompilation.Create(
			$"{name}.Parity.{machine}{(prefixTables ? "" : ".NoPrefix")}{(wordTables ? "" : ".NoWords")}",
			trees,
			References(name),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));

		var probe = new GramGenerator.Probe(
			options =>
			{
				options.Direct       = machine != Engine;
				options.Flat         = machine == Flat;
				options.PrefixTables = prefixTables;
				options.WordTables   = wordTables;

				if (overCharacters)
					options.Lexical = false;
			},
			(options, compiled) =>
			{
				var host = string.IsNullOrEmpty(options.Namespace) ? options.ClassName : $"{options.Namespace}.{options.ClassName}";

				lock (plans)
				{
					if (compiled.Plan is { } plan)
						plans[host] = plan.Machines;

					if (compiled.Graph is { } graph)
						graphs[host] = graph;

					if (options.Lexical)
						kinds.Add(host);
				}
			});

		var before = GramGenerator.Probing.Value;

		GramGenerator.Probing.Value = probe;

		try
		{
			CSharpGeneratorDriver
				.Create([new GramGenerator().AsSourceGenerator()], additionalTexts: files, parseOptions: parse)
				.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generated, TestContext.Current.CancellationToken);

			Assert.DoesNotContain(generated, static one => one.Severity == DiagnosticSeverity.Error);

			using var stream = new MemoryStream();

			var emitted = output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

			Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(10)));

			return new Build(machine, prefixTables, wordTables, stream.ToArray(), plans) { Graphs = graphs, OverKinds = kinds };
		}
		finally
		{
			GramGenerator.Probing.Value = before;
		}
	}

	/// <summary>The sources a package's project file takes out of its compilation (<c>Compile Remove</c>), by full path.</summary>
	static HashSet<string> Removed(string directory)
	{
		var root    = Path.Combine(SourceRoot.Directory, directory);
		var project = Directory.EnumerateFiles(root, "*.csproj").Single();

		return
		[
			.. System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(project), "<Compile\\s+Remove=\"([^\"]+)\"")
				.Select(match => Path.GetFullPath(Path.Combine(root, match.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar)))),
		];
	}

	/// <summary>A grammar file of a package, as its build hands it to the generator.</summary>
	sealed class GrammarFile(string path) : AdditionalText
	{
		public override string Path { get; } = path;

		public override Microsoft.CodeAnalysis.Text.SourceText GetText(System.Threading.CancellationToken cancellationToken = default)
		{
			return Microsoft.CodeAnalysis.Text.SourceText.From(File.ReadAllText(Path));
		}
	}

	/// <summary>What a project of the repository has without writing it (ImplicitUsings).</summary>
	const string Usings = """
		global using System;
		global using System.Collections.Generic;
		global using System.IO;
		global using System.Linq;
		global using System.Net.Http;
		global using System.Threading;
		global using System.Threading.Tasks;
		""";

	/// <summary>
	/// The framework the test runs on, whole, and the assemblies the test runs with, those it references loaded first, but
	/// the package's own.
	/// </summary>
	static ImmutableArray<MetadataReference> References(string package)
	{
		foreach (var referenced in typeof(RefusalParityMatrix).Assembly.GetReferencedAssemblies())
			Assembly.Load(referenced);

		var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
		var paths     = Directory.EnumerateFiles(framework, "*.dll")
			.Concat(AppDomain.CurrentDomain
				.GetAssemblies()
				.Where(static assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
				.Select(static assembly => assembly.Location))
			.Where(path => Path.GetFileNameWithoutExtension(path) is var name && name != package && name != "DotGram.Examples" && IsManaged(path))
			.Distinct(StringComparer.Ordinal);

		return [.. paths.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))];
	}

	/// <summary>Whether a file of the framework's directory is an assembly the compiler can reference, not a native library.</summary>
	static bool IsManaged(string path)
	{
		try
		{
			System.Reflection.AssemblyName.GetAssemblyName(path);

			return true;
		}
		catch (BadImageFormatException)
		{
			return false;
		}
	}

	/// <summary>Which machine read a publication over a form, by the plan: methods, the engine, or the flat machine.</summary>
	public static string Ran(IReadOnlyList<MachinePlan> plan, string method, string form)
	{
		var buffer = form switch
		{
			"TextReader"                         => "Buf",
			"Stream" or "Byte[]" or "ReadOnlyMemory`1" => "BufBytes",
			_                                    => "",
		};

		foreach (var machine in plan)
		{
			if (machine.PositionalOnly || !machine.Publications.Any(one => one.MethodName == method))
				continue;

			var kind = machine.Name.Contains("BufBytes", StringComparison.Ordinal) ? "BufBytes" :
				machine.Name.Contains("Buf", StringComparison.Ordinal) ? "Buf" : "";

			if (kind != buffer)
				continue;

			return machine.Strategy switch
			{
				ReadingStrategy.Flat   => Flat,
				ReadingStrategy.Reader => Methods,
				_                      => Engine,
			};
		}

		return "unknown";
	}

	/// <summary>
	/// Every form the host publishes over a carrier of the input with nothing else it must be told, read with each buffer
	/// size where it takes one; null sizes leave the default.
	/// </summary>
	public static IEnumerable<Cell> Ask(Assembly assembly, Build build, string input, IReadOnlyList<int?> bufferSizes)
	{
		return Ask(assembly.GetType("Grammar")!, build.Plans["Grammar"], input, bufferSizes, null);
	}

	/// <summary>
	/// Every form of a host over a carrier of the input with nothing else it must be told — a string, a reader, a stream,
	/// bytes, memory; a list of texts is not asked, being segments only to a grammar that names <c>eos</c>, which the model
	/// does not read, and a host's own overload (the lines of one field) elsewhere — of one publication, where
	/// <paramref name="publication"/> names it — read with each buffer size where it takes one; null sizes leave the
	/// default.
	/// </summary>
	/// <remarks>
	/// A publication named is looked for among the host's internal methods too, as a package's own callers reach it. Where
	/// <paramref name="context"/> is given, a form that takes the grammar's context after the text is asked as well, each
	/// call with a context of its own.
	/// </remarks>
	public static IEnumerable<Cell> Ask(
		Type host, IReadOnlyList<MachinePlan> plan, string input, IReadOnlyList<int?> bufferSizes, string? publication, Func<object>? context = null)
	{
		var flags = publication is null ? BindingFlags.Public | BindingFlags.Static : BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

		foreach (var method in host.GetMethods(flags).OrderBy(static one => one.ToString(), StringComparer.Ordinal))
		{
			var parameters = method.GetParameters();
			var told       = context is not null && parameters.Length > 1 && !parameters[1].IsOptional &&
				parameters[1].ParameterType.IsInstanceOfType(context());

			if (parameters.Length == 0 || parameters.Skip(told ? 2 : 1).Any(static one => !one.IsOptional))
				continue;

			var over = parameters[0].ParameterType;

			if (over != typeof(string) && over != typeof(TextReader) && over != typeof(Stream) && over != typeof(byte[]) &&
				over != typeof(ReadOnlyMemory<byte>))
				continue;

			var read    = method.Name.StartsWith("Try", StringComparison.Ordinal) ? method.Name[3..] : method.Name;

			if (publication is not null && read != publication)
				continue;

			var sized   = Array.FindIndex(parameters, static one => one.Name == "initialBufferSize");
			var ran     = Ran(plan, read, over.Name);

			foreach (var size in sized < 0 ? [null] : bufferSizes)
			{
				var arguments = new object?[parameters.Length];

				// Each carrier boxed as itself: a conditional of the five would type them all as one.
				object carrier = over == typeof(string) ? input :
					over == typeof(TextReader) ? new StringReader(input) :
					over == typeof(Stream) ? new MemoryStream(Encoding.UTF8.GetBytes(input)) :
					over == typeof(byte[]) ? (object)Encoding.UTF8.GetBytes(input) :
					(object)new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(input));

				arguments[0] = carrier;

				for (var i = 1; i < arguments.Length; i++)
					arguments[i] = i == sized && size is not null ? size : Type.Missing;

				if (told)
					arguments[1] = context!();

				var form = $"{method.Name}({over.Name}{(size is null ? "" : $", {size}")})";

				yield return Answered(read, form, ran, method, arguments);
			}
		}
	}

	static Cell Answered(string read, string form, string ran, MethodInfo method, object?[] arguments)
	{
		try
		{
			var result = method.Invoke(null, arguments);

			if (result is not null && result.GetType() is var type && type.Name.StartsWith("Match", StringComparison.Ordinal) &&
				type.GetProperty("IsSuccess") is not null)
			{
				var success  = (bool)type.GetProperty("IsSuccess")!.GetValue(result)!;
				var outcome  = type.GetProperty("Outcome")!.GetValue(result)!.ToString()!;
				var position = Convert.ToInt64(type.GetProperty("Position")!.GetValue(result), System.Globalization.CultureInfo.InvariantCulture);

				return success
					? new Cell(read, form, ran, true, outcome, position, null, Values(type.GetProperty("Value")?.GetValue(result)))
					: new Cell(read, form, ran, false, outcome, position, (string?)type.GetProperty("Error")!.GetValue(result), null);
			}

			// A form that hands the value back, or yields it as it reads, tells no place: the outcome is the value's.
			return new Cell(read, form, ran, true, "value", -1, null, Values(result));
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is FormatException format)
		{
			return Thrown(read, form, ran, format.Message);
		}
		catch (FormatException format)
		{
			// A yielding form throws as it is read, not as it is called.
			return Thrown(read, form, ran, format.Message);
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is { } escaped)
		{
			// What a construction of a grammar that lets them throw threw past the reading: held to be one everywhere too.
			return new Cell(read, form, ran, false, "escaped", -1, $"{escaped.GetType().Name}: {escaped.Message}", null);
		}
	}

	/// <summary>A message a form throws: the sentence, and the place after its last <c>at</c>; the outcome is not told.</summary>
	static Cell Thrown(string read, string form, string ran, string message)
	{
		var at       = message.LastIndexOf(" at ", StringComparison.Ordinal);
		var position = at > 0 && long.TryParse(message[(at + 4)..^1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var place) ? place : -1;

		return new Cell(read, form, ran, false, "thrown", position, at > 0 ? message[..at] + "." : message, null);
	}

	/// <summary>A value as the forms are held to it: a sequence item by item, and bytes as the text they hold.</summary>
	static string Values(object? value)
	{
		if (value is byte[] bytes)
			return Encoding.UTF8.GetString(bytes);

		if (value is ReadOnlyMemory<byte> memory)
			return Encoding.UTF8.GetString(memory.Span);

		if (value is IEnumerable sequence and not string)
			return "[" + string.Join("|", sequence.Cast<object?>().Select(Values)) + "]";

		return value?.ToString() ?? "null";
	}
}
