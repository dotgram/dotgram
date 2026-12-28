using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What each place of a reader records where it refuses, as the planning stage says it: every place
/// the readers print has its answer in the plan, a settled copy's places are its rule's, and a place
/// the plan has no answer for, or two answers, throws.
/// </summary>
public class RecordSiteTests
{
	/// <summary>
	/// The readers of every snapshot, in every rendering, ask the plan what each place records, and the
	/// plan has an answer for each: a place it did not answer throws while printing, which no snapshot
	/// does. Held here by the count of places of each kind.
	/// </summary>
	[Fact]
	public void The_plan_says_what_every_place_of_the_snapshot_readers_records()
	{
		var kinds = new SortedDictionary<string, int>(StringComparer.Ordinal);

		// Every place is said again where it is printed, and held to the plan's: no answer depends on what the key does not hold.
		RecordSites.CheckedWhilePrinting = true;

		try
		{
			foreach (var plan in Plans())
				foreach (var machine in plan.Machines)
				{
					Assert.Equal(machine.Strategy == ReadingStrategy.Reader, machine.Sites is not null);
					Assert.Equal(machine.Strategy == ReadingStrategy.Reader, machine.ReadInPlace is not null);

					if (machine.Sites is { } sites)
						foreach (var (_, _, _, site) in sites.All())
							kinds[site.GetType().Name] = kinds.TryGetValue(site.GetType().Name, out var count) ? count + 1 : 1;
				}
		}
		finally
		{
			RecordSites.CheckedWhilePrinting = false;
		}

		Assert.Equal(ExpectedKinds, string.Join(", ", kinds.Select(static one => $"{one.Key} {one.Value}")));
	}

	/// <summary>
	/// Every grammar of the repository, with what it includes, compiled for the reader in one way of reading: over
	/// characters, over kinds, or over a buffer of bytes. Printed without a place the plan did not answer, with no place
	/// answered twice otherwise, and with every place standing at places of the grammar's refusal facts — but the calls
	/// said to name none: a call the engine scans first, which gives back what it recorded.
	/// </summary>
	[Theory]
	[InlineData("characters")]
	[InlineData("kinds")]
	[InlineData("bytes")]
	public void Every_reader_of_the_repository_finds_its_places_in_the_plan(string mode)
	{
		var faults   = new System.Collections.Concurrent.ConcurrentBag<string>();
		var places   = 0;
		var compiled = 0;
		var lexical  = mode == "kinds";
		var bytes    = mode == "bytes";

		System.Threading.Tasks.Parallel.ForEach(
			ExponentialRepetitionTests.Grammars(SourceRoot.Directory).Where(one => one.Modes.Contains(lexical)),
			grammar =>
			{
				// And each place said again where it is printed, held to the plan's (RecordSites.CheckedWhilePrinting),
				// each with the places of the refusal facts that would name it, which only the walk of the publications made.
				RecordSites.CheckedWhilePrinting = true;
				DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting = true;

				try
				{
					var options = Options(settle: true);

					options.Lexical       = lexical;
					options.BufferedInput = bytes;
					options.BufferedBytes = bytes;

					var text = grammar.Text;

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

					// A generator that throws is told as a diagnostic.
					foreach (var told in result.Diagnostics)
						if (told.Message.Contains("A place of '", StringComparison.Ordinal) || told.Message.Contains("no publication's walk", StringComparison.Ordinal))
							faults.Add($"{grammar.Name}: {told.Message}");

					foreach (var machine in result.Plan?.Machines ?? [])
						if (machine.Sites is { } sites)
							System.Threading.Interlocked.Add(ref places, sites.Count);

					System.Threading.Interlocked.Increment(ref compiled);
				}
				catch (InvalidOperationException error) when (error.Message.Contains("A place of '", StringComparison.Ordinal) || error.Message.Contains("no publication's walk", StringComparison.Ordinal))
				{
					faults.Add($"{grammar.Name}: {error.Message}");
				}
				finally
				{
					RecordSites.CheckedWhilePrinting = false;
					DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting = false;
				}
			});

		TestContext.Current.SendDiagnosticMessage($"{mode}: {compiled} grammars, {places} places");

		Assert.True(compiled > 10, $"only {compiled} grammars");
		Assert.True(places > 1000, $"only {places} places");
		Assert.True(faults.IsEmpty, string.Join("\n", faults.Order(StringComparer.Ordinal)));
	}

