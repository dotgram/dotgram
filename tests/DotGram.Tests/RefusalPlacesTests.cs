using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DotGram.Generation;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;

using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The facts of a grammar's places that every machine words a refusal by (<see cref="Machine.RefusalPlaces"/>), held to
/// the diagnostic model and to themselves: the numbers are the model's walk of each publication, and no order of files,
/// trees or attributes moves them; the spacing of a place, the rules that begin nothing, which calls open a lexeme's scope
/// and what a stopped repetition's next turn records are what the model reads them as.
/// </summary>
[Collection(typeof(RefusalParityTests.WebGraphReaders))]
public sealed class RefusalPlacesTests
{
	static RefusalPlaces Places(RecognitionGraph graph)
	{
		return new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings()).RefusalPlaces();
	}

	/// <summary>
	/// Every grammar of the repository read over characters: each publication numbers its places as the model's walk does,
	/// every place is spacing where the model says what it names is, and the rules that can begin nothing are the model's.
	/// </summary>
	[Fact]
	public void Every_grammar_numbers_its_places_as_the_model_walks_them()
	{
		var wrong = new List<string>();
		var told  = 0;

		foreach (var grammar in ExponentialRepetitionTests.Grammars(Path.Combine(SourceRoot.Directory, "src")))
		{
			if (!grammar.Modes.Contains(false))
				continue;

			var graph   = ExponentialRepetitionTests.Built(grammar, lexical: false, out _);
			var places  = Places(graph);
			var lexemes = DiagnosticModel.Lexemes.Of(graph);

			foreach (var publication in graph.Publications)
			{
				var walked  = DiagnosticModel.Places(graph, publication.Rule);
				var numbers = places.Numbers[publication];

				told++;

				foreach (var (node, number) in walked)
				{
					var place = places.Of(graph, node);

					if (place is null)
						wrong.Add($"{grammar.Name} {publication.MethodName}: {node} is no place");
					else if (numbers[place.ID] != number)
						wrong.Add($"{grammar.Name} {publication.MethodName}: {node} is {numbers[place.ID]}, the model's walk {number}");
				}

				// Besides the places the walk meets, a publication numbers the end of the input wanted after its rule, the
				// entry's call of a rule with words of its own and the place that names nothing, after every walked place.
				var met     = walked.Keys.Select(node => places.Of(graph, node)?.ID ?? -1).ToHashSet();
				var reached = Enumerable.Range(1, numbers.Count - 1)
					.Where(id => numbers[id] >= 0 && id != places.Nameless.ID && !places.Tops.Values.Any(top => top.ID == id))
					.ToHashSet();

				if (!reached.SetEquals(met))
					wrong.Add($"{grammar.Name} {publication.MethodName}: numbered and not met {string.Join(", ", reached.Except(met))}; met and not numbered {string.Join(", ", met.Except(reached))}");
			}

			foreach (var place in places.Places.Skip(1))
			{
				var spacing = place.Node switch
				{
					Node.Literal literal                                       => DiagnosticModel.Lexemes.Spacing(literal),
					Node.Element element                                       => DiagnosticModel.Lexemes.Spacing(element),
					Node.Call(var called, _) when place.Kind == RefusalPlaceKind.Lexeme => lexemes.Spaces(called),
					_                                                          => false,
				};

				if (spacing != place.Spacing)
					wrong.Add($"{grammar.Name}: {place.Node} spacing {place.Spacing}, the model {spacing}");
			}

			foreach (var rule in graph.Bodies.Keys)
				if (lexemes.Empty(rule) != places.BeginNothing.Contains(rule))
					wrong.Add($"{grammar.Name}: {rule.Name} begins nothing: {places.BeginNothing.Contains(rule)}, the model {lexemes.Empty(rule)}");

			if (wrong.Count > 40)
				break;
		}

		Assert.True(told > 0);
		Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(40)));
	}

	/// <summary>Two compilations of each grammar of the web package give its places the same identities and every publication the same numbers.</summary>
	[Fact]
	public void Two_compilations_agree_on_every_place()
	{
		foreach (var grammar in ExponentialRepetitionTests.Grammars(Path.Combine(SourceRoot.Directory, "src", "DotGram.Web")))
		{
			if (!grammar.Modes.Contains(false))
				continue;

			var one = Fingerprint(ExponentialRepetitionTests.Built(grammar, lexical: false, out _));
			var two = Fingerprint(ExponentialRepetitionTests.Built(grammar, lexical: false, out _));

			Assert.Equal(one, two);
		}
	}

	/// <summary>
	/// Every grammar of the repository read over characters, settled as the generator compiles it (rules copied where a
	/// call is settled in place) and as it is written: the same places, the same numbers and the same scope marks, every
	/// settled copy standing for the place it was copied from.
	/// </summary>
	[Fact]
	public void Settled_copies_keep_the_places_of_what_they_were_copied_from()
	{
		var settledAny = 0;

		foreach (var grammar in ExponentialRepetitionTests.Grammars(Path.Combine(SourceRoot.Directory, "src")))
		{
			if (!grammar.Modes.Contains(false))
				continue;

			var written = ExponentialRepetitionTests.Built(grammar, lexical: false, out _);
			var settled = ExponentialRepetitionTests.Built(grammar, lexical: false, out _, settle: true);

			settledAny += settled.SettledNodes.Count;

			Assert.Equal(Fingerprint(written), Fingerprint(settled));
			Assert.Equal(Marks(written), Marks(settled));
		}

		Assert.True(settledAny > 0, "no grammar settled a copy");

		static List<string> Marks(RecognitionGraph graph)
		{
			var places = Places(graph);

			return [.. places.Scopes
				.Where(one => places.Of(graph, one.Key) is not null)
				.Select(one => AsWritten($"{places.Of(graph, one.Key)!.ID} {one.Key} {one.Value}"))
				.Order(StringComparer.Ordinal)];
		}
	}

	/// <summary>
	/// The rules that can begin nothing, worked out over repetitions nested ever deeper (each turn a literal, then a
	/// repetition, then a literal): the steps grow as the grammar does, twice as many for twice as deep, and not as
	/// the turns a repetition is asked for to the power of how deeply they nest. Up to thirty-two deep: a grammar nested
	/// further is refused by the grammar's own parser (GRAM2011), and its steps would say nothing of the walk.
	/// </summary>
	[Theory]
	[InlineData("*")]
	[InlineData("+")]
	public void Working_out_what_begins_nothing_is_linear_in_how_deeply_repetitions_nest(string repetition)
	{
		var steps = new List<(int Depth, long Steps)>();

		for (var depth = 2; depth <= 32; depth *= 2)
		{
			var text = new System.Text.StringBuilder("Row = ");

			for (var i = 0; i < depth; i++)
				text.Append("('a' & (");

			text.Append("'b'");

			for (var i = 0; i < depth; i++)
				text.Append(")").Append(repetition).Append(" & 'c')");

			steps.Add((depth, Places(RefusalRecorderTests.Graph(text + "\nparse Row")).BeginNothingSteps));

			// Held as each depth is read, so that work that grows faster stops the ladder before the next, deeper rung.
			if (steps.Count > 1)
				Assert.True(
					steps[^1].Steps <= steps[^2].Steps * 5 / 2,
					$"{steps[^1].Steps} steps at depth {steps[^1].Depth}, {steps[^2].Steps} at {steps[^2].Depth}");
		}
	}

	/// <summary>
	/// The calls a machine does not read through a call of their own, over a spread of the web package's inputs and the
	/// pinned rows: the calls of rules it writes in place (inlined), the calls it reads with a scan, and the calls in a
	/// publication it lowers to one flat method. Each such call the model reads as a lexeme's carries the scope mark the
	/// model reads it with: the marks are the graph's, and inlining, scanning and lowering read the same nodes.
	/// </summary>
	/// <remarks>
	/// That the record sites a machine writes for these calls carry the mark is the machine's to show, where it records
	/// through the shared recorder.
	/// </remarks>
	[Fact]
	public void A_scope_mark_stands_on_every_call_a_machine_inlines_scans_or_lowers()
	{
		var wrong = new HashSet<string>(StringComparer.Ordinal);
		var asked = new Dictionary<string, int>(StringComparer.Ordinal) { ["inlined"] = 0, ["scanned"] = 0, ["lowered"] = 0 };

		var readings = RefusalParity.Web
			.Select(static entry => (entry.File, Graph: RefusalParityTests.WebGraph(entry.File), entry.Method, Inputs: RefusalParityCorpus.Spread(RefusalParity.Inputs(entry.Seeds, 5000), 300)))
			.Concat(RefusalParityRowsTests.Rows.Select(static row => (File: row.Key, Graph: RefusalRecorderTests.Graph(row.Value.Grammar), row.Value.Method, Inputs: (IReadOnlyList<string>)[row.Value.Input])));

		foreach (var (file, graph, method, inputs) in readings)
		{
			var machine = new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings());
			var places  = machine.RefusalPlaces();
			var inPlace = ExecutionPlan.Of(graph).WrittenInPlace;
			var rule    = RefusalParity.Published(graph, method);
			var lowered = machine.CanLower(rule, whole: true) || machine.CanLowerValued(rule, whole: true);

			foreach (var input in inputs)
			{
				DiagnosticModel.Answer model;

				try
				{
					model = DiagnosticModel.Read(graph, rule, input, guardsHold: true);
				}
				catch (DiagnosticModel.CannotInterpret)
				{
					continue;
				}

				foreach (var (call, opened) in model.Calls)
				{
					var called = ((Node.Call)call).Rule;
					var how    = new List<string>();

					if (inPlace.Contains(called))
						how.Add("inlined");

					if (machine.ScansFirst(called))
						how.Add("scanned");

					if (lowered)
						how.Add("lowered");

					var mark = places.Scopes.TryGetValue(graph.Original(call), out var told) ? told : LexemeScope.None;

					foreach (var one in how)
					{
						asked[one]++;

						if (mark != LexemeScope.Both && mark != (opened ? LexemeScope.Opens : LexemeScope.Nested))
							wrong.Add($"{file}: {one} {call} {(opened ? "opened" : "opened no")} scope, the mark is {mark}");
					}
				}
			}
		}

		TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", asked.Select(static one => $"{one.Key} {one.Value}")));

		Assert.All(asked, static one => Assert.True(one.Value > 0, $"no call {one.Key}"));
		Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(40)));
	}

	/// <summary>
	/// A publication whose rules come from an included grammar and from the grammar of the class its host derives from,
	/// compiled with its files, its trees and its attributes listed in one order and then in the other: the same places,
	/// the same numbers.
	/// </summary>
	[Fact]
	public void The_order_of_files_and_attributes_moves_no_number()
	{
		string[] trees =
		[
			"""
			[DotGram.Gram("Word = ['a'..'z']+\nSep = ',' | ';'")]
			public partial class Lexemes { }
			""",
			"""
			[DotGram.Gram("Digit = ['0'..'9']\nNumber = Digit+ & ('.' & Digit+)?")]
			public partial class Numbers { }
			""",
			"""
			[DotGram.Gram("Quote = '\"'\nQuoted = Quote & ['a'..'z' | ' ']* & Quote")]
			public partial class Quotes { }
			""",
			"""
			[DotGram.GramInclude(typeof(Numbers))]
			[DotGram.GramInclude(typeof(Quotes))]
			[DotGram.Gram("using Lexemes;\nusing Numbers;\nusing Quotes;\nItem = Quoted | Number | Word\nList = Item & (Sep & Item)*\nparse List")]
			public partial class Reader : Lexemes { }
			""",
		];

		var forward = Fingerprint(ReaderGraph(trees));
		var swapped = trees[3]
			.Replace("typeof(Numbers))]", "typeof(@))]", StringComparison.Ordinal)
			.Replace("typeof(Quotes))]", "typeof(Numbers))]", StringComparison.Ordinal)
			.Replace("typeof(@))]", "typeof(Quotes))]", StringComparison.Ordinal);
		var reverse = Fingerprint(ReaderGraph([swapped, trees[2], trees[1], trees[0]]));

		Assert.NotEqual(trees[3], swapped);
		Assert.NotEmpty(forward);
		Assert.Equal(forward, reverse);
	}

	/// <summary>The graph the generator compiles the host <c>Reader</c> to, its sources given as syntax trees in the order given.</summary>
	static RecognitionGraph ReaderGraph(IReadOnlyList<string> sources)
	{
		var parse       = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var compilation = CSharpCompilation.Create(
			"DotGram.Tests.RefusalPlaces",
			[.. sources.Select((source, at) => CSharpSyntaxTree.ParseText(source, parse, $"Tree{at}.cs"))],
			EmittedCode.References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		RecognitionGraph? graph = null;

		var probe  = new GramGenerator.Probe(null, (options, compiled) =>
		{
			if (options.ClassName == "Reader")
				graph = compiled.Graph;
		});
		var before = GramGenerator.Probing.Value;

		GramGenerator.Probing.Value = probe;

		try
		{
			CSharpGeneratorDriver
				.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parse)
				.RunGeneratorsAndUpdateCompilation(compilation, out _, out var generated, TestContext.Current.CancellationToken);

			Assert.DoesNotContain(generated, static one => one.Severity == DiagnosticSeverity.Error);
		}
		finally
		{
			GramGenerator.Probing.Value = before;
		}

		return graph ?? throw new InvalidOperationException("the host was not compiled");
	}

	/// <summary>
	/// Each publication's places in the order of its numbers, each said by its kind, what it names and its node as written,
	/// and the places by identity: what two compilations of one grammar must agree on.
	/// </summary>
	static List<string> Fingerprint(RecognitionGraph graph)
	{
		var places = Places(graph);
		var lines  = new List<string>();

		foreach (var place in places.Places)
			lines.Add($"{place.ID} {Said(place)}");

		foreach (var (publication, numbers) in places.Numbers.OrderBy(static one => one.Key.MethodName, StringComparer.Ordinal))
			lines.Add(publication.MethodName + ": " + string.Join(", ", places.Places
				.Where(place => numbers[place.ID] >= 0)
				.OrderBy(place => numbers[place.ID])
				.Select(Said)));

		return lines;

		static string Said(RefusalPlace place)
		{
			return AsWritten($"{place.Kind} [{string.Join(" | ", place.Items)}] {place.Node}{(place.Spacing ? " spacing" : "")}");
		}
	}

	/// <summary>
	/// A place as written: a call retargeted to a settled copy of a rule names the copy, and is the call of the rule
	/// it was copied from.
	/// </summary>
	static string AsWritten(string said)
	{
		return System.Text.RegularExpressions.Regex.Replace(said, @"_Settled(_[0-9]+)?\b", "");
	}

	/// <summary>Two publications of one grammar that reach a shared rule in another order each number it by their own walk.</summary>
	[Fact]
	public void Two_publications_number_a_shared_rule_by_their_own_walk()
	{
		var graph  = RefusalRecorderTests.Graph("""
			A = 'a'
			B = 'b'
			P = A & B
			Q = B & A
			parse P
			parse Q
			""");
		var places = Places(graph);
		var a      = places.Places.Single(static one => one.Node is Node.Literal { Text: "a" });
		var b      = places.Places.Single(static one => one.Node is Node.Literal { Text: "b" });
		var p      = places.Numbers[graph.Publications.Single(static one => one.MethodName == "ParseP")];
		var q      = places.Numbers[graph.Publications.Single(static one => one.MethodName == "ParseQ")];

		Assert.True(p[a.ID] < p[b.ID], "P reaches A first");
		Assert.True(q[b.ID] < q[a.ID], "Q reaches B first");
	}

	/// <summary>
	/// The spacing of the web package's places: the runs of spaces and tabs the HTTP grammar reads between its items are
	/// spacing, a token is not, and nothing spacing names anything but spaces, tabs and line breaks.
	/// </summary>
	[Fact]
	public void The_web_grammars_spacing_is_their_whitespace_and_nothing_else()
	{
		var http   = Places(RefusalParityTests.WebGraph("Rfc9110"));
		var mail   = Places(RefusalParityTests.WebGraph("Rfc5322"));
		var spaced = http.Places.Concat(mail.Places).Where(static one => one.Spacing).ToList();

		Assert.Contains(http.Places, static one => one.Spacing && one.Kind == RefusalPlaceKind.Class && one.Items.SequenceEqual(["['\\t' | ' ']"]));
		Assert.Contains(mail.Places, static one => one.Spacing && one.Kind == RefusalPlaceKind.Lexeme && one.Items.SequenceEqual(["Wsp"]));
		Assert.Contains(http.Places, static one => !one.Spacing && one.Kind == RefusalPlaceKind.Lexeme && one.Items.SequenceEqual(["Token"]));
		Assert.All(spaced, static one => Assert.True(
			one.Node switch
			{
				Node.Literal literal => literal.Text.All(static c => c is ' ' or '\t' or '\r' or '\n'),
				Node.Element element => element.Ranges.All(static range => range.From is ' ' or '\t' or '\r' or '\n' && range.To is ' ' or '\t' or '\r' or '\n'),
				_                    => one.Kind == RefusalPlaceKind.Lexeme,
			},
			$"{one.Node} is said as spacing"));
	}

	/// <summary>
	/// Which calls open a lexeme's scope: the outermost call of a lexeme does, one inside a lexeme does not, and a call met
	/// both ways is said so.
	/// </summary>
	[Fact]
	public void A_call_opens_a_lexeme_s_scope_where_no_lexeme_is_around_it()
	{
		var graph  = RefusalRecorderTests.Graph("""
			trivia  = [' ']*
			Digit   = ['0'..'9']
			Digits  = Digit+
			Version = Digits ~ '.' ~ Digits
			Word    = ['a'..'z']+
			Opt     = Word?
			Shout   = Opt ~ '!'
			Row     = 'v' & Version & Opt & Shout & ';'
			parse Row
			""");
		var places = Places(graph);

		LexemeScope Of(string caller, string called)
		{
			var marks = NodeWalk.Descendants(graph.Bodies.Single(one => one.Key.Name == caller).Value)
				.OfType<Node.Call>()
				.Where(call => call.Rule.Name == called)
				.Select(call => places.Scopes.TryGetValue(call, out var mark) ? mark : LexemeScope.None)
				.Distinct()
				.ToList();

			return Assert.Single(marks);
		}

		Assert.Equal(LexemeScope.Opens, Of("Row", "Version"));
		Assert.Equal(LexemeScope.Nested, Of("Version", "Digits"));
		Assert.Equal(LexemeScope.Opens, Of("Row", "Shout"));

		// `Opt` is no lexeme (it can match nothing): its call of `Word` is outermost from the row and inside `Shout`.
		Assert.Equal(LexemeScope.Both, Of("Opt", "Word"));
	}

	/// <summary>What a stopped repetition's next turn records, as the pinned shapes write it.</summary>
	[Theory]
	[InlineData("Row = 'a' & ['0'..'9']* & ';'", "Class ['0'..'9']")]
	[InlineData("Digit = ['0'..'9']\nRow = 'a' & Digit* & ';'", "Lexeme Digit")]
	[InlineData("Row = 'a' & ('x' | \"yz\")* & ';'", "Literal 'x', Literal \"yz\"")]
	[InlineData("Path = ('/' & ['a'..'z']*)*\nRow = 'h' & Path", "Literal '/'")]
	[InlineData("Row = 'a' & (?='b' & ['a'..'z'])* & ';'", "Literal 'b', Class ['a'..'z']")]
	[InlineData("Row = (?!\"ab\" & ['a'..'z'])* & \"ab\" & ';'", "Silent ?!\"ab\", Class ['a'..'z']")]
	public void A_stopped_repetition_records_what_its_next_turn_would_take(string grammar, string next)
	{
		var graph  = RefusalRecorderTests.Graph(grammar + "\nparse Row");
		var places = Places(graph);
		var row    = graph.Bodies.Single(static one => one.Key.Name == "Row").Value;
		var turn   = NodeWalk.Descendants(row).Concat(graph.Bodies.Where(static one => one.Key.Name == "Path").SelectMany(static one => NodeWalk.Descendants(one.Value)))
			.First(static node => node is Node.Repeat { Max: null });

		Assert.Equal(next, string.Join(", ", places.NextTurns[graph.Original(turn)].Select(static one => $"{one.Kind} {one.Node}")));
	}

	/// <summary>
	/// A spread of the web package's inputs, every publication, read by the model: every call it made of a lexeme opened a
	/// scope where the facts say it does, and every record of a stopped repetition's next turn made where the turn began is
	/// one of the places the facts give that repetition.
	/// </summary>
	[Fact]
	public void The_scopes_and_the_next_turns_are_what_the_model_reads_on_the_web_inputs()
	{
		var wrong = new HashSet<string>(StringComparer.Ordinal);
		var asked = 0;

		foreach (var entry in RefusalParity.Web)
		{
			var graph  = RefusalParityTests.WebGraph(entry.File);
			var places = Places(graph);
			var rule   = RefusalParity.Published(graph, entry.Method);

			foreach (var input in RefusalParityCorpus.Spread(RefusalParity.Inputs(entry.Seeds, 5000), 300))
			{
				DiagnosticModel.Answer model;

				try
				{
					model = DiagnosticModel.Read(graph, rule, input, guardsHold: true);
				}
				catch (DiagnosticModel.CannotInterpret)
				{
					continue;
				}

				foreach (var (call, opened) in model.Calls)
				{
					asked++;

					var mark = places.Scopes.TryGetValue(graph.Original(call), out var told) ? told : LexemeScope.None;

					if (mark != LexemeScope.Both && mark != (opened ? LexemeScope.Opens : LexemeScope.Nested))
						wrong.Add($"{entry.File}: {call} {(opened ? "opened" : "opened no")} scope, the facts say {mark}");
				}

				foreach (var record in model.Records)
				{
					if (record is not { Stopped: { } stopped, Fate: DiagnosticModel.Fate.Alive, Place: { } place } || record.Position != record.TurnAt)
						continue;

					asked++;

					if (!Within(graph, places.NextTurns[graph.Original(stopped)], graph.Original(place)))
						wrong.Add($"{entry.File}: the next turn of {stopped} recorded {place}, which the facts do not give it");
				}
			}
		}

		Assert.True(asked > 0);
		Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(40)));
	}

	/// <summary>
	/// Whether a record the model made of <paramref name="place"/> is one of <paramref name="given"/>: the place itself, or
	/// one inside a lexeme given by its call, which the model may keep where a machine records the lexeme's call (a lexeme
	/// that is one class is said as the class either way).
	/// </summary>
	static bool Within(RecognitionGraph graph, IReadOnlyList<RefusalPlace> given, Node place)
	{
		var inside  = new HashSet<Node>(NodeIdentity.Instance);
		var entered = new HashSet<RuleSymbol>();

		foreach (var one in given)
		{
			if (one.Node is not null && ReferenceEquals(graph.Original(one.Node), place))
				return true;

			if (one is { Kind: RefusalPlaceKind.Lexeme, Node: Node.Call(var called, _) })
				Enter(called);
		}

		return inside.Contains(place);

		void Enter(RuleSymbol rule)
		{
			if (!entered.Add(rule) || !graph.Bodies.TryGetValue(rule, out var body))
				return;

			foreach (var node in NodeWalk.Descendants(body))
			{
				inside.Add(graph.Original(node));

				if (node is Node.Call(var called, _))
					Enter(called);
			}
		}
	}

	/// <summary>
	/// What decides how a parser holds a publication's numbers, for the web and the SQL grammars as they ship: how many
	/// places a grammar has, how many publications, how many places more than one of them reaches, how many of those they
	/// number apart, how many pairs of shared places two publications order the other way round, and how many calls open a
	/// lexeme's scope on one path and not on another. Written to <c>CENSUS_REPORT</c> where it is set
	/// (<c>refusal-places.tsv</c>).
	/// </summary>
	[Fact]
	public void What_decides_how_a_parser_holds_its_numbers()
	{
		var lines = new List<string> { "grammar\tread\tplaces\tpublications\tshared\tnumbered apart\tpairs ordered apart\tcalls opening on some paths" };
		var asked = DotGram.Tests.RefusalParity.ReportDirectory() is null
			? new[] { Path.Combine("src", "DotGram.Web") }
			: new[] { Path.Combine("src", "DotGram.Web"), Path.Combine("src", "DotGram.Sql") };

		foreach (var directory in asked)
			foreach (var grammar in ExponentialRepetitionTests.Grammars(Path.Combine(SourceRoot.Directory, directory)))
			{
				var lexical = !grammar.Modes.Contains(false);
				var graph   = ExponentialRepetitionTests.Built(grammar, lexical, out _);
				var places  = Places(graph);
				var numbers = places.Numbers.Values.ToList();
				var shared  = places.Places.Skip(1).Where(place => numbers.Count(one => one[place.ID] >= 0) > 1).ToList();
				var apart   = shared.Count(place => numbers.Where(one => one[place.ID] >= 0).Select(one => one[place.ID]).Distinct().Count() > 1);
				var flipped = 0L;

				for (var i = 0; i < numbers.Count; i++)
					for (var j = i + 1; j < numbers.Count; j++)
					{
						var first  = numbers[i];
						var second = numbers[j];
						var both   = shared
							.Where(place => first[place.ID] >= 0 && second[place.ID] >= 0).OrderBy(place => first[place.ID]).Select(place => second[place.ID]).ToArray();

						flipped += Inversions(both);
					}

				var opening = places.Scopes.Values.Count(static one => one == LexemeScope.Both);

				lines.Add($"{grammar.Name}\t{(lexical ? "tokens" : "characters")}\t{places.Places.Count - 1}\t{numbers.Count}\t{shared.Count}\t{apart}\t{flipped}\t{opening}");
			}

		if (DotGram.Tests.RefusalParity.ReportDirectory() is { } report)
			File.WriteAllLines(Path.Combine(report, "refusal-places.tsv"), lines);

		foreach (var line in lines)
			TestContext.Current.TestOutputHelper?.WriteLine(line);

		Assert.True(lines.Count > 1);
	}

	/// <summary>How many pairs of a sequence stand the other way round: a merge sort's count.</summary>
	static long Inversions(int[] values)
	{
		if (values.Length < 2)
			return 0;

		var middle = values.Length / 2;
		var left   = values[..middle];
		var right  = values[middle..];
		var count  = Inversions(left) + Inversions(right);

		for (int i = 0, j = 0, k = 0; k < values.Length; k++)
		{
			if (j >= right.Length || i < left.Length && left[i] <= right[j])
				values[k] = left[i++];
			else
			{
				values[k] = right[j++];
				count += left.Length - i;
			}
		}

		return count;
	}
}
