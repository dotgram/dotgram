using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Parsing;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Whether one refused input gets the same message whether the structured reader reads it or the engine does.
/// The census of refusal places (<see cref="RefusalStrategyCensusTests"/>) compares what each place of a grammar can say,
/// and places only one side records cannot tell whether messages differ; this runs the two builds of every
/// grammar over the same inputs and compares what they answer: the verdict, the position, the arrays the message
/// is rendered from, and the message. A measurement, not a rule: nothing asserts how many inputs differ.
/// </summary>
/// <remarks>
/// <para>
/// Each grammar is compiled twice with <c>SettleRunTails = false</c>, as it is built (<c>Direct = true</c>) and with
/// the engine where the reader would be (<c>Direct = false</c>). A grammar whose actions need members of its host
/// does not compile on its own and is counted as skipped. The inputs are every string up to length 4 over the
/// grammar's own first characters (at most five, the most often written) and one character no rule begins with,
/// capped, and every accepted sample found in the source files that write the grammar (string literals one build
/// accepts), each cut at every position and with each single character deleted, capped. Inputs both builds accept
/// are dropped.
/// </para>
/// <para>
/// With <c>CENSUS_REPORT</c> set to a directory, the inputs and the totals are written there as
/// <c>strategy-messages.tsv</c> and <c>strategy-messages-summary.tsv</c>, with a progress line a batch in
/// <c>strategy-messages-progress.log</c>; otherwise the totals are told. The grammars are compiled in batches, each
/// built parser is read on a thread of its own that has ended before its load context is unloaded (the generated
/// parsers keep thread-static buffers), and every batch is unloaded.
/// </para>
/// </remarks>
public sealed class RefusalStrategyMessageTests
{
	/// <summary>The most inputs a grammar is run over: the generated ones, then the cut samples.</summary>
	const int InputCap = 2000;

	/// <summary>Of them, the most that the strings over the alphabet may take.</summary>
	const int GeneratedCap = 1500;

	/// <summary>Accepted samples a grammar is run over, the cuts of each at most <see cref="VariantsPerSample"/>.</summary>
	const int SamplesPerGrammar = 8;

	const int VariantsPerSample = 60;

	/// <summary>A sample is no longer than this: a refusal of a longer one can cost more than a run is worth.</summary>
	const int SampleLength = 40;

	/// <summary>The longest alphabet of a grammar's own first characters.</summary>
	const int AlphabetCap = 5;

	const int BatchSize = 16;

	/// <summary>The entries a grammar is run through, by name.</summary>
	const int EntriesPerGrammar = 3;

	/// <summary>The rows of one grammar and one class kept in the file: the counts are of all.</summary>
	const int RowsPerClass = 40;

	static readonly TimeSpan GrammarBudget = TimeSpan.FromSeconds(150);

	sealed class Context : AssemblyLoadContext
	{
		public Context() : base("refusal-messages", isCollectible: true)
		{
		}
	}

	/// <summary>One grammar built one way and loaded.</summary>
	sealed class Build
	{
		public required Context Context;
		public required ReadingPlan Plan;
		public required HashSet<string> Rules;

		/// <summary>The entries that read a string, by method name.</summary>
		public required SortedDictionary<string, MethodInfo> Entries;
	}

	sealed record Said(bool Ok, string Outcome, long Position, string Message, string[][] Arrays);

	sealed record Row(string Grammar, string Entry, string Input, string Reader, string Engine, string Class, bool Message, string ReaderArrays, string EngineArrays);

	sealed class Result
	{
		public string Name = "";
		public int Tried;
		public int Refused;
		public int Differ;
		public int ArraysOnly;

		/// <summary>Of those that differ, the ones on an entry the build as it is reads by the engine or the flat machine.</summary>
		public int DifferOnEngine;
		public readonly SortedDictionary<string, int> Classes = new(StringComparer.Ordinal);
		public readonly List<Row> Rows = [];
		public string Machines = "";
		public bool TimedOut;
	}