	/// <summary>
	/// A grammar whose run-ending rule gets a settled copy: the plan's places are keyed by the rule the
	/// copy was made from and by its nodes, so that no place names the copy or a node of it, and the
	/// copy's places are the rule's own places.
	/// </summary>
	[Fact]
	public void A_settled_copy_and_its_rule_share_their_places()
	{
		var result = GramCompiler.Compile(Settling, Options(settle: true));
		var graph  = result.Graph!;

		Assert.NotEmpty(graph.Settled);

		var copies = graph.Settled.Keys.ToHashSet();
		var copied = NodeWalk.ByIdentity(copies.SelectMany(copy => NodeWalk.Descendants(graph.Bodies[copy])));
		var sites  = result.Plan!.Machines.Single(static one => one.Sites is not null).Sites!.All().ToList();

		Assert.DoesNotContain(sites, site => copies.Contains(site.Owner));
		Assert.DoesNotContain(sites, site => copied.Contains(site.Node));

		// The places the copies stand at are the rule's: the same keys without the copies.
		var plain = GramCompiler.Compile(Settling, Options(settle: false));

		Assert.Equal(Keys(plain.Plan!.Machines.Single(static one => one.Sites is not null).Sites!.All(), plain.Graph!), Keys(sites, graph));
	}

	/// <summary>
	/// A count of a text owes its turns below the fewest: where its door shuts there, what a turn begins with is said
	/// by the door itself, and the refusal where the count's bounds cross is a place of its own. Both used to be one
	/// place said two ways, and the grammar did not compile.
	/// </summary>
	[Theory]
	[InlineData("R = $q: 'a'* & '-' & \"xy\"{#q}\nparse R")]
	[InlineData("R = $q: 'a'* & '-' & $r: 'c'* & '-' & \"xy\"{#q,#r}\nparse R")]
	public void A_count_says_its_owed_turn_at_its_door(string grammar)
	{
		var result = GramCompiler.Compile(grammar, Options(settle: true));

		Assert.False(result.HasErrors, string.Join("\n", result.Diagnostics));

		var sites = result.Plan!.Machines.Single(static one => one.Sites is not null).Sites!.All().Select(static one => one.Site).ToList();

		Assert.Contains(sites, static site => site is DoorSite { Items: ["\"xy\""] });
	}

	/// <summary>
	/// The literals that end a choice are a run only where what follows cannot begin with what the longer goes on
	/// with: <c>'b' &amp; 'x' | 'b'</c> before something that may begin with <c>x</c> is no run, and at the end it is one.
	/// A rule written into two places of one reader is both, and its literal is a member of the run in one place and
	/// stands alone in the other: two places, each said once, where they were one place said two ways and the
	/// generator threw.
	/// </summary>
	[Theory]
	[InlineData("R1 = 'x' & (R1)? | 'b' & 'x' | 'b'\nR4 = R1 & R1\nS = R4\nparse S")]
	[InlineData("R0 = 'x'\nR2 = 'a' & 'a' | 'a' | 'b' & R3\nR3 = (R2 & 'b')?\nS = R2 & R0 & (R2)*\nparse S")]
	[InlineData("R0 = 'x' & 'x' | 'x'\nR2 = R5\nR5 = R0 | R0 & (R5)?\nS = R5 & R2\nparse S")]
	[InlineData("R1 = R2\nR2 = 'b'\nR3 = 'b' & (R3 & 'x')? | 'a' & 'x' | 'a'\nR4 = R3\nS = (R1 & R4)*\nparse S")]
	public void A_literal_is_a_member_of_a_run_in_one_place_and_alone_in_another(string grammar)
	{
		RecordSites.CheckedWhilePrinting = true;

		try
		{
			var result = GramCompiler.Compile(grammar, Options(settle: true));

			Assert.False(result.HasErrors, string.Join("\n", result.Diagnostics));

			var sites   = result.Plan!.Machines.Single(static one => one.Sites is not null).Sites!.All().ToList();
			var members = sites.Where(static one => one.Site is RunMemberSite).ToList();

			Assert.NotEmpty(members);
			Assert.All(members, static one => Assert.False(one.Site.Records));
			Assert.Contains(sites, site => site.Site is TerminalSite && members.Any(member => ReferenceEquals(member.Node, site.Node) && ReferenceEquals(member.Owner, site.Owner)));
		}
		finally
		{
			RecordSites.CheckedWhilePrinting = false;
		}

		// And the reader reads what the engine reads: every text over the grammar's letters up to six of them.
		var reader = EmittedCode.Compile(Assert.Single(GramCompiler.Compile(grammar, Options(settle: true)).Sources).Text);
		var engine = EmittedCode.Compile(Assert.Single(GramCompiler.Compile(grammar, Options(settle: true, direct: false)).Sources).Text);
		var texts  = new List<string> { "" };

		for (var at = 0; at < texts.Count && texts[at].Length < 6; at++)
			foreach (var letter in "abx")
				texts.Add(texts[at] + letter);

		foreach (var text in texts)
			Assert.True(
				EmittedCode.Match(reader, "Grammar", "TryParseS", text).IsSuccess == EmittedCode.Match(engine, "Grammar", "TryParseS", text).IsSuccess,
				$"'{text}': the reader and the engine disagree");
	}

