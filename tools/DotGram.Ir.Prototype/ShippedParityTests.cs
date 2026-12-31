using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar.Ir;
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
/// A parser that says its refusals by the rule keeps no sets of old, and there only whether a text is
/// read and where it is refused are held: what it says is the C# parser's own refusal parity's.
/// </para>
/// </remarks>
public sealed partial class ShippedParityTests(ITestOutputHelper output)
{
	/// <summary>The files of DotGram.Web whose grammars ask no guard, each with the class the generator wrote its parser into.</summary>
	static readonly string[] Unguarded = ["Rfc3986", "Rfc5322", "Rfc5646", "Rfc6265", "Rfc6570", "Rfc8259"];

	/// <summary>The files of DotGram.Web whose grammars ask guards.</summary>
	static readonly string[] Guarded = ["Rfc3339", "Rfc6266", "Rfc6901", "Rfc7239", "Rfc8288", "Rfc9110", "Rfc9651"];

	sealed class Tally
	{
		public int Read;
		public int Accepted;
		public int Refused;
		public int Verdicts;
		public int Places;
		public int Sets;
		public int Threw;

		/// <summary>Refusals listed alike whose messages differ.</summary>
		public int Messages;

		/// <summary>Texts the reading of which reached a fragment that names what the parser supplies: not read.</summary>
		public int Unanswered;

		/// <summary>Refusals the parser says by the rule, which keep no sets to hold the tree's to.</summary>
		public int ByRule;

		public List<string> Apart { get; } = [];
	}

	[Fact]
	public void TheTreeReadsTheUnguardedShippedGrammarsAsTheirParsersDo()
	{
		foreach (var name in Unguarded)
			Assert.DoesNotContain(Reading.Program(Graphs.WebGrammar(name + ".cs")).Fragments, static fragment => fragment.IsGuard);

		var (entries, all, apart, samples) = Held(Unguarded, "shipped-parity", static (_, _) => null);

		Assert.True(entries >= 20, "entries " + entries);
		Assert.True(all.Read > 20_000 && all.Refused > 10_000, string.Create(CultureInfo.InvariantCulture, $"read {all.Read}, refused {all.Refused}"));
		Assert.True(apart.Count == 0, string.Join("\n", apart) + "\n" + samples);

		// How few refusals hold the tree's sets to the parser's, pinned so that a change is seen: most are said by the rule.
		Assert.Equal((22_474, 1_455), (all.ByRule, all.Refused - all.ByRule));
	}

	/// <summary>
	/// The grammars of DotGram.Web that ask guards, read through the tree with the shipped parser's own
	/// constructions and guards as its host (<see cref="ShippedHost"/>): every value the tree builds is the
	/// one the shipped parser builds, so every guard answers over it as the shipped one does. Held as the
	/// unguarded grammars are: all fifteen publications, the text a guard reads as <c>parserText</c> and the
	/// parts only one reading of a publication keeps included. A fragment naming anything else the parser
	/// supplies, which the tree does not hand its host, would be counted where it is reached; none is.
	/// </summary>
	[Fact]
	public void TheTreeReadsTheGuardedShippedGrammarsAsTheirParsersDo()
	{
		var (entries, all, apart, samples) = Held(Guarded, "shipped-guarded-parity", static (program, name) => ShippedHost.Bind(program, name + ".cs"));

		Assert.True(entries == 15 && all.Unanswered == 0, string.Create(CultureInfo.InvariantCulture, $"entries {entries}, not answered {all.Unanswered}"));
		Assert.True(all.Read > 30_000 && all.Refused > 20_000, string.Create(CultureInfo.InvariantCulture, $"read {all.Read}, refused {all.Refused}"));
		Assert.True(apart.Count == 0, string.Join("\n", apart) + "\n" + samples);

		// As for the unguarded grammars: pinned so that a change is seen.
		Assert.Equal((22_583, 454), (all.ByRule, all.Refused - all.ByRule));
	}