	[Fact]
	public void Whether_the_reader_and_the_engine_say_the_same_of_a_refused_input()
	{
		var watch   = Stopwatch.StartNew();
		var root    = SourceRoot.Directory;
		var corpus  = Named(ExponentialRepetitionTests.Grammars(root).Where(static grammar => grammar.Modes.Contains(false)));
		var files   = Files(root);
		var results = new List<Result>();
		var skipped = new List<string>();
		var report  = Environment.GetEnvironmentVariable("CENSUS_REPORT") is { Length: > 0 } directory ? directory : null;

		if (report is not null)
			Directory.CreateDirectory(report);

		for (var from = 0; from < corpus.Count; from += BatchSize)
		{
			var batch    = corpus.Skip(from).Take(BatchSize).ToList();
			var contexts = new List<Context>();
			var built    = new (Build? AsBuilt, Build? Engine, string Why)[batch.Count];

			System.Threading.Tasks.Parallel.For(
				0,
				batch.Count,
				new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 3 },
				at =>
				{
					var asBuilt = MakeBuild(batch[at].Item, FileOf(batch[at].Name), files, true, out var why);
					var engine  = asBuilt is null ? null : MakeBuild(batch[at].Item, FileOf(batch[at].Name), files, false, out why);

					built[at] = (asBuilt, engine, why);
				});

			for (var at = 0; at < batch.Count; at++)
			{
				var (asBuilt, engine, why) = built[at];
				var name = batch[at].Name;

				if (asBuilt is not null)
					contexts.Add(asBuilt.Context);

				if (engine is not null)
					contexts.Add(engine.Context);

				if (asBuilt is null || engine is null)
				{
					skipped.Add($"{name}: {why}");

					continue;
				}

				var result = Run(name, batch[at].Item, asBuilt, engine, files);

				if (result.TimedOut)
				{
					skipped.Add($"{name}: timed out");

					// Its thread may still be reading: its context stays loaded.
					contexts.Remove(asBuilt.Context);
					contexts.Remove(engine.Context);

					continue;
				}

				if (result.Tried == 0)
				{
					skipped.Add($"{name}: no entry reads a string");

					continue;
				}

				results.Add(result);
			}

			built = null!;

			foreach (var context in contexts)
				context.Unload();

			contexts.Clear();
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();

			if (report is not null)
				File.AppendAllText(
					Path.Combine(report, "strategy-messages-progress.log"),
					$"{DateTime.Now:HH:mm:ss} {Math.Min(from + BatchSize, corpus.Count)}/{corpus.Count} grammars, {results.Count} run, {skipped.Count} skipped, {results.Sum(static one => one.Refused)} refused inputs, peak {Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)} MB\n");
		}

		var ordered = results.OrderBy(static one => one.Name, StringComparer.Ordinal).ToList();
		var classes = new[] { "verdict", "position", "name", "merge", "order", "other" };
		var summary = new StringBuilder("grammar\tships\tpublications as built\ttried\trefused inputs\tdiffer\tarrays only\tdiffer on entries the build as it is reads by the engine or flat\t" + string.Join("\t", classes) + "\n");

		foreach (var one in ordered)
		{
			summary.Append(one.Name).Append('\t').Append(Ships(one.Name, files)).Append('\t').Append(one.Machines).Append('\t')
				.Append(one.Tried).Append('\t').Append(one.Refused).Append('\t').Append(one.Differ).Append('\t').Append(one.ArraysOnly).Append('\t').Append(one.DifferOnEngine);

			foreach (var kind in classes)
				summary.Append('\t').Append(one.Classes.GetValueOrDefault(kind));

			summary.Append('\n');
		}

		summary.Append($"TOTAL ({ordered.Count} grammars, {skipped.Count} skipped)\t\t\t{ordered.Sum(static one => one.Tried)}\t{ordered.Sum(static one => one.Refused)}\t{ordered.Sum(static one => one.Differ)}\t{ordered.Sum(static one => one.ArraysOnly)}\t{ordered.Sum(static one => one.DifferOnEngine)}");

		foreach (var kind in classes)
			summary.Append('\t').Append(ordered.Sum(one => one.Classes.GetValueOrDefault(kind)));

		summary.Append($"\npeak working set {Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)} MB, {watch.Elapsed}\n");

		var rows = new StringBuilder("grammar\tinput\treader message\tengine message\tclass\tentry\tmessage differs\treader arrays\tengine arrays\n");

