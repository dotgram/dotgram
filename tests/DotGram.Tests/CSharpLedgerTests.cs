using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a machine's readers print that is C# alone, held in the plan beside what any target reads
/// (<see cref="CSharpLedger"/>): every reader asks it for what it prints and finds the answer, and each
/// kind of fact holds the value the text is printed with.
/// </summary>
public class CSharpLedgerTests
{
	/// <summary>
	/// The readers of every snapshot, in every rendering, print their set numbers, their one-character
	/// tests, their names, value tables and trace numbers from the ledger: a fact it does not hold throws
	/// while printing, which no snapshot does.
	/// </summary>
	[Fact]
	public void Every_reader_of_the_snapshots_prints_from_its_ledger()
	{
		var sets   = 0;
		var tests  = 0;
		var traces = 0;

		foreach (var (name, result) in Snapshots())
		{
			Assert.DoesNotContain(result.Diagnostics, static told => told.Id == "GRAM0001");

			foreach (var machine in result.Plan!.Machines)
			{
				Assert.Equal(machine.Strategy == ReadingStrategy.Reader, machine.Ledger is not null);

				if (machine.Ledger is not { } ledger)
					continue;

				Assert.True(ledger.Named, $"{name}: {machine.Name} is printed without its tag or its value tables");

				sets   += ledger.SetCount;
				tests  += ledger.TestCount;
				traces += ledger.TraceCount;
			}
		}

		TestContext.Current.SendDiagnosticMessage($"{sets} sets, {tests} tests, {traces} trace numbers");

		Assert.True(sets > 100, $"only {sets} sets");
		Assert.True(tests > 0, "no one-character test of a call");
		Assert.True(traces > 0, "no trace number");
	}

	/// <summary>
	/// Every grammar of the repository read over characters, as the strategy census compiles it: printed
	/// with every fact of the ledger found, and none answered twice otherwise.
	/// </summary>
	[Fact]
	public void Every_reader_of_the_repository_prints_from_its_ledger()
	{
		var faults = new System.Collections.Concurrent.ConcurrentBag<string>();
		var sets   = 0;

		System.Threading.Tasks.Parallel.ForEach(
			ExponentialRepetitionTests.Grammars(SourceRoot.Directory).Where(static one => one.Modes.Contains(false)),
			new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 },
			grammar =>
			{
				var (text, options) = Joined(grammar);

				var result = GramCompiler.Compile(text, options);

				// A generator that throws is told as a diagnostic.
				foreach (var told in result.Diagnostics)
					if (told.Id == "GRAM0001")
						faults.Add($"{grammar.Name}: {told.Message}");

				foreach (var machine in result.Plan?.Machines ?? [])
					if (machine.Ledger is { } ledger)
						System.Threading.Interlocked.Add(ref sets, ledger.SetCount);
			});

		TestContext.Current.SendDiagnosticMessage($"{sets} sets");

