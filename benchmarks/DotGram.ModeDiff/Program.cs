using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

using DotGram.ModeDiff;

// Usage: DotGram.ModeDiff <repository-root> <output-directory> [--subjects=tsql,sql2023,ql,el] [--limit=N] [--build]
//        [--workers=N]
//
// Each subject's package is compiled twice, as it ships (over tokens) and with its grammar read over characters, and
// read over the subject's inputs; the model reads the same inputs over the grammar over characters. Written to the
// output directory: <subject>.tsv, one row per input, and summary.txt. --build compiles and stops; --limit reads the
// first N inputs of each list. The inputs excluded.txt names are not read over characters, nor asked of the model, and
// are counted as not read, as are those whose reading throws or dies; a throw is written with its stack. The parsers run
// in --workers processes, and the compiled assemblies are written to the output directory for them.
//
// The sources and inputs are the named checkout's; the generator is the one this tool was built with.
if (args is ["--worker", var first, var second, var served])
{
	Worker.Serve(first, second, served);

	return 0;
}

if (args.Length < 2)
{
	Console.Error.WriteLine("usage: DotGram.ModeDiff <repository-root> <output-directory> [--subjects=…] [--limit=N] [--build] [--workers=N]");

	return 2;
}

var root   = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
var asked  = Option("--subjects=")?.Split(',') ?? ["tsql", "sql2023", "ql", "el"];
var limit  = Option("--limit=") is { } most ? int.Parse(most, System.Globalization.CultureInfo.InvariantCulture) : int.MaxValue;

var workers  = Option("--workers=") is { } count ? int.Parse(count, System.Globalization.CultureInfo.InvariantCulture) : Math.Max(1, Environment.ProcessorCount / 3);

Directory.CreateDirectory(output);

var excluded = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "excluded.txt"))
	.Where(static one => one.Length > 0 && one[0] != '#')
	.ToHashSet(StringComparer.Ordinal);

const string Sql = "src/DotGram.Sql";

var packages = new Dictionary<(string, bool), Compiled>();
var results  = new List<(string Subject, IReadOnlyList<Row> Rows)>();
var times    = new List<string>();

foreach (var subject in asked)
{
	switch (subject)
	{
		case "tsql":
		{
			const string Host = "DotGram.Sql.TransactSql.TransactSqlParser";

			var (scripts, statements) = Inputs.Corpus(root);

			Subject(subject, Sql, Host,
			[
				("TryParseScript",    null,                   scripts),
				("TryParseStatement", "ParseSyntaxStatement", statements),
			]);

			break;
		}

		case "sql2023":
		{
			var (_, statements) = Inputs.Corpus(root);

			Subject(subject, Sql, "DotGram.Sql.Standard.SqlStandardParser",
			[
				("TryParseStatement", "ParseStatement", [.. statements.Select(static one => one with { Text = one.Text + ";" })]),
			]);

			break;
		}

		case "ql":
			Subject(subject, "src/DotGram.QueryLanguage", "DotGram.QueryLanguage.QlGrammar", [("TryParseQuery", "ParseQuery", Inputs.Queries(root))]);
			break;

		case "el":
			Subject(subject, "src/DotGram.ExpressionLanguage", "DotGram.ExpressionLanguage.ExpressionParser",
				[("TryParse", "ParseLambda", Inputs.Expressions(root))]);
			break;

		default:
			throw new ArgumentException($"Unknown subject '{subject}'.");
	}
}

var header = $"checkout {root}\n{workers} workers\n{string.Join('\n', times)}";

Report.Summary(Path.Combine(output, "summary.txt"), header, results);
Console.WriteLine(header);

return 0;

void Subject(string name, string package, string host, (string Method, string? Publication, List<Input> Inputs)[] readings)
{
	var tokens     = Package(package, overCharacters: false);
	var characters = Package(package, overCharacters: true);

	if (args.Contains("--build"))
		return;

	var rows  = new List<Row>();
	var watch = Stopwatch.StartNew();

	foreach (var (method, publication, inputs) in readings)
	{
		var text  = Graphs.Text(root, package, host);
		var taken = inputs.Take(limit).ToList();
		var said  = new Row[taken.Count];
		var next  = -1;
		var done  = 0;
		var over  = 0;

		// A worker process and a driving thread each; the thread's stack is deep for the model, which reads by recursion,
		// as deep as the text nests.
		var threads = Enumerable.Range(0, workers).Select(_ => new Thread(() =>
		{
			using var worker = new Worker(tokens.Path, characters.Path, host);

			var graph = publication is null ? null : Graphs.Built(text);
			var rule  = graph is null ? null : Readers.Published(graph, publication!);

			while (Interlocked.Increment(ref next) is var at && at < taken.Count)
			{
				var input      = taken[at];
				var only       = excluded.Contains($"{name}\t{input.ID}");
				var (one, two) = worker.Read(new Request(method, input.Text, only), $"{name} {method} {input.ID}");
				var (model, note) = only         ? (null, "not read over characters, so the model is not asked")
					: rule is null ? (null, "no model for a script cut into batches")
					: Readers.Model(graph!, rule, input.Text, two);

				said[at] = new Row(input, one, two, model, note);

				if (!one.IsRead || !two.IsRead)
				{
					Interlocked.Increment(ref over);
					Console.WriteLine($"not read: {name} {method} {input.ID} ({input.Text.Length} chars): over tokens {one.Outcome}, over characters {two.Outcome}");
				}

				if (Interlocked.Increment(ref done) % 1000 == 0)
					Console.WriteLine($"{name} {method}: {done}/{taken.Count} in {watch.Elapsed.TotalSeconds:F0} s, {over} not read");
			}
		}, 256 * 1024 * 1024)).ToList();

		threads.ForEach(static one => one.Start());
		threads.ForEach(static one => one.Join());

		rows.AddRange(said);
	}

	times.Add($"{name}: {rows.Count} inputs read in {watch.Elapsed.TotalSeconds:F0} s");
	results.Add((name, rows));
	Report.Table(Path.Combine(output, name + ".tsv"), name, rows);
}

Compiled Package(string directory, bool overCharacters)
{
	if (packages.TryGetValue((directory, overCharacters), out var built))
		return built;

	string[] hosts = directory switch
	{
		_ when !overCharacters           => [],
		Sql                              => ["TransactSqlParser", "SqlStandardParser"],
		"src/DotGram.QueryLanguage"      => ["QlGrammar"],
		_                                => ["ExpressionParser"],
	};

	var watch = Stopwatch.StartNew();

	built = Compiled.Package(root, directory, hosts, output);

	var line = $"built {directory} {(overCharacters ? "over characters" : "over tokens")} in {watch.Elapsed.TotalSeconds:F0} s";

	times.Add(line);
	Console.WriteLine(line);
	packages[(directory, overCharacters)] = built;

	return built;
}

string? Option(string prefix)
{
	return args.FirstOrDefault(one => one.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
}