	/// <summary>
	/// Every publication of the grammars read by the evaluator and by its shipped parser, tallied: how many
	/// publications were read, the totals, the publications that differ and samples of what differed.
	/// </summary>
	/// <param name="hosts">The shipped parser's own host for a grammar; the recording host where null.</param>
	(int Entries, Tally All, List<string> Apart, string Samples) Held(string[] names, string report, Func<IrProgram, string, ShippedHost.Binding?> hosts)
	{
		var rows    = new StringBuilder("grammar\tentry\tstrategy\tread\taccepted\trefused\tverdict differs\tplace differs\tsets differ\tmessages differ\tevaluator threw\tnot answered\tsaid by the rule\n");
		var samples = new StringBuilder();
		var all     = new Tally();
		var apart   = new List<string>();
		var entries = 0;

		foreach (var name in names)
		{
			var grammar = Graphs.WebGrammar(name + ".cs");
			var graph   = Graphs.Of(grammar);
			var program = IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true));
			var parser  = typeof(DotGram.Web.JsonValue).Assembly.GetType("DotGram.Web." + name, throwOnError: true)!;
			var binding = hosts(program, name);
			var inputs  = Inputs(name);

			foreach (var publication in graph.Publications.Where(static one => one.Kind == PublishKind.Parse))
			{
				var entry = publication.MethodName;

				if (!program.Entries.TryGetValue(entry, out var function) || !Whole(function, []) ||
					parser.GetMethod("Try" + entry, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)]) is not { } method)
				{
					rows.Append(name).Append('\t').Append(entry).Append("\tnot lowered whole\n");

					continue;
				}

				var tally    = new Tally();
				var strategy = RecordSiteParityTests.Strategy(new Cases.Fixture(grammar, parser, entry));

				foreach (var input in inputs)
					Compare(program, binding is null ? static () => new RecordingHost() : binding.Host, method, entry, publication.Rule.Name, input, tally);

				rows.Append(name).Append('\t').Append(entry).Append('\t').Append(strategy).Append('\t')
					.Append(tally.Read).Append('\t').Append(tally.Accepted).Append('\t').Append(tally.Refused).Append('\t')
					.Append(tally.Verdicts).Append('\t').Append(tally.Places).Append('\t').Append(tally.Sets).Append('\t').Append(tally.Messages).Append('\t').Append(tally.Threw).Append('\t')
					.Append(tally.Unanswered).Append('\t').Append(tally.ByRule).Append('\n');

				foreach (var one in tally.Apart.Take(12))
					samples.Append(name).Append('.').Append(entry).Append(' ').Append(one).Append('\n');

				entries++;

				// Held: the verdict and the place always, the sets where the readers read the publication.
				if (tally.Verdicts + tally.Places + tally.Threw + (strategy == "reader" ? tally.Sets + tally.Messages : 0) > 0)
					apart.Add(string.Create(CultureInfo.InvariantCulture,
						$"{name}.{entry} ({strategy}): verdict {tally.Verdicts}, place {tally.Places}, sets {tally.Sets}, messages {tally.Messages}, threw {tally.Threw} of {tally.Read}"));

				all.Read       += tally.Read;
				all.Accepted   += tally.Accepted;
				all.Refused    += tally.Refused;
				all.Verdicts   += tally.Verdicts;
				all.Places     += tally.Places;
				all.Sets       += tally.Sets;
				all.Messages   += tally.Messages;
				all.Threw      += tally.Threw;
				all.Unanswered += tally.Unanswered;
				all.ByRule     += tally.ByRule;
			}
		}

		rows.Append(string.Create(CultureInfo.InvariantCulture,
			$"all\t\t\t{all.Read}\t{all.Accepted}\t{all.Refused}\t{all.Verdicts}\t{all.Places}\t{all.Sets}\t{all.Messages}\t{all.Threw}\t{all.Unanswered}\t{all.ByRule}\n"));

		output.WriteLine(rows.ToString());
		output.WriteLine(samples.ToString());

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } folder)
		{
			File.WriteAllText(Path.Combine(folder, report + ".tsv"), rows.ToString());
			File.WriteAllText(Path.Combine(folder, report + "-apart.txt"), samples.ToString());
		}

		return (entries, all, apart, samples.ToString());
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
		var (read, apart) = Printed(Unguarded, static (_, _) => null);

		Assert.True(read > 60_000, "read " + read);
		Assert.True(apart.Count == 0, string.Join("\n", apart));
	}

	/// <summary>
	/// The grammars that ask guards printed the same way, each guard answering in TypeScript and in C what
	/// the shipped parser's own guard answered the evaluator over the same values (<see cref="ShippedHost"/>):
	/// so where the shipped parser's host decides, a parser printed in another language decides alike over
	/// the same answers. The texts whose reading reaches a fragment naming what the parser supplies are left
	/// out, as the evaluator cannot be asked about them.
	/// </summary>
	[Fact]
	public void ThePrintedParsersReadTheGuardedShippedGrammarsAsTheEvaluator()
	{
		var (read, apart) = Printed(Guarded, static (program, name) => ShippedHost.Bind(program, name + ".cs"));

		Assert.True(read > 20_000, "read " + read);
		Assert.True(apart.Count == 0, string.Join("\n", apart));
	}

	/// <summary>Every publication lowered whole printed three ways and read over the texts of its grammar; how many readings, and the ones that differ from the evaluator.</summary>
	/// <param name="hosts">The shipped parser's own host for a grammar; the recording host, whose guards are never asked, where null.</param>
	(int Read, List<string> Apart) Printed(string[] names, Func<IrProgram, string, ShippedHost.Binding?> hosts)
	{
		var apart = new List<string>();
		var read  = 0;

		foreach (var name in names)
		{
			var graph   = Graphs.Of(Graphs.WebGrammar(name + ".cs"));
			var program = IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true));
			var binding = hosts(program, name);
			var texts   = Inputs(name);

			foreach (var publication in graph.Publications.Where(static one => one.Kind == PublishKind.Parse))
			{
				var entry = publication.MethodName;

				if (!program.Entries.TryGetValue(entry, out var function) || !Whole(function, []))
					continue;

				var (inputs, expected, answers) = Evaluated(program, binding, entry, texts);

				if (inputs.Count == 0)
					continue;

				var title = "Shipped-" + name + "-" + entry;

				foreach (var (target, printed) in new[]
				{
					("TypeScript",             Slices.TypeScript(title, program, entry, inputs, guardAnswers: answers, frames: SliceFrames.None, said: true)),
					("TypeScript in machines", Slices.TypeScript(title, program, entry, inputs, guardAnswers: answers, frames: SliceFrames.All, said: true)),
					("C",                      Slices.InC(title, program, entry, inputs, guardAnswers: answers, said: true)),
				})
				{
					Assert.Equal(expected.Count, printed.Count);

					for (var i = 0; i < expected.Count; i++)
						if (RecorderContractTests.Printed(program, printed[i]) is var said && said != expected[i] && apart.Count < 40)
							apart.Add($"{name}.{entry} {Twin.Quoted(inputs[i])} in {target}: {said}, the evaluator {expected[i]}");

					read += expected.Count;
				}
			}
		}

		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"read {read}"));

		return (read, apart);
	}

	/// <summary>
	/// What the TypeScript parser printed from the tree says of every refusal, in words: held to what the shipped
	/// parser's own <c>Error</c> says, for every publication of DotGram.Web the tree reads whole and the generator
	/// reads by its readers — the message said over the sets in the items the C# parser keeps of each, a rule's or
	/// a guard's own words, a cut list and the words of a refusal that names nothing, all rendered by the runtime.
	/// A refusal the parser says by the rule is counted and not held: the tree's words follow the sets of old.
	/// </summary>
	[Fact]
	public void ThePrintedTypeScriptSaysEveryRefusalInTheShippedParsersWords()
	{
		var rows    = new StringBuilder("grammar\tentry\tstrategy\trefused\tmessages differ\tnames nothing\tcut\tguards said no\tsaid by the rule\n");
		var apart   = new List<string>();
		var refused = 0;
		var spoken  = 0;

		foreach (var name in Unguarded.Concat(Guarded))
		{
			var grammar = Graphs.WebGrammar(name + ".cs");
			var graph   = Graphs.Of(grammar);
			var program = IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true));
			var parser  = typeof(DotGram.Web.JsonValue).Assembly.GetType("DotGram.Web." + name, throwOnError: true)!;
			var binding = Guarded.Contains(name) ? ShippedHost.Bind(program, name + ".cs") : null;
			var texts   = Inputs(name);

			foreach (var publication in graph.Publications.Where(static one => one.Kind == PublishKind.Parse))
			{
				var entry = publication.MethodName;

				if (!program.Entries.TryGetValue(entry, out var function) || !Whole(function, []) ||
					parser.GetMethod("Try" + entry, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)]) is not { } method)
				{
					continue;
				}

				var (inputs, _, answers) = Evaluated(program, binding, entry, texts);

				if (inputs.Count == 0)
					continue;

				var strategy = RecordSiteParityTests.Strategy(new Cases.Fixture(grammar, parser, entry));
				var printed  = Slices.TypeScript("Words-" + name + "-" + entry, program, entry, inputs, guardAnswers: answers, frames: SliceFrames.None, said: true, messageOf: publication.Rule.Name);
				var said     = 0;
				var differ   = 0;
				var nothing  = 0;
				var cut      = 0;
				var no       = 0;
				var byRule   = 0;

				for (var i = 0; i < inputs.Count; i++)
				{
					object match;

					try
					{
						match = method.Invoke(null, [inputs[i]])!;
					}
					catch (TargetInvocationException)
					{
						continue;
					}

					if ((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!)
						continue;

					var error = (string?)match.GetType().GetProperty("Error")!.GetValue(match);

					said++;

					// Which of the rarer ways of saying a refusal the corpus reaches.
					nothing += error is "Expected more input." || error!.StartsWith("Input does not match", StringComparison.Ordinal) ? 1 : 0;
					cut     += error.EndsWith(", among others.", StringComparison.Ordinal) ? 1 : 0;
					no      += error.EndsWith(" said no.", StringComparison.Ordinal) ? 1 : 0;

					if (SaysByRule(method, match.GetType().GetField("_expected", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match)))
					{
						byRule++;

						continue;
					}

					if (printed[i].Message != error)
					{
						differ++;

						if (strategy == "reader" && apart.Count < 40)
							apart.Add($"{name}.{entry} {Twin.Quoted(inputs[i])}: TypeScript says {Twin.Quoted(printed[i].Message ?? "null")}, the parser {Twin.Quoted(error ?? "null")}");
					}
				}

				rows.Append(string.Create(CultureInfo.InvariantCulture, $"{name}\t{entry}\t{strategy}\t{said}\t{differ}\t{nothing}\t{cut}\t{no}\t{byRule}\n"));
				refused += said;
				spoken  += byRule;
			}
		}

		output.WriteLine(rows.ToString());

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } folder)
			File.WriteAllText(Path.Combine(folder, "shipped-messages.tsv"), rows.ToString());

		Assert.True(refused > 25_000, "refused " + refused);
		Assert.True(apart.Count == 0, string.Join("\n", apart));

		// How few of the parser's messages the printed words are held to, pinned so that a change is seen.
		Assert.Equal((45_057, 1_909), (spoken, refused - spoken));
	}

	/// <summary>
	/// Every text of a grammar the evaluator can be asked about under the host, with what it says of each and the
	/// answers its guards gave, as a printed parser's recording host takes them. A text whose reading reaches a
	/// fragment naming what the parser supplies is left out.
	/// </summary>
	static (List<string> Inputs, List<string> Expected, List<string> Answers) Evaluated(IrProgram program, ShippedHost.Binding? binding, string entry, List<string> texts)
	{
		var inputs   = new List<string>();
		var expected = new List<string>();
		var guards   = new HashSet<string>(StringComparer.Ordinal);

		foreach (var input in texts)
		{
			IIrHost host = binding is null ? new RecordingHost() : binding.Host();

			try
			{
				expected.Add(Evaluated(program, host, entry, input));
			}
			catch (UnansweredFragmentException)
			{
				continue;
			}

			inputs.Add(input);
			guards.UnionWith((host is ShippedHost shipped ? shipped.Log : ((RecordingHost)host).Log).Where(static call => call.StartsWith('g')));
		}

		return (inputs, expected, [.. guards.Order(StringComparer.Ordinal)]);
	}

	/// <summary>Whether a function and every function it calls were lowered whole: nothing in them is opaque.</summary>
	static bool Whole(IrFunction function, HashSet<IrFunction> seen)
	{
		return !seen.Add(function) || function.Complete && Whole(function.Body, seen);

		static bool Whole(IrStmt stmt, HashSet<IrFunction> seen)
		{
			return stmt switch
			{
				IrStmt.Opaque  => false,
				IrStmt.Call call => ShippedParityTests.Whole(call.Target, seen),
				_              => stmt.Children.All(child => Whole(child, seen)),
			};
		}
	}

	/// <summary>What the evaluator says of a text, read quietly first: that it is read, or where it is refused and the sets in order.</summary>
	static string Evaluated(IrProgram program, IIrHost host, string entry, string input)
	{
		var said = new IrEvaluator(program, host).ParseQuietlyFirst(entry, input).Outcome;

		return said.Accepted
			? "A"
			: "R " + said.Position.ToString(CultureInfo.InvariantCulture) + " " + string.Join(" ¦ ", said.SaidSets.Select(index => RecorderContractTests.Set(program, index)));
	}

	/// <summary>
	/// Whether the parser said a refusal by the rule: it keeps what says it where the sets of old stood, or, where it named
	/// nothing, its class carries the recorder. A class that keeps the old support beside it for some publications has
	/// those refusals that name nothing counted here too.
	/// </summary>
	internal static bool SaysByRule(MethodInfo method, object? expected)
	{
		return expected is not null and not string[] ||
			expected is null && method.DeclaringType!.GetNestedType("Refusals_DotGram", BindingFlags.NonPublic) is not null;
	}

	static void Compare(IrProgram program, Func<IIrHost> host, MethodInfo method, string entry, string rule, string input, Tally tally)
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
		var expected = type.GetField("_expected", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match);
		var first    = expected as string[];
		var tied     = (string[][]?)type.GetField("_tied", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match);

		IrOutcome ours;

		try
		{
			(ours, _, _) = new IrEvaluator(program, host()).ParseQuietlyFirst(entry, input);
		}
		catch (UnansweredFragmentException)
		{
			tally.Unanswered++;

			return;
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

		// A parser that says the refusal by the rule keeps what says it, not the sets of old: nothing to hold the tree's to.
		if (SaysByRule(method, expected))
		{
			tally.ByRule++;

			return;
		}

		// A guard's set in the parser's spelling, whatever its message.
		var kept = RecordSiteParityTests.Kept(first, tied).ToString();
		var said = new RecordSiteParityTests.Sets([.. ours.SaidSets.Select(index => new[] { RecorderContractTests.Set(program, index) })]).ToString();

		if (kept != said)
		{
			tally.Sets++;
			tally.Apart.Add($"{Twin.Quoted(input)}: at {position.ToString(CultureInfo.InvariantCulture)} the parser lists {kept}, the tree {said}");

			return;
		}

		// And the words: the parser's message, and the one said over the tree's sets in the items the parser keeps of each.
		var error   = (string?)type.GetProperty("Error")!.GetValue(match);
		var message = Messages.Of(Messages.Sets(program, ours), Messages.Otherwise(rule, ours.Starved));

		if (error != message)
		{
			tally.Messages++;
			tally.Apart.Add($"{Twin.Quoted(input)}: at {position.ToString(CultureInfo.InvariantCulture)} the parser says {Twin.Quoted(error ?? "null")}, the tree {Twin.Quoted(message)}");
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