		foreach (var row in ordered.SelectMany(static one => one.Rows))
			rows.Append(row.Grammar).Append('\t').Append(Escape(row.Input)).Append('\t').Append(Escape(row.Reader)).Append('\t').Append(Escape(row.Engine)).Append('\t')
				.Append(row.Class).Append('\t').Append(row.Entry).Append('\t').Append(row.Message ? "yes" : "no").Append('\t').Append(row.ReaderArrays).Append('\t').Append(row.EngineArrays).Append('\n');

		if (report is not null)
		{
			File.WriteAllText(Path.Combine(report, "strategy-messages.tsv"), rows.ToString(), new UTF8Encoding(false));
			File.WriteAllText(Path.Combine(report, "strategy-messages-summary.tsv"), summary.ToString(), new UTF8Encoding(false));
			File.WriteAllText(Path.Combine(report, "strategy-messages-skipped.txt"), string.Concat(skipped.Order(StringComparer.Ordinal).Select(static one => one + "\n")), new UTF8Encoding(false));
		}
		else
			TestContext.Current.SendDiagnosticMessage(summary.ToString());

		Assert.True(ordered.Count > 0, $"no grammar was run, {skipped.Count} skipped");
	}

	/// <summary>The corpus with a name each: grammars of one file name, found in several places, are told apart.</summary>
	static List<(ExponentialRepetitionTests.CorpusGrammar Item, string Name)> Named(IEnumerable<ExponentialRepetitionTests.CorpusGrammar> grammars)
	{
		var seen   = new Dictionary<string, int>(StringComparer.Ordinal);
		var result = new List<(ExponentialRepetitionTests.CorpusGrammar, string)>();

		foreach (var grammar in grammars)
		{
			seen.TryGetValue(grammar.Name, out var count);

			seen[grammar.Name] = count + 1;

			result.Add((grammar, count == 0 ? grammar.Name : $"{grammar.Name}#{count + 1}"));
		}

		return result;
	}

	/// <summary>Every <c>.cs</c> and <c>.gram</c> file of the repository by its name, with the place it stands in.</summary>
	static Dictionary<string, List<string>> Files(string root)
	{
		var files = new Dictionary<string, List<string>>(StringComparer.Ordinal);
		var sep   = Path.DirectorySeparatorChar;

		foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
		{
			if (!path.EndsWith(".cs", StringComparison.Ordinal) && !path.EndsWith(".gram", StringComparison.Ordinal))
				continue;

			var below = path.Substring(root.Length);

			if (below.Contains($"{sep}obj{sep}", StringComparison.Ordinal) || below.Contains($"{sep}bin{sep}", StringComparison.Ordinal) ||
				below.Contains($"{sep}.work{sep}", StringComparison.Ordinal) || below.Contains($"{sep}.build{sep}", StringComparison.Ordinal))
				continue;

			var name = Path.GetFileName(path);

			if (!files.TryGetValue(name, out var paths))
				files[name] = paths = [];

			paths.Add(path);
		}

		return files;
	}

	/// <summary>The file a corpus name stands for: the name itself, or the file before the line it was written at.</summary>
	static string FileOf(string name)
	{
		var hash = name.IndexOf('#');

		if (hash > 0 && !name.Contains(':', StringComparison.Ordinal))
			name = name.Substring(0, hash);

		var colon = name.IndexOf(':');

		return colon > 0 ? name.Substring(0, colon) : name;
	}

	/// <summary>What ships a grammar's file: the examples, the web, the SQL, FIX and expression-language packages; "no" otherwise.</summary>
	static string Ships(string name, Dictionary<string, List<string>> files)
	{
		if (!files.TryGetValue(FileOf(name), out var paths))
			return "?";

		var labels = new SortedSet<string>(StringComparer.Ordinal);
		var sep    = Path.DirectorySeparatorChar;

		foreach (var path in paths)
		{
			if (path.Contains($"{sep}examples{sep}", StringComparison.Ordinal))
				labels.Add("examples");
			else if (path.Contains($"{sep}src{sep}DotGram.Web{sep}", StringComparison.Ordinal))
				labels.Add("web");
			else if (path.Contains($"{sep}src{sep}DotGram.Sql", StringComparison.Ordinal))
				labels.Add("sql");
			else if (path.Contains($"{sep}src{sep}DotGram.Finance{sep}", StringComparison.Ordinal))
				labels.Add("fix");
			else if (path.Contains($"{sep}src{sep}DotGram.ExpressionLanguage{sep}", StringComparison.Ordinal))
				labels.Add("el");
		}

		return labels.Count == 0 ? "no" : string.Join("+", labels);
	}

	/// <summary>
	/// A grammar compiled one way, its C# compiled and loaded into a context of its own; null, and why, where it is not
	/// a grammar that stands alone.
	/// </summary>
	static Build? MakeBuild(ExponentialRepetitionTests.CorpusGrammar grammar, string file, Dictionary<string, List<string>> files, bool direct, out string why)
	{
		var build = Make(grammar, "Grammar", [], direct, out why);

		// A host that names its own class in code it writes into the rules (a member it is partial with) is built under that name.
		var stem = Path.GetFileNameWithoutExtension(file);

		if (build is null && why.StartsWith("its C#", StringComparison.Ordinal) && stem.Length > 0 && SyntaxFacts.IsValidIdentifier(stem) && stem != "Grammar")
			build = Make(grammar, stem, Hosts(stem, files), direct, out why);

		return build;
	}

	/// <summary>
	/// The files that write the class a grammar is partial with, its own file among them: what the rules call
	/// (<c>Rfc3339.Number</c>) is written there, and the class is declared by them.
	/// </summary>
	static List<string> Hosts(string stem, Dictionary<string, List<string>> files)
	{
		var found = new List<string>();

		if (!files.TryGetValue(stem + ".cs", out var own))
			return found;

		foreach (var directory in own.Select(static one => Path.GetDirectoryName(one)!).Distinct(StringComparer.Ordinal))
			foreach (var path in Directory.EnumerateFiles(directory, "*.cs"))
			{
				var text = File.ReadAllText(path);

				if (text.Contains("class " + stem, StringComparison.Ordinal))
					found.Add(text);
			}

		return found;
	}

	static Build? Make(ExponentialRepetitionTests.CorpusGrammar grammar, string className, List<string> hosts, bool direct, out string why)
	{
		why = "";

		try
		{
			var options = new GramCompilerOptions
			{
				ClassName      = className,
				CSharpScanner  = RoslynCSharpScanner.Instance,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				Direct         = direct,
				SettleRunTails = false,
			};
			var text    = grammar.Text;

			if (grammar.Included.Count > 0)
			{
				var (joined, map) = GrammarSplice.Join(
					new GrammarSplice.Part(text, null, null),
					[.. grammar.Included.Select(static one => new GrammarSplice.Part(one.Text, one.Name, null))]);

				options.Own  = text.Length;
				options.Cuts = GrammarSplice.Cuts(joined, map.Segments.Skip(1).Select(static one => (one.Start, one.Length)));
				text         = joined;
			}

			var result = GramCompiler.Compile(text, options);

			if (result.HasErrors || result.Graph is not { } graph || result.Plan is not { } plan || !result.Printed || result.Sources.Count == 0)
			{
				why = "does not compile as a grammar: " + string.Join(" / ", result.Diagnostics.Where(static one => one.Severity == GramSeverity.Error).Take(2).Select(static one => one.Id)) + (result.Printed ? "" : " (not printed)");

				return null;
			}

			var parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
			var trees = new List<SyntaxTree>
			{
				CSharpSyntaxTree.ParseText(hosts.Count > 0 ? "" : $"public partial class {className} {{ }}", parse),
				CSharpSyntaxTree.ParseText(GramCompiler.EmitMarkerAttributes().Text, parse),
				CSharpSyntaxTree.ParseText(SupportEmitter.EmbeddedAttribute, parse),
			};

			trees.AddRange(result.Sources.Select(one => CSharpSyntaxTree.ParseText(one.Text, parse)));
			trees.AddRange(hosts.Select(one => CSharpSyntaxTree.ParseText(one, parse)));

			var compilation = CSharpCompilation.Create("DotGram.Tests.RefusalMessages", trees, EmittedCode.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

			using var stream = new MemoryStream();

			var emitted = compilation.Emit(stream);

			if (!emitted.Success)
			{
				why = "its C# does not compile: " + string.Join(" / ", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(2).Select(static one => one.Id + " " + one.GetMessage()));

				return null;
			}

			stream.Position = 0;

			var context  = new Context();
			var assembly = context.LoadFromStream(stream);
			var type     = assembly.GetType(className);
			var entries  = new SortedDictionary<string, MethodInfo>(StringComparer.Ordinal);

			foreach (var machine in plan.Machines)
				foreach (var publication in machine.Publications)
					if (publication.Kind == PublishKind.Parse && type?.GetMethod("Try" + publication.MethodName, [typeof(string)]) is { } method)
						entries["Try" + publication.MethodName] = method;

			var rules = new HashSet<string>(StringComparer.Ordinal);

			foreach (var rule in graph.Rules)
			{
				rules.Add(rule.Name);
				rules.Add(rule.Namespace.Name is { Length: > 0 } space ? space + "." + rule.Name : rule.Name);
			}

			return new Build { Context = context, Plan = plan, Rules = rules, Entries = entries };
		}
		catch (Exception error)
		{
			why = "threw " + error.GetType().Name;

			return null;
		}
	}

	/// <summary>Runs both builds of a grammar over its inputs on a thread of its own, within a time.</summary>
	static Result Run(string name, ExponentialRepetitionTests.CorpusGrammar grammar, Build asBuilt, Build engine, Dictionary<string, List<string>> files)
	{
		var result = new Result { Name = name };
		var thread = new System.Threading.Thread(() => Read(result, grammar, asBuilt, engine, files), 16 * 1024 * 1024) { IsBackground = true };

		thread.Start();

		if (!thread.Join(GrammarBudget))
			result.TimedOut = true;

		return result;
	}

	static void Read(Result result, ExponentialRepetitionTests.CorpusGrammar grammar, Build asBuilt, Build engine, Dictionary<string, List<string>> files)
	{
		var entries = asBuilt.Entries.Keys.Where(engine.Entries.ContainsKey).Take(EntriesPerGrammar).ToList();

		result.Machines = string.Join(
			" ",
			asBuilt.Plan.Machines.SelectMany(static machine => machine.Publications.Where(static one => one.Kind == PublishKind.Parse).Select(one => $"{one.MethodName}:{machine.Strategy}")));

		if (entries.Count == 0)
			return;

		var readers = new Dictionary<MethodInfo, MatchReader>();

		MatchReader ReaderOf(MethodInfo method)
		{
			if (!readers.TryGetValue(method, out var reader))
				readers[method] = reader = new MatchReader(method.ReturnType);

			return reader;
		}

		var engineEntries = asBuilt.Plan.Machines
			.Where(static machine => machine.Strategy != ReadingStrategy.Reader)
			.SelectMany(static machine => machine.Publications)
			.Select(static one => "Try" + one.MethodName)
			.ToHashSet(StringComparer.Ordinal);
		var inputs        = new List<string>();
		var seen          = new HashSet<string>(StringComparer.Ordinal);

		foreach (var input in Strings(Alphabet(grammar), 4).Take(GeneratedCap))
			if (seen.Add(input))
				inputs.Add(input);

		foreach (var sample in Samples(result.Name, grammar, asBuilt, entries, files, ReaderOf))
			foreach (var input in Variants(sample))
				if (inputs.Count < InputCap && seen.Add(input))
					inputs.Add(input);

		foreach (var input in inputs)
		{
			foreach (var entry in entries)
			{
				var reader = Ask(asBuilt.Entries[entry], ReaderOf(asBuilt.Entries[entry]), input);
				var other  = Ask(engine.Entries[entry], ReaderOf(engine.Entries[entry]), input);

				result.Tried++;

				if (reader.Ok && other.Ok)
					continue;

				result.Refused++;

				var (kind, message) = Compare(reader, other, asBuilt.Rules);

				if (kind.Length == 0)
					continue;

				if (message)
				{
					result.Differ++;

					if (engineEntries.Contains(entry))
						result.DifferOnEngine++;

					result.Classes[kind] = result.Classes.GetValueOrDefault(kind) + 1;
				}
				else
					result.ArraysOnly++;

				var kept = result.Rows.Count(one => one.Class == kind && one.Message == message);

				if (kept < RowsPerClass)
					result.Rows.Add(new Row(result.Name, entry, input, Show(reader), Show(other), kind, message, Arrays(reader.Arrays), Arrays(other.Arrays)));
			}
		}
	}

	/// <summary>
	/// How two answers to one input differ: <c>verdict</c>, <c>position</c>, then by the arrays the message is rendered
	/// from — <c>name</c> where one side lists a rule's name the other does not, <c>merge</c> where the items are the
	/// same in the same order cut into other arrays, <c>order</c> where the same items stand in another order,
	/// <c>other</c>; empty where they are the same. Whether the rendered messages differ is told beside.
	/// </summary>
	static (string Kind, bool Message) Compare(Said reader, Said other, HashSet<string> rules)
	{
		if (reader.Ok != other.Ok || reader.Outcome != other.Outcome)
			return ("verdict", true);

		if (reader.Position != other.Position)
			return ("position", true);

		var message = !string.Equals(reader.Message, other.Message, StringComparison.Ordinal);
		var same    = reader.Arrays.Length == other.Arrays.Length &&
			reader.Arrays.Zip(other.Arrays).All(static pair => pair.First.SequenceEqual(pair.Second, StringComparer.Ordinal));

		if (same)
			return message ? ("other", true) : ("", false);

		var a = reader.Arrays.SelectMany(static one => one).ToList();
		var b = other.Arrays.SelectMany(static one => one).ToList();

		if (a.Except(b).Concat(b.Except(a)).Any(rules.Contains))
			return ("name", message);

		if (a.SequenceEqual(b, StringComparer.Ordinal))
			return ("merge", message);

		if (a.Order(StringComparer.Ordinal).SequenceEqual(b.Order(StringComparer.Ordinal), StringComparer.Ordinal))
			return ("order", message);

		return ("other", message);
	}

	/// <summary>What a built parser answers to an input: the verdict, the position, the arrays and the message.</summary>
	static Said Ask(MethodInfo method, MatchReader reader, string input)
	{
		try
		{
			return reader.Read(method.Invoke(null, [input])!);
		}
		catch (TargetInvocationException error)
		{
			return new Said(false, "throws " + (error.InnerException ?? error).GetType().Name, -1, "", []);
		}
	}

	/// <summary>The members of a generated <c>Match&lt;T&gt;</c>, found once for its type.</summary>
	sealed class MatchReader(Type type)
	{
		readonly PropertyInfo _ok       = type.GetProperty("IsSuccess")!;
		readonly PropertyInfo _outcome  = type.GetProperty("Outcome")!;
		readonly PropertyInfo _position = type.GetProperty("Position")!;
		readonly PropertyInfo _error    = type.GetProperty("Error")!;
		readonly FieldInfo?   _expected = type.GetField("_expected", BindingFlags.Instance | BindingFlags.NonPublic);
		readonly FieldInfo?   _tied     = type.GetField("_tied", BindingFlags.Instance | BindingFlags.NonPublic);

		public Said Read(object match)
		{
			var arrays = new List<string[]>();

			if (_expected?.GetValue(match) is string[] { Length: > 0 } expected)
				arrays.Add(expected);

			if (_tied?.GetValue(match) is string[][] tied)
				arrays.AddRange(tied);

			return new Said(
				(bool)_ok.GetValue(match)!,
				_outcome.GetValue(match)!.ToString()!,
				(long)_position.GetValue(match)!,
				(string?)_error.GetValue(match) ?? "",
				[.. arrays]);
		}
	}

	static string Show(Said said)
	{
		return said.Ok ? "(accepted)" : said.Message.Length == 0 ? $"({said.Outcome}, no message) @{said.Position}" : $"{said.Message} @{said.Position}";
	}

	static string Arrays(string[][] arrays)
	{
		return Escape(string.Join(" ; ", arrays.Select(static array => "[" + string.Join(" | ", array) + "]")));
	}

	static string Escape(string text)
	{
		var builder = new StringBuilder();

		foreach (var c in text)
			builder.Append(c switch
			{
				'\\'                  => "\\\\",
				'\r'                  => "\\r",
				'\n'                  => "\\n",
				'\t'                  => "\\t",
				< ' ' or '\u007f'     => "\\u" + ((int)c).ToString("x4"),
				_                     => c.ToString(),
			});

		return builder.ToString();
	}

	static readonly Regex Literal = new(@"'((?:\\.|[^'\\\r\n])+)'|""((?:\\.|[^""\\\r\n])+)""", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	/// <summary>The first characters the grammar's literals and classes begin with, the most often written first, and a character none begins with.</summary>
	static char[] Alphabet(ExponentialRepetitionTests.CorpusGrammar grammar)
	{
		var all    = grammar.Text + string.Concat(grammar.Included.Select(static one => one.Text));
		var counts = new Dictionary<char, int>();
		var order  = new List<char>();

		foreach (Match match in Literal.Matches(all))
		{
			var text = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
			var c    = First(text);

			if (!counts.TryAdd(c, 1))
				counts[c]++;
			else
				order.Add(c);
		}

		var chosen = order.OrderByDescending(c => counts[c]).ThenBy(static c => c).Take(AlphabetCap).ToList();
		var other  = "§¶¿~`☃".First(c => !all.Contains(c, StringComparison.Ordinal));

		chosen.Add(other);

		return [.. chosen];
	}

	/// <summary>The character a literal's text begins with, an escape read as the character it writes.</summary>
	static char First(string text)
	{
		if (text[0] != '\\' || text.Length == 1)
			return text[0];

		switch (text[1])
		{
			case 'n': return '\n';
			case 't': return '\t';
			case 'r': return '\r';
			case '0': return '\0';
			case 'u' or 'x' when text.Length > 3 && int.TryParse(text.AsSpan(2, Math.Min(4, text.Length - 2)), System.Globalization.NumberStyles.HexNumber, null, out var code):
				return (char)code;
			default: return text[1];
		}
	}

	/// <summary>Every string up to a length over an alphabet, the shortest first.</summary>
	static IEnumerable<string> Strings(char[] alphabet, int length)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var i = 0; i < length; i++)
		{
			var next = new List<string>(level.Count * alphabet.Length);

			foreach (var prefix in level)
				foreach (var c in alphabet)
					next.Add(prefix + c);

			foreach (var one in next)
				yield return one;

			level = next;
		}
	}

	/// <summary>
	/// Strings of the files that write the grammar that one of its entries in the build as it is accepts: what
	/// its tests give it to read.
	/// </summary>
	static List<string> Samples(string name, ExponentialRepetitionTests.CorpusGrammar grammar, Build asBuilt, List<string> entries, Dictionary<string, List<string>> files, Func<MethodInfo, MatchReader> readerOf)
	{
		var candidates = new SortedSet<string>(StringComparer.Ordinal);
		var sources    = new List<string>();
		var file       = FileOf(name);

		if (file.EndsWith(".cs", StringComparison.Ordinal))
		{
			if (files.TryGetValue(file, out var paths))
				sources.AddRange(paths);
		}
		else if (files.TryGetValue(file, out var paths))
		{
			foreach (var directory in paths.Select(static one => Path.GetDirectoryName(one)!).Distinct(StringComparer.Ordinal))
				foreach (var path in Directory.EnumerateFiles(directory, "*.cs"))
					if (File.ReadAllText(path).Contains(file, StringComparison.Ordinal))
						sources.Add(path);
		}

		foreach (var path in sources.Distinct(StringComparer.Ordinal).Take(4))
		{
			foreach (var literal in CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot().DescendantNodes().OfType<LiteralExpressionSyntax>())
			{
				if (!literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StringLiteralExpression))
					continue;

				var value = literal.Token.ValueText;

				if (value.Length is > 0 and <= SampleLength && !value.Contains('\0', StringComparison.Ordinal))
					candidates.Add(value);
			}
		}

		var accepted = new List<string>();

		foreach (var candidate in candidates.OrderByDescending(static one => one.Length).ThenBy(static one => one, StringComparer.Ordinal).Take(400))
		{
			if (accepted.Count >= SamplesPerGrammar)
				break;

			foreach (var entry in entries)
				if (Ask(asBuilt.Entries[entry], readerOf(asBuilt.Entries[entry]), candidate).Ok)
				{
					accepted.Add(candidate);

					break;
				}
		}

		return accepted;
	}

	/// <summary>A sample cut at every position and with each single character deleted, thinned to <see cref="VariantsPerSample"/>.</summary>
	static IEnumerable<string> Variants(string sample)
	{
		var all = new List<string>();

		for (var i = 0; i < sample.Length; i++)
		{
			all.Add(sample.Substring(0, i));
			all.Add(sample.Remove(i, 1));
		}

		var step = Math.Max(1, (all.Count + VariantsPerSample - 1) / VariantsPerSample);

		for (var i = 0; i < all.Count; i += step)
			yield return all[i];
	}
}