		Assert.True(sets > 1000, $"only {sets} sets");
		Assert.True(faults.IsEmpty, string.Join("\n", faults.Order(StringComparer.Ordinal)));
	}

	/// <summary>A set the readers name is held by its items with the number the printed refusal passes.</summary>
	[Fact]
	public void A_set_is_held_with_the_number_it_is_printed_by()
	{
		var result = GramCompiler.Compile("A = '(' & A & ')' | 'x'\nparse A", Options());
		var ledger = Reader(result).Ledger!;
		var text   = Text(result);
		var close  = ledger.Sets.Single(static one => one.Items == "\"')'\"").Number;

		Assert.Equal(close, ledger.SetOf("\"')'\""));
		Assert.Contains($"Set_DotGram(ref failure, p, {close})", text, StringComparison.Ordinal);

		// One number a set: the same items are one set wherever the readers name them.
		Assert.Equal(ledger.Sets.Count, ledger.Sets.Select(static one => one.Number).Distinct().Count());
	}

	/// <summary>A run of a rule written where it is called is tested by the rule's body written out.</summary>
	[Fact]
	public void A_test_of_a_rule_written_in_place_is_spelled_out()
	{
		var result = GramCompiler.Compile("Digit = ['0'..'9']\nA = '(' & A & ')' | Digit+\nparse A", Options());
		var reader = Reader(result);
		var tests  = reader.Ledger!.Tests.ToList();

		Assert.Contains(tests, static one => one.Key is Node.Call { Rule.Name: "Digit" } && one.Value == TestSpelling.Expanded);
		Assert.Contains(reader.ReadInPlace!, static rule => rule.Name == "Digit");
		Assert.Contains("c >= '0' && c <= '9'", Text(result), StringComparison.Ordinal);
	}

	/// <summary>
	/// A rule that says its own refusal is entered by its call even where it reads one character: the
	/// refusal is the rule's own words, which any target says, so the plan holds it (not read in place, a
	/// place of its words) and the ledger holds no spelling of a test of it.
	/// </summary>
	[Fact]
	public void A_rule_saying_its_own_refusal_is_the_plans_and_not_the_ledgers()
	{
		var result = GramCompiler.Compile("Digit on fail \"Expected a digit.\" = ['0'..'9']\nA = '(' & A & ')' | Digit+ & ';'\nparse A", Options());
		var reader = Reader(result);

		Assert.DoesNotContain(reader.ReadInPlace!, static rule => rule.Name == "Digit");
		Assert.Contains(reader.Sites!.All(), static one => one.Owner.Name == "Digit");
		Assert.Contains("Expected a digit.", Text(result), StringComparison.Ordinal);
		Assert.DoesNotContain(reader.Ledger!.Tests, static one => one.Key is Node.Call { Rule.Name: "Digit" });
	}

	/// <summary>
	/// A run of a rule meant in place whose body, written out, would pass the ceiling on what is written in
	/// place: still one character to the plan, tested by the distinct tests it reaches, each once.
	/// </summary>
	[Fact]
	public void A_test_past_the_ceiling_is_spelled_by_its_distinct_tests()
	{
		var grammar = new StringBuilder("A0 = 'a' | 'b'\n");

		// Each rule twice the one below it: past the ceiling well before the top, and one character all along.
		for (var i = 1; i <= 15; i++)
			grammar.Append($"A{i} = A{i - 1} | A{i - 1}\n");

		grammar.Append("R = '(' & R & ')' | A15+ & ';'\nparse R\n");

		var result = GramCompiler.Compile(grammar.ToString(), Options());
		var reader = Reader(result);

		Assert.Contains(reader.Ledger!.Tests, static one => one.Key is Node.Call { Rule.Name: "A15" } && one.Value == TestSpelling.Capped);
		Assert.Contains(reader.ReadInPlace!, static rule => rule.Name == "A15");

		// The two characters are one class to the graph: one test, where the body written out would repeat it
		// once for every path down the rules.
		var text = Text(result);

		Assert.Contains("if (!((((c >= 'a' && c <= 'b')))))", text, StringComparison.Ordinal);
		Assert.True(Regex.Count(text, "c >= 'a'") < 100, "the test is written out");
	}

	/// <summary>
	/// A machine's tag and the file's value tables are held as the machine names them: a machine alone in
	/// its file has no tag, one of several is told by its rule.
	/// </summary>
	[Fact]
	public void The_tag_and_the_value_tables_are_held()
	{
		var alone = Reader(GramCompiler.Compile("A : @int = '(' & a: A & ')' => @(a + 1) | 'x' => @(0)\nparse A", Options())).Ledger!;

		Assert.Equal(("", (string?)null), alone.Tag);
		Assert.Equal(["int"], alone.ValueTables);

		var (_, feed) = Snapshots().First(static one => one.Name == "Feed");

		var readers = feed.Plan!.Machines.Where(static one => one.Ledger is not null).ToList();

		Assert.NotEmpty(readers);

		foreach (var reader in readers)
		{
			Assert.NotNull(reader.Ledger!.Tag.Id);
			Assert.EndsWith(reader.Ledger.Tag.Id!, reader.Name, StringComparison.Ordinal);
			Assert.NotEmpty(reader.Ledger.ValueTables);
		}
	}

	/// <summary>A trace build's readers report a rule by the number the file's trace tables give it, in the grammar's order of rules.</summary>
	[Fact]
	public void A_trace_number_is_held_as_the_trace_tables_give_it()
	{
		var options = Options();

		options.Trace = true;

		var result = GramCompiler.Compile("B = 'y'\nA = '(' & A & ')' | 'x' & B\nparse A", options);
		var ledger = Reader(result).Ledger!;
		var rules  = result.Graph!.Rules.ToList();
		var a      = rules.Single(static rule => rule.Name == "A");

		Assert.NotEqual(0, ledger.TraceCount);
		Assert.Equal(rules.IndexOf(a), ledger.TraceOf(a));
		Assert.Contains($"failure.Trace?.Enter({rules.IndexOf(a)}, pos);", Text(result), StringComparison.Ordinal);
	}

	/// <summary>
	/// Whether a machine counts the places it tells the host from where the whole input begins is the plan's,
	/// beside the ledger: a grammar that locates its values and is read a window at a time does, one that is
	/// read whole does not.
	/// </summary>
	[Fact]
	public void Where_places_are_counted_from_is_the_plans()
	{
		var placed = Snapshots().Where(static one => one.Result.Plan!.Machines.Any(static machine => machine.Places)).Select(static one => one.Name).Distinct().ToList();

		Assert.NotEmpty(placed);
		Assert.DoesNotContain("Minimal", placed);

		foreach (var name in placed)
			Assert.True(File.ReadAllText(Path.Combine(SnapshotTests.Directory, name + ".gram.g.cs")).Contains(".Placed(parser.Origin + ", StringComparison.Ordinal), name);
	}

	/// <summary>A fact the ledger does not hold throws where it is asked for, and one fact is never answered two ways.</summary>
	[Fact]
	public void A_fact_the_ledger_does_not_hold_throws()
	{
		var ledger = new CSharpLedger();
		var call   = new Node.Call(new RuleSymbol("A", new GrammarNamespace("", null, isRoot: true), null), []);

		ledger.RecordSet("\"'x'\"", 3);
		ledger.RecordSet("\"'x'\"", 3);
		ledger.RecordTest(call, TestSpelling.Expanded);

		Assert.Throws<InvalidOperationException>(() => ledger.RecordSet("\"'x'\"", 4));
		Assert.Throws<InvalidOperationException>(() => ledger.SetOf("\"'y'\""));
		Assert.Throws<InvalidOperationException>(() => ledger.RecordTest(call, TestSpelling.Capped));
		Assert.Throws<InvalidOperationException>(() => ledger.TestOf(new Node.Call(call.Rule, [])));
		Assert.Throws<InvalidOperationException>(() => ledger.Tag);
		Assert.Throws<InvalidOperationException>(() => ledger.ValueTables);
		Assert.Throws<InvalidOperationException>(() => ledger.TraceOf(call.Rule));

		ledger.Tag = ("", "A");

		Assert.Throws<InvalidOperationException>(() => ledger.Tag = ("", "B"));
		Assert.Equal(3, ledger.SetOf("\"'x'\""));
		Assert.Equal(1, ledger.SetCount);
	}

	/// <summary>
	/// A file whose readers stand beside a jump machine that shares their list of sets: the jump machine's
	/// compilation numbers first, and every set a reader prints is printed by the number its ledger holds.
	/// </summary>
	[Theory]
	[InlineData("Feed")]
	[InlineData("Buffered")]
	public void A_reader_beside_a_jump_machine_prints_the_numbers_its_ledger_holds(string snapshot)
	{
		var (_, result) = Snapshots().First(one => one.Name == snapshot);

		var machines = result.Plan!.Machines;

		Assert.Contains(machines, static one => one.Strategy == ReadingStrategy.Jump);

		var held    = machines.Where(static one => one.Ledger is not null).SelectMany(static one => one.Ledger!.Sets.Select(static set => set.Number)).ToHashSet();
		var printed = new HashSet<int>();

		foreach (var source in result.Sources)
			foreach (var reader in Readers(source.Text))
				foreach (Match number in PrintedSet.Matches(reader))
					foreach (Group group in number.Groups.Values.Skip(1))
						if (group.Success)
							printed.Add(int.Parse(group.Value, System.Globalization.CultureInfo.InvariantCulture));

		Assert.NotEmpty(printed);
		Assert.Empty(printed.Except(held));
	}

	/// <summary>A set's number where a reader passes one: to a refusal, to the accessor, or chosen between two.</summary>
	static readonly Regex PrintedSet = new(
		@"Set_DotGram\(ref failure, p, (\d+)\)|ExpectedSet_DotGram\((\d+)\)|ExpectedSet_DotGram\([^()]*\? (\d+) : (\d+)\)",
		RegexOptions.CultureInvariant);

	/// <summary>The readers' own code in a generated file: each reader struct, from its opening to its closing brace.</summary>
	static IEnumerable<string> Readers(string text)
	{
		var lines = text.Split('\n');

		for (var i = 0; i < lines.Length; i++)
		{
			if (!lines[i].Contains("ref struct Reader_DotGram", StringComparison.Ordinal))
				continue;

			var indent = lines[i][..(lines[i].Length - lines[i].TrimStart().Length)];
			var end    = Array.FindIndex(lines, i + 1, line => line.TrimEnd('\r') == indent + "}");

			yield return string.Join("\n", lines[i..(end < 0 ? lines.Length : end)]);
		}
	}

	/// <summary>Every snapshot compiled as each of its renderings is, by name.</summary>
	static IEnumerable<(string Name, GramCompilation Result)> Snapshots()
	{
		foreach (var name in SnapshotTests.Snapshots.Select(static row => row.Data).Order(StringComparer.Ordinal))
		{
			var text = File.ReadAllText(Path.Combine(SnapshotTests.Directory, name + ".gram"));

			foreach (var (options, _) in SnapshotTests.Renderings(name, text))
				yield return (name, GramCompiler.Compile(text, options));
		}
	}

	/// <summary>A grammar of the census with what it includes joined, as the generator joins it.</summary>
	static (string Text, GramCompilerOptions Options) Joined(ExponentialRepetitionTests.CorpusGrammar grammar)
	{
		var options = Options();
		var text    = grammar.Text;

		options.SettleRunTails = false;

		if (grammar.Included.Count > 0)
		{
			var (joined, map) = GrammarSplice.Join(
				new GrammarSplice.Part(text, null, null),
				[.. grammar.Included.Select(static one => new GrammarSplice.Part(one.Text, one.Name, null))]);

			options.Own  = text.Length;
			options.Cuts = GrammarSplice.Cuts(joined, map.Segments.Skip(1).Select(static one => (one.Start, one.Length)));
			text         = joined;
		}

		return (text, options);
	}

	static MachinePlan Reader(GramCompilation result)
	{
		Assert.False(result.HasErrors, string.Join("\n", result.Diagnostics));

		return result.Plan!.Machines.Single(static one => one.Strategy == ReadingStrategy.Reader);
	}

	static string Text(GramCompilation result)
	{
		return string.Join("\n", result.Sources.Select(static source => source.Text));
	}

	static GramCompilerOptions Options()
	{
		return new GramCompilerOptions
		{
			ClassName      = "Grammar",
			CSharpScanner  = RoslynCSharpScanner.Instance,
			SymbolResolver = PermissiveSymbolResolver.Instance,
		};
	}
}
