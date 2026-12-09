using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar.Parsing;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// The grammars DotGram.Web ships that ask their host no question, read through the tree: what the
/// evaluator answers on the lowering of each, lowered as the plan's readers record, against the
/// shipped parser itself — whether it reads, where it refuses, and what it lists there, set for
/// set — on the texts the repository's own tests of the grammar read and on each of them with one
/// character taken out.
/// </summary>
/// <remarks>
/// <para>
/// No host is written for any of them: a grammar with no guard reads the same whatever its
/// constructions build, so the evaluator's host builds nothing and only the readings are held.
/// A grammar that asks a guard needs the guard's answers, and is not read here.
/// </para>
/// <para>
/// Every publication agrees with its parser on whether a text is read and on where it is refused.
/// What a refusal lists agrees wherever the generator reads the publication by its readers, which is
/// what the tree is lowered from; a publication it reads by the jump machine — one that is also
/// offered as a stream — says some sets in that machine's own words, and is reported, not held.
/// </para>
/// </remarks>
public sealed partial class ShippedParityTests(ITestOutputHelper output)
{
	/// <summary>The files of DotGram.Web whose grammars ask no guard, each with the class the generator wrote its parser into.</summary>
	static readonly string[] Unguarded = ["Rfc3986", "Rfc5322", "Rfc5646", "Rfc6265", "Rfc6570", "Rfc8259"];

	sealed class Tally
	{
		public int Read;
		public int Accepted;
		public int Refused;
		public int Verdicts;
		public int Places;
		public int Sets;
		public int Threw;

		public List<string> Apart { get; } = [];
	}

	[Fact]
	public void TheTreeReadsTheUnguardedShippedGrammarsAsTheirParsersDo()
	{
		var rows    = new StringBuilder("grammar\tentry\tstrategy\tread\taccepted\trefused\tverdict differs\tplace differs\tsets differ\tevaluator threw\n");
		var samples = new StringBuilder();
		var all     = new Tally();
		var apart   = new List<string>();
		var entries = 0;

		foreach (var name in Unguarded)
		{
			var grammar = Graphs.WebGrammar(name + ".cs");
			var graph   = Graphs.Of(grammar);
			var program = IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true));
			var parser  = typeof(DotGram.Web.JsonValue).Assembly.GetType("DotGram.Web." + name, throwOnError: true)!;
			var inputs  = Inputs(name);

			Assert.DoesNotContain(program.Fragments, static fragment => fragment.IsGuard);

