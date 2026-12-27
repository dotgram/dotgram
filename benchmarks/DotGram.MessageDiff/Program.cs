using System.Text;

using DotGram.Sql;
using DotGram.Sql.Ast;

// Usage: DotGram.MessageDiff <corpus-directory> <output-file>
//
// One line per reading: the file (relative to the corpus), what was read, the outcome, where it
// stopped, the whole refusal message or the tree written back. Statements are cut as the corpus
// benchmark cuts them (batches at GO, statements at ';'), because splitting T-SQL properly needs
// the parser being measured. Each text is read whole and as its first 60%; the refusals of a
// prefix are where the messages are most varied. T-SQL is read at the newest level, 170, as SqlParser.TransactSql()
// reads it; before it read every level at once, so a diff across that change shows level-gated rows as changed.
if (args.Length != 2)
	throw new ArgumentException("Usage: DotGram.MessageDiff <corpus-directory> <output-file>");

var root  = Path.GetFullPath(args[0]);
var files = Directory.GetFiles(root, "*.sql", SearchOption.AllDirectories)
	.Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
	.OrderBy(static file => file, StringComparer.Ordinal)
	.ToList();

using var output = new StreamWriter(args[1], false, new UTF8Encoding(false)) { NewLine = "\n" };

var lines = 0;

// Probe, never merged: the give-back of a scanned call switched to keep the position (P2B_GAVE_KEEPS=1), and how often it
// moves the position back, counted.
var probeTypes = typeof(SqlParser).Assembly.GetTypes();
var probeFields = (string name) => probeTypes
	.Select(type => type.GetField(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
	.Where(static one => one is not null).Select(static one => one!).ToList();
var probeCalls   = probeFields("ProbeGaveCalls_DotGram");
var probeMoved   = probeFields("ProbeGaveMoved_DotGram");
var probeStarved = probeFields("ProbeGaveStarved_DotGram");
var probeSum     = (List<System.Reflection.FieldInfo> fields) => fields.Sum(static one => (long)one.GetValue(null)!);
var probeMovedReadings = 0;

foreach (var keeps in probeFields("ProbeGaveKeeps_DotGram"))
	keeps.SetValue(null, Environment.GetEnvironmentVariable("P2B_GAVE_KEEPS") == "1");

foreach (var file in files)
{
	var script = File.ReadAllText(Path.Combine(root, file));

	foreach (var (mode, text) in Cuts(script))
		Report(file, "tsql-script/" + mode, text, static one => Script(one));

	var at = 0;

	foreach (var statement in Statements(script))
	{
		at++;

		foreach (var (mode, text) in Cuts(statement))
		{
			Report(file, $"tsql-statement#{at}/{mode}", text, static one => TSql(one));
			Report(file, $"sql2023-statement#{at}/{mode}", text + ";", static one => Standard(one));
		}
	}
}

Console.WriteLine($"{lines} readings of {files.Count} files");
Console.WriteLine($"gave: {probeCalls.Count} hosts with it, {probeSum(probeCalls)} calls, {probeSum(probeMoved)} moved the position back, {probeSum(probeStarved)} put the ran-out flag back, {probeMovedReadings} readings with a position moved back");

return;

IEnumerable<(string Mode, string Text)> Cuts(string text)
{
	yield return ("whole", text);
	yield return ("60%", text[..(text.Length * 6 / 10)]);
}

void Report(string file, string what, string text, Func<string, string> read)
{
	string said;
	var movedBefore = probeSum(probeMoved);

	try
	{
		said = read(text);
	}
	catch (Exception exception)
	{
		said = "threw " + exception.GetType().Name;
	}

	if (probeSum(probeMoved) != movedBefore)
		probeMovedReadings++;

	output.Write(file);
	output.Write('\t');
	output.Write(what);
	output.Write('\t');
	output.WriteLine(Escape(said));

	lines++;
}

static string Script(string text)
{
	var read = SqlParser.TransactSql().TryParseScript(text);

	if (!read.IsSuccess)
		return Refused(read.Position, read.Error);

	var written = new StringBuilder("ok ");

	foreach (var batch in read.Value!)
	{
		foreach (var statement in batch.Statements)
			written.Append(TransactSqlWriter.Write(statement)).Append(" ;; ");

		written.Append("GO ").Append(batch.Go).Append(" || ");
	}

	return written.ToString();
}

static string TSql(string text)
{
	var read = SqlParser.TransactSql().TryParseStatement(text);

	return read.IsSuccess ? "ok " + TransactSqlWriter.Write(read.Value!) : Refused(read.Position, read.Error);
}

static string Standard(string text)
{
	var read = SqlParser.StandardSql().TryParseStatement(text);

	return read.IsSuccess ? "ok " + SqlWriter.Write(read.Value!) : Refused(read.Position, read.Error);
}

static string Refused(long position, string? error)
{
	return $"refused at {position}: {error}";
}

static string Escape(string text)
{
	return text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal);
}

static IEnumerable<string> Statements(string script)
{
	var batch = new StringBuilder();

	foreach (var line in script.Split('\n'))
	{
		var one = line.TrimEnd('\r');

		if (one.TrimStart().StartsWith("--", StringComparison.Ordinal))
			continue;

		if (string.Equals(one.Trim(), "GO", StringComparison.OrdinalIgnoreCase))
		{
			foreach (var statement in Split(batch.ToString()))
				yield return statement;

			batch.Clear();

			continue;
		}

		batch.Append(one).Append('\n');
	}

	foreach (var statement in Split(batch.ToString()))
		yield return statement;

	static IEnumerable<string> Split(string batch)
	{
		foreach (var statement in batch.Split(';'))
			if (statement.Trim() is { Length: > 0 } one)
				yield return one;
	}
}