	/// <summary>
	/// A choice that keeps a way and ends in literals, read with two continuations — a settled copy, where what follows
	/// lets the literals be a run, and the rule's own reader, where it does not: the literal read as one of the run and
	/// read on its own are two places, and both are held. The same class as the theory above, reached through a settled
	/// copy; the first row is the grammar the generator was found throwing on.
	/// </summary>
	[Theory]
	[InlineData("Start = '(' & Start & \"ab\"i* & '(' | R & R | \"ba\" | 'b'\nR = ('c'+)+\nparse Start")]
	[InlineData("Start = '(' & Start & 'a' & ')' | R & R | \"ba\" | 'b'\nR = 'c'+\nparse Start")]
	[InlineData("Start = '(' & Start & 'a' & ')' | R & R | \"bca\" | \"bc\" | 'b'\nR = 'c'+\nparse Start")]
	public void A_literal_of_a_run_and_on_its_own_are_two_places(string grammar)
	{
		// Every place said again where it is printed, held to the plan's.
		RecordSites.CheckedWhilePrinting = true;

		try
		{
			var result = GramCompiler.Compile(grammar, Options(settle: true));

			Assert.False(result.HasErrors, string.Join("\n", result.Diagnostics));

			var sites = result.Plan!.Machines.Single(static one => one.Sites is not null).Sites!.All().ToList();

			Assert.Contains(sites, static site => site.Site is RunMemberSite { Records: false });
			Assert.Contains(sites, one => one.Site is TerminalSite && sites.Any(other => other.Site is RunMemberSite && ReferenceEquals(other.Node, one.Node)));
		}
		finally
		{
			RecordSites.CheckedWhilePrinting = false;
		}
	}

	/// <summary>A place the plan does not hold throws when it is asked for, and one place is never answered two ways.</summary>
	[Fact]
	public void A_place_the_plan_does_not_hold_throws()
	{
		var plan  = GramCompiler.Compile("A = '(' & A & ')' | 'x'\nparse A", Options(settle: true)).Plan!;
		var held  = plan.Machines.First(static one => one.Sites is not null).Sites!;
		var rule  = new RuleSymbol("A", new GrammarNamespace("", null, isRoot: true), null);
		var node  = new Node.Empty();
		var other = new RecordSites();

		Assert.NotEqual(0, held.Count);
		Assert.Throws<InvalidOperationException>(() => held.Of<TerminalSite>(rule, node, 0));

		other.Record(rule, node, 0, new TerminalSite { Items = ["'x'"] });
		other.Record(rule, node, 0, new TerminalSite { Items = ["'x'"] });
		other.Record(rule, node, 0, new DoorSite());

		Assert.Throws<InvalidOperationException>(() => other.Record(rule, node, 0, new TerminalSite { Items = ["'y'"] }));
		Assert.Throws<InvalidOperationException>(() => other.Record(rule, node, 0, new TerminalSite { Items = ["'x'"], Noted = true }));
		Assert.Throws<InvalidOperationException>(() => other.Record(rule, node, 0, new DoorSite { QuietOnly = true }));
		Assert.Throws<InvalidOperationException>(() => other.Of<PredictedSite>(rule, node, 0));
		Assert.Equal(["'x'"], other.Of<TerminalSite>(rule, node, 0).Items);
		Assert.Equal(2, other.Count);
	}