			foreach (var publication in graph.Publications.Where(static one => one.Kind == PublishKind.Parse))
			{
				var entry = publication.MethodName;

				if (!program.Entries.TryGetValue(entry, out var function) || !function.Complete ||
					parser.GetMethod("Try" + entry, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)]) is not { } method)
				{
					continue;
				}

				var tally    = new Tally();
				var strategy = RecordSiteParityTests.Strategy(new Cases.Fixture(grammar, parser, entry));

				foreach (var input in inputs)
					Compare(program, method, entry, input, tally);

				rows.Append(name).Append('\t').Append(entry).Append('\t').Append(strategy).Append('\t')
					.Append(tally.Read).Append('\t').Append(tally.Accepted).Append('\t').Append(tally.Refused).Append('\t')
					.Append(tally.Verdicts).Append('\t').Append(tally.Places).Append('\t').Append(tally.Sets).Append('\t').Append(tally.Threw).Append('\n');

				foreach (var one in tally.Apart.Take(12))
					samples.Append(name).Append('.').Append(entry).Append(' ').Append(one).Append('\n');

				entries++;

				// Held: the verdict and the place always, the sets where the readers read the publication.
				if (tally.Verdicts + tally.Places + tally.Threw + (strategy == "reader" ? tally.Sets : 0) > 0)
					apart.Add(string.Create(CultureInfo.InvariantCulture,
						$"{name}.{entry} ({strategy}): verdict {tally.Verdicts}, place {tally.Places}, sets {tally.Sets}, threw {tally.Threw} of {tally.Read}"));

				all.Read     += tally.Read;
				all.Accepted += tally.Accepted;
				all.Refused  += tally.Refused;
				all.Verdicts += tally.Verdicts;
				all.Places   += tally.Places;
				all.Sets     += tally.Sets;
				all.Threw    += tally.Threw;
			}
		}

		rows.Append(string.Create(CultureInfo.InvariantCulture,
			$"all\t\t\t{all.Read}\t{all.Accepted}\t{all.Refused}\t{all.Verdicts}\t{all.Places}\t{all.Sets}\t{all.Threw}\n"));

		output.WriteLine(rows.ToString());
		output.WriteLine(samples.ToString());

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } report)
		{
			File.WriteAllText(Path.Combine(report, "shipped-parity.tsv"), rows.ToString());
			File.WriteAllText(Path.Combine(report, "shipped-parity-apart.txt"), samples.ToString());
		}

		Assert.True(entries >= 20, "entries " + entries);
		Assert.True(all.Read > 20_000 && all.Refused > 10_000, string.Create(CultureInfo.InvariantCulture, $"read {all.Read}, refused {all.Refused}"));
		Assert.True(apart.Count == 0, string.Join("\n", apart) + "\n" + samples);
	}

	/// <summary>
	/// The same grammars printed as parsers — in TypeScript, calling the language and as machines, and in
	/// C — with a host that builds nothing: each says of every one of the same texts what the evaluator
	/// says, whether it is read, where it is refused and the sets it lists there in their order. So what
	/// the shipped parser of a publication its readers read answers is what a parser printed from the
	/// tree in another language answers.
	/// </summary>
	[Fact]
	public void ThePrintedParsersReadTheUnguardedShippedGrammarsAsTheEvaluator()
	{
		var apart = new List<string>();
		var read  = 0;

		foreach (var name in Unguarded)
		{
			var graph   = Graphs.Of(Graphs.WebGrammar(name + ".cs"));
			var program = IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true));
			var inputs  = Inputs(name);

			foreach (var publication in graph.Publications.Where(static one => one.Kind == PublishKind.Parse))
			{
				var entry = publication.MethodName;

				if (!program.Entries.TryGetValue(entry, out var function) || !function.Complete)
					continue;

				var expected = inputs.Select(input => Evaluated(program, entry, input)).ToList();
				var title    = "Shipped-" + name + "-" + entry;

				foreach (var (target, answers) in new[]
				{
					("TypeScript",             Slices.TypeScript(title, program, entry, inputs, frames: SliceFrames.None, said: true)),
					("TypeScript in machines", Slices.TypeScript(title, program, entry, inputs, frames: SliceFrames.All, said: true)),
					("C",                      Slices.InC(title, program, entry, inputs, said: true)),
				})
				{
					Assert.Equal(expected.Count, answers.Count);

					for (var i = 0; i < expected.Count; i++)
						if (RecorderContractTests.Printed(program, answers[i]) is var printed && printed != expected[i] && apart.Count < 40)
							apart.Add($"{name}.{entry} {Twin.Quoted(inputs[i])} in {target}: {printed}, the evaluator {expected[i]}");

					read += expected.Count;
				}
			}
		}

		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"read {read}"));

		Assert.True(read > 60_000, "read " + read);
		Assert.True(apart.Count == 0, string.Join("\n", apart));
	}

	/// <summary>What the evaluator says of a text, read quietly first: that it is read, or where it is refused and the sets in order.</summary>
	static string Evaluated(IrProgram program, string entry, string input)
	{
		var said = new IrEvaluator(program, new RecordingHost()).ParseQuietlyFirst(entry, input).Outcome;

		return said.Accepted
			? "A"
			: "R " + said.Position.ToString(CultureInfo.InvariantCulture) + " " + string.Join(" ¦ ", said.SaidSets.Select(index => RecorderContractTests.Set(program, index)));
	}

	static void Compare(IrProgram program, MethodInfo method, string entry, string input, Tally tally)
	{
		object match;

		try
		{
			match = method.Invoke(null, [input])!;
		}
		catch (TargetInvocationException)
		{
			// A construction of the shipped host that throws on what it is handed: its answer, not a reading.
			return;
		}

		var type     = match.GetType();
		var accepted = (bool)type.GetProperty("IsSuccess")!.GetValue(match)!;
		var position = (long)type.GetProperty("Position")!.GetValue(match)!;
		var first    = (string[]?)type.GetField("_expected", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match);
		var tied     = (string[][]?)type.GetField("_tied", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match);

		IrOutcome ours;

		try
		{
			(ours, _, _) = new IrEvaluator(program, new RecordingHost()).ParseQuietlyFirst(entry, input);
		}
		catch (Exception thrown) when (thrown is IrStepsExceeded or IrContractViolation or InvalidOperationException or NotSupportedException)
		{
			tally.Threw++;
			tally.Apart.Add($"{Twin.Quoted(input)}: the evaluator threw {thrown.GetType().Name}: {thrown.Message}");

			return;
		}

		tally.Read++;

		if (accepted != ours.Accepted)
		{
			tally.Verdicts++;
			tally.Apart.Add($"{Twin.Quoted(input)}: the parser {(accepted ? "reads" : "refuses at " + position.ToString(CultureInfo.InvariantCulture))}, the tree {(ours.Accepted ? "reads" : "refuses at " + ours.Position.ToString(CultureInfo.InvariantCulture))}");

			return;
		}

		if (accepted)
		{
			tally.Accepted++;

			return;
		}

		tally.Refused++;

		if (position != ours.Position)
		{
			tally.Places++;
			tally.Apart.Add($"{Twin.Quoted(input)}: refused at {position.ToString(CultureInfo.InvariantCulture)}, the tree at {ours.Position.ToString(CultureInfo.InvariantCulture)}");

			return;
		}

		var kept = RecordSiteParityTests.Kept(first, tied).ToString();
		var said = RecordSiteParityTests.Said(ours).ToString();

		if (kept != said)
		{
			tally.Sets++;
			tally.Apart.Add($"{Twin.Quoted(input)}: at {position.ToString(CultureInfo.InvariantCulture)} the parser lists {kept}, the tree {said}");
		}
	}

	/// <summary>
	/// The texts a grammar is read on: every string the repository's own tests of it write on one line,
	/// and each of the shorter ones with one character taken out, which is refused more often than not.
	/// </summary>
	static List<string> Inputs(string name)
	{
		var folder = Path.Combine(Graphs.Repository, "tests", "DotGram.Tests", "Web");
		var texts  = new HashSet<string>(StringComparer.Ordinal) { "" };

		foreach (var file in Directory.GetFiles(folder, name + "*Tests.*"))
			foreach (Match literal in Literal().Matches(File.ReadAllText(file)))
				if (Unescaped(literal.Groups[1].Value) is { Length: <= 200 } text)
					texts.Add(text);

		var inputs = texts.Order(StringComparer.Ordinal).ToList();

		foreach (var text in inputs.Where(static one => one.Length is > 0 and <= 48).Take(600).ToList())
			for (var at = 0; at < text.Length; at++)
				if (texts.Add(text.Remove(at, 1)))
					inputs.Add(text.Remove(at, 1));

		return inputs;
	}

	/// <summary>A string written on one line, with the escapes a test of a format writes; null where it holds one this does not read.</summary>
	static string? Unescaped(string written)
	{
		var text = new StringBuilder(written.Length);

		for (var i = 0; i < written.Length; i++)
		{
			if (written[i] != '\\')
			{
				text.Append(written[i]);

				continue;
			}

			if (++i == written.Length)
				return null;

			switch (written[i])
			{
				case '\\': text.Append('\\'); break;
				case '"':  text.Append('"');  break;
				case 't':  text.Append('\t'); break;
				case 'n':  text.Append('\n'); break;
				case 'r':  text.Append('\r'); break;
				case '0':  text.Append('\0'); break;

				case 'u' when i + 4 < written.Length && int.TryParse(written.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var unit):
					text.Append((char)unit);
					i += 4;
					break;

				default:
					return null;
			}
		}

		return text.ToString();
	}

	[GeneratedRegex("\"((?:[^\"\\\\\\r\\n]|\\\\.)*)\"")]
	private static partial Regex Literal();
}