	/// <summary>
	/// Each published rule with words of its own has the place of the entry's call of it, and the look at the character
	/// behind records at the one place that names nothing: places of their own, standing for no node, whose identities
	/// follow every place a publication's walk reaches, however the rules are ordered; and the entry's call of the rule
	/// and the look behind are read at those places and no other.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void The_places_of_no_node_follow_every_walked_place(bool reversed)
	{
		var a = "A on fail \"wanted A\" = \"ab\" & 'x'";
		var b = "B on fail \"wanted B\" = 'b' & A";
		var grammar = "trivia = none\nwordboundary = ['a'..'z']\n" + (reversed ? b + "\n" + a : a + "\n" + b) + "\nparse B\nparse A";

		RecordSites.CheckedWhilePrinting = true;

		try
		{
			var result = GramCompiler.Compile(grammar, RefusalParityMatrix.Options(RefusalParityMatrix.Methods));

			Assert.False(result.HasErrors, string.Join("\n", result.Diagnostics));

			var graph  = result.Graph!;
			var facts  = new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings()).RefusalPlaces();
			var walked = facts.Places.Where(static one => one.Node is not null).Max(static one => one.ID);
			var rules  = graph.Publications.Select(static one => one.Rule).Distinct().ToDictionary(static one => one.Name);

			Assert.Equal(["A", "B"], rules.Keys.Order(StringComparer.Ordinal));

			foreach (var (name, rule) in rules)
			{
				var top = facts.Tops[rule];

				Assert.Equal(RefusalPlaceKind.Words, top.Kind);
				Assert.Equal([Machine.Spoken("wanted " + name)], top.Items);
				Assert.Null(top.Node);
				Assert.True(top.ID > walked, $"the place of the entry's call of {name} is {top.ID}, a walked place {walked}");
				Assert.Same(top, facts.Places[top.ID]);
			}

			Assert.Equal(RefusalPlaceKind.Nameless, facts.Nameless.Kind);
			Assert.Empty(facts.Nameless.Items);
			Assert.Null(facts.Nameless.Node);
			Assert.True(facts.Nameless.ID > walked, $"the place that names nothing is {facts.Nameless.ID}, a walked place {walked}");

			var sites = result.Plan!.Machines.SelectMany(static one => one.Sites?.All() ?? []).ToList();

			foreach (var (name, rule) in rules)
			{
				var entries = sites.Where(one => one.Site is MessageSite && one.Owner.Equals(rule) && one.Node is Node.Call(var called, _) &&
					called.Equals(rule) && facts.Of(graph, one.Node) is null).ToList();

				Assert.True(entries.Count > 0, $"no entry's call of {name} among {result.Plan.Machines.Count} machines' {sites.Count} places:\n" +
					string.Join("\n", sites.Select(static one => $"{one.Owner.Name} {one.Node}: {one.Site}")));
				Assert.All(entries, entry => Assert.Equal([facts.Tops[rule].ID], entry.Site.Places));
			}

			var behind = sites.Where(static one => one.Node is Node.Behind).ToList();

			Assert.NotEmpty(behind);
			Assert.All(behind, one => Assert.Equal([facts.Nameless.ID], one.Site.Places));
		}
		finally
		{
			RecordSites.CheckedWhilePrinting = false;
		}
	}

	/// <summary>Each place said by the rule it stands in, the child indexes down to its node, its kind and what it records.</summary>
	static List<string> Keys(IEnumerable<(RuleSymbol Owner, Node Node, int Count, RecordSite Site)> sites, RecognitionGraph graph)
	{
		var at = new Dictionary<Node, string>(NodeIdentity.Instance);

		foreach (var rule in graph.Rules)
			if (graph.Bodies.TryGetValue(rule, out var body) && !graph.Settled.ContainsKey(rule))
				Walk(rule.Name, body, "", static node => node);

		// A rule read only by its copies is said where its copies stand: the node of the rule is what the plan keys.
		foreach (var (copy, rule) in graph.Settled)
			Walk(rule.Name, graph.Bodies[copy], "", graph.Original);

		return [.. sites
			.Select(site => $"{site.Owner.Name} {(at.TryGetValue(site.Node, out var path) ? path : "?")} {site.Count}: {site.Site}")
			.Order(StringComparer.Ordinal)];

		void Walk(string rule, Node node, string path, Func<Node, Node> keyed)
		{
			at.TryAdd(keyed(node), $"{rule}{path}");

			var index = 0;

			foreach (var child in node.Children)
				Walk(rule, child, path + "/" + index++, keyed);
		}
	}

	static IEnumerable<ReadingPlan> Plans()
	{
		foreach (var name in SnapshotTests.Snapshots.Select(static row => row.Data).Order(StringComparer.Ordinal))
		{
			var text = System.IO.File.ReadAllText(System.IO.Path.Combine(SnapshotTests.Directory, name + ".gram"));

			foreach (var (options, _) in SnapshotTests.Renderings(name, text))
			{
				var result = GramCompiler.Compile(text, options);

				Assert.NotNull(result.Plan);

				yield return result.Plan;
			}
		}
	}

	static GramCompilerOptions Options(bool settle, bool direct = true)
	{
		return new GramCompilerOptions
		{
			ClassName      = "Grammar",
			CSharpScanner  = RoslynCSharpScanner.Instance,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			SettleRunTails = settle,
			Direct         = direct,
		};
	}

	/// <summary>
	/// A name that gives characters back where an attribute's name may follow it, and none before an
	/// attribute's <c>=</c>, where it is read by a settled copy.
	/// </summary>
	const string Settling = """
		trivia = none

		Word  = ['a'..'z'] & ['a'..'z' | '-']*
		Attr  : @string = [' ']* & name: Word & '=' & '"' & [^ '"']* & '"' => @(name)
		Start : @string = '<' & name: Word & Attr* & [' ']* & '>' & eof => @(name)

		parse Start
		""";

	/// <summary>The places of the snapshot readers, by kind.</summary>
	const string ExpectedKinds =
		"DispatchSite 55, DoorSite 78, EndSite 38, GaveSite 3, LexemeSite 90, NamedSite 3, OverSite 40, PredictedSite 3, RunMemberSite 4, RunSite 2, SilentSite 11, TailsSite 2, TerminalSite 325";
}
