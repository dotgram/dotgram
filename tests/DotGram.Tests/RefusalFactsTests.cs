using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The refusal facts as the generator works them out for every grammar (<see cref="Machine.RefusalPlaces"/>): what a
/// rule begins with, worked out once a strongly connected part of the rules, is what a walk of every attempt finds;
/// every identity is given by the walk of the publications and by nothing else, whatever order the files come in; the
/// machines of one file find the same facts; and the walks stop where the compile is told to.
/// </summary>
public sealed class RefusalFactsTests
{
	static RefusalPlaces Places(RecognitionGraph graph)
	{
		return new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings()).RefusalPlaces();
	}

	/// <summary>The grammars of the repository read over characters, each with its graph.</summary>
	static IEnumerable<(string Name, RecognitionGraph Graph)> Graphs()
	{
		foreach (var grammar in ExponentialRepetitionTests.Grammars(Path.Combine(SourceRoot.Directory, "src")))
			if (grammar.Modes.Contains(false))
				yield return (grammar.Name, ExponentialRepetitionTests.Built(grammar, lexical: false, out _));
	}

	/// <summary>
	/// Every grammar of the repository: what each repetition's next turn records, and what each choice of a reached rule
	/// begins with, are the places a walk of every attempt finds, entering each rule where it first comes to it — the
	/// facts work them out once a part of the rules that call each other where they begin.
	/// </summary>
	/// <remarks>
	/// The walk is no oracle for every grammar: a rule it enters again it takes to match nothing where the rule can, as
	/// a look at it says, and not where the rule's first entry found it can begin empty, so its answer depends on which
	/// entry came first. Where a rule's looks can match nothing but it begins with nothing that does, it is wrong for
	/// one order of the entries (<see cref="A_rule_entered_again_begins_as_it_did_the_first_time"/>); no grammar of the
	/// repository has that shape.
	/// </remarks>
	[Fact]
	public void What_a_rule_begins_with_is_what_a_walk_of_every_attempt_finds()
	{
		var wrong  = new List<string>();
		var turns  = 0;
		var merged = 0;

		DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting = true;

		try
		{
			foreach (var (name, graph) in Graphs())
			{
				var places = Places(graph);
				var walk   = new Walk(graph, places);

				foreach (var pair in places.NextTurns)
				{
					var turn = pair.Key switch
					{
						Node.Repeat repeat   => repeat.Body,
						Node.Counted counted => counted.Body,
						_                    => throw new InvalidOperationException($"{pair.Key} is no repetition"),
					};

					turns++;

					if (Differs(pair.Value, walk.Begun([turn])) is { } differs)
						wrong.Add($"{name}: the next turn of {pair.Key}: {differs}");
				}

				foreach (var rule in Reached(graph))
					foreach (var choice in NodeWalk.Descendants(graph.Bodies[rule]).OfType<Node.Choice>())
					{
						merged++;

						if (Differs(places.Begun(choice.Nodes), walk.Begun(choice.Nodes)) is { } differs)
							wrong.Add($"{name}: {rule.Name}'s {choice}: {differs}");
					}

				if (wrong.Count > 40)
					break;
			}
		}
		finally
		{
			DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting = false;
		}

		TestContext.Current.SendDiagnosticMessage($"{turns} repetitions, {merged} choices");

		Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(40)));
		Assert.True(turns > 300 && merged > 100, $"{turns} repetitions, {merged} choices");

		static string? Differs(IReadOnlyList<RefusalPlace> facts, IReadOnlyList<RefusalPlace> walked)
		{
			var missing = walked.Except(facts).ToList();
			var extra   = facts.Except(walked).ToList();

			return missing.Count == 0 && extra.Count == 0
				? null
				: $"the facts leave out [{string.Join(", ", missing.Select(static one => one.Node))}] and add [{string.Join(", ", extra.Select(static one => one.Node))}]";
		}
	}

	/// <summary>
	/// A rule entered a second time, from another alternative, begins with what it did the first time, whichever of the
	/// two comes first: <c>B</c> is two looks that never hold together, so <c>Z</c> begins only with <c>'z'</c>, and so does
	/// <c>W</c>, which begins with it. The walk of every attempt above answers <c>'z'</c> and <c>'k'</c> for the first
	/// order, since it takes <c>Z</c> entered again to match nothing where a look at it says it can.
	/// </summary>
	[Theory]
	[InlineData("S = (Z | W)* & 'e'\nW = Z & 'k'\nZ = B | 'z'\nB = ?!any & ?=any\nparse S\n")]
	[InlineData("S = (W | Z)* & 'e'\nW = Z & 'k'\nZ = B | 'z'\nB = ?!any & ?=any\nparse S\n")]
	public void A_rule_entered_again_begins_as_it_did_the_first_time(string text)
	{
		var places = Places(RefusalRecorderTests.Graph(text));
		var turn   = Assert.Single(places.NextTurns);

		Assert.Equal("z", Assert.IsType<Node.Literal>(Assert.Single(turn.Value).Node).Text);
	}

	/// <summary>The rules a walk of every publication reaches, its trivia included.</summary>
	static List<RuleSymbol> Reached(RecognitionGraph graph)
	{
		var reached = new List<RuleSymbol>();
		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		foreach (var publication in graph.Publications)
		{
			pending.Push(publication.Rule);

			if (graph.Trivia.TryGetValue(publication.Rule, out var trivia))
				foreach (var call in NodeWalk.Descendants(trivia).OfType<Node.Call>())
					pending.Push(call.Rule);
		}

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!graph.Bodies.TryGetValue(rule, out var body) || !seen.Add(rule))
				continue;

			reached.Add(rule);

			foreach (var call in NodeWalk.Descendants(body).OfType<Node.Call>())
				pending.Push(call.Rule);
		}

		return reached;
	}

	/// <summary>
	/// What an attempt of some nodes records where it begins, walked without remembering anything: into each rule it calls
	/// where the rule is not entered yet, and a rule entered again taken to match nothing only where it can.
	/// </summary>
	sealed class Walk(RecognitionGraph graph, RefusalPlaces places)
	{
		readonly HashSet<RuleSymbol> _woven = [.. graph.Trivia.Values.OfType<Node.Call>().Select(static one => one.Rule)];

		public IReadOnlyList<RefusalPlace> Begun(IReadOnlyList<Node> nodes)
		{
			var begun   = new List<RefusalPlace>();
			var entered = new HashSet<RuleSymbol>();

			foreach (var node in nodes)
				Begin(node, begun, entered);

			return [.. begun.Distinct()];
		}

		RefusalPlace Place(Node node)
		{
			return places.Of(graph, node) ?? throw new InvalidOperationException($"{node} is no place");
		}

		bool Begin(Node node, List<RefusalPlace> begun, HashSet<RuleSymbol> entered)
		{
			if (DeepStack.Low)
				return DeepStack.Run(() => Begin(node, begun, entered));

			switch (node)
			{
				case Node.Literal { Text.Length: 0 }:
					return true;

				case Node.Literal or Node.Element:
					begun.Add(Place(node));

					return false;

				case Node.Guard guard:
				{
					var constant = guard.Text.Trim('(', ')', ' ');

					if (constant != "true")
						begun.Add(Place(node));

					return constant != "false";
				}

				case Node.Lookahead { IsPositive: false }:
					begun.Add(Place(node));

					return true;

				case Node.Lookahead(_, var looked):
					Begin(looked, begun, entered);

					return true;

				case Node.Sequence(var parts):
					foreach (var part in parts)
						if (!Begin(part, begun, entered))
							return false;

					return true;

				case Node.Choice choice:
				{
					var empty = false;

					if (choice.Selection is { } selection)
						Begin(selection.Selector, begun, entered);

					foreach (var alternative in choice.Nodes)
						empty |= Begin(alternative, begun, entered);

					return empty;
				}

				case Node.Repeat(var body, var min, _):
					return Begin(body, begun, entered) || min == 0;

				case Node.Counted(var body, var min, _):
					return Begin(body, begun, entered) || min is not CountBound.Items { Count: > 0 };

				case Node.Atomic(var body):       return Begin(body, begun, entered);
				case Node.Capture(_, var body):   return Begin(body, begun, entered);
				case Node.Construct(var body, _): return Begin(body, begun, entered);
				case Node.Marked(var body, _):    return Begin(body, begun, entered);
				case Node.Bind(_, var body, _):   return Begin(body, begun, entered);

				case Node.Call(var called, _) call:
				{
					if (called.IsBuiltIn && called.Name == "eof")
					{
						begun.Add(Place(node));

						return true;
					}

					if (places.BeginNothing.Contains(called))
						return false;

					var place = Place(call);

					if (!_woven.Contains(called) && place.Kind is RefusalPlaceKind.Lexeme or RefusalPlaceKind.Words)
					{
						begun.Add(place);

						return FirstSets.Nullable(call, graph);
					}

					if (!graph.Bodies.TryGetValue(called, out var body) || !entered.Add(called))
						return FirstSets.Nullable(call, graph);

					return Begin(body, begun, entered);
				}

				default:
					return FirstSets.Nullable(node, graph);
			}
		}
	}

	/// <summary>
	/// Every grammar of the repository written in one text, compiled as written and with its declarations in the reverse
	/// order, which reverses the order of its rules: the same places, by kind and what each names, under the same
	/// identities, and every publication the same numbers.
	/// </summary>
	[Fact]
	public void The_order_rules_are_written_in_moves_no_identity()
	{
		var asked = 0;

		foreach (var grammar in ExponentialRepetitionTests.Grammars(SourceRoot.Directory))
		{
			if (!grammar.Modes.Contains(false) || grammar.Included.Count > 0 || Reversed(grammar.Text) is not { } reversed)
				continue;

			List<string> forward, backward;

			// Only where both read as a grammar a machine over characters compiles, and the reverse is the same grammar, its
			// rules declared the other way round.
			try
			{
				var written  = ExponentialRepetitionTests.Built(grammar, lexical: false, out _);
				var reversal = ExponentialRepetitionTests.Built(grammar with { Text = reversed }, lexical: false, out _);

				if (written.Bodies.Count != reversal.Bodies.Count || written.Publications.Count != reversal.Publications.Count ||
					written.Bodies.Keys.Select(static rule => rule.Name).SequenceEqual(reversal.Bodies.Keys.Select(static rule => rule.Name)))
					continue;

				forward  = Fingerprint(written);
				backward = Fingerprint(reversal);
			}
			catch (Exception error) when (error is InvalidOperationException or ArgumentException or NullReferenceException or KeyNotFoundException or NotSupportedException)
			{
				continue;
			}

			asked++;

			Assert.Equal(forward, backward);
		}

		TestContext.Current.SendDiagnosticMessage($"{asked} grammars");

		Assert.True(asked > 50, $"only {asked} grammars");
	}

	/// <summary>
	/// A grammar's text with its declarations — each a line that begins in the first column, with the lines after it that
	/// do not — in the reverse order, its <c>using</c> lines first as written; null where it has fewer than two.
	/// </summary>
	static string? Reversed(string text)
	{
		var lines  = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
		var heads  = new List<string>();
		var blocks = new List<List<string>>();

		foreach (var line in lines)
		{
			if (line.StartsWith("using ", StringComparison.Ordinal))
				heads.Add(line);
			else if (line.Length > 0 && char.IsLetter(line[0]))
				blocks.Add([line]);
			else if (blocks.Count > 0)
				blocks[^1].Add(line);
			else
				heads.Add(line);
		}

		if (blocks.Count < 2)
			return null;

		blocks.Reverse();

		return string.Join("\n", heads.Concat(blocks.SelectMany(static block => block))) + "\n";
	}

	/// <summary>The places by identity, each by its kind and what it names, and each publication's numbers.</summary>
	static List<string> Fingerprint(RecognitionGraph graph)
	{
		var places = Places(graph);
		var lines  = places.Places.Select(static place => $"{place.ID} {place.Kind} [{string.Join(" | ", place.Items)}]").ToList();

		foreach (var pair in places.Numbers.OrderBy(static one => one.Key.MethodName, StringComparer.Ordinal).ThenBy(static one => one.Key.Kind))
			lines.Add($"{pair.Key.MethodName}: {string.Join(" ", pair.Value)}");

		return lines;
	}

	/// <summary>
	/// A place is made only by the walk of the publications, which gives it its identity: asked for a node no publication
	/// reaches, the facts answer none, and with the check on they throw — every grammar of the repository asked for its
	/// numbers, its next turns and what its choices begin with does neither.
	/// </summary>
	[Fact]
	public void A_place_is_made_by_the_walk_of_the_publications_alone()
	{
		var graph   = RefusalRecorderTests.Graph("A = 'a' & B\nB = 'b' | 'c'\nparse A");
		var places  = Places(graph);
		var outside = new Node.Literal("z");
		var unread  = new Node.Sequence([new Node.Literal("x"), outside]);

		Assert.Null(places.Of(graph, outside));
		Assert.Empty(places.Begun([unread]));

		DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting = true;

		try
		{
			Assert.Throws<InvalidOperationException>(() => places.Begun([unread]));
			Assert.Throws<InvalidOperationException>(() => places.Begun([outside]));
			Assert.NotEmpty(places.Begun([graph.Bodies.Single(static one => one.Key.Name == "B").Value]));
		}
		finally
		{
			DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting = false;
		}
	}

	/// <summary>
	/// Every grammar of the repository compiled for every form its readers serve — strings, text readers and streams of
	/// bytes, by the methods and by the engine — with every machine working the facts out again through its own settings
	/// and holding them to the ones the graph shares: the same places, items, kinds, scopes, next turns and rules that
	/// begin nothing, so that one working-out serves every machine of a file.
	/// </summary>
	[Fact]
	public void Every_machine_of_a_file_finds_the_same_facts()
	{
		var faults   = new System.Collections.Concurrent.ConcurrentBag<string>();
		var compiled = 0;

		System.Threading.Tasks.Parallel.ForEach(
			ExponentialRepetitionTests.Grammars(SourceRoot.Directory).Where(static one => one.Included.Count == 0),
			grammar =>
			{
				DotGram.Grammar.Plan.RefusalPlaces.CheckedAcrossMachines = true;
				DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting        = true;

				try
				{
					foreach (var lexical in grammar.Modes.Distinct())
						foreach (var direct in new[] { true, false })
						{
							var result = GramCompiler.Compile(grammar.Text, new GramCompilerOptions
							{
								ClassName      = "Grammar",
								CSharpScanner  = RoslynCSharpScanner.Instance,
								SymbolResolver = PermissiveSymbolResolver.Instance,
								Lexical        = lexical,
								Direct         = direct,
								BufferedInput  = true,
								BufferedBytes  = true,
							});

							foreach (var told in result.Diagnostics)
								if (told.Message.Contains("refusal facts", StringComparison.Ordinal) || told.Message.Contains("no publication's walk", StringComparison.Ordinal))
									faults.Add($"{grammar.Name} ({(lexical ? "kinds" : "characters")}, {(direct ? "methods" : "engine")}): {told.Message}");

							Interlocked.Increment(ref compiled);
						}
				}
				catch (InvalidOperationException error) when (error.Message.Contains("refusal facts", StringComparison.Ordinal) || error.Message.Contains("no publication's walk", StringComparison.Ordinal))
				{
					faults.Add($"{grammar.Name}: {error.Message}");
				}
				finally
				{
					DotGram.Grammar.Plan.RefusalPlaces.CheckedAcrossMachines = false;
					DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting        = false;
				}
			});

		TestContext.Current.SendDiagnosticMessage($"{compiled} compiles");

		Assert.True(compiled > 100, $"only {compiled} compiles");
		Assert.True(faults.IsEmpty, string.Join("\n", faults.Order(StringComparer.Ordinal)));
	}

	/// <summary>
	/// The facts of a long grammar worked out with the compile's token cancelled at a counted read of it: whichever walk
	/// the cancel lands in throws at the next read, one read of the token in <c>DeepStack.PollEvery</c> steps, and the
	/// token seen is the caller's.
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(8)]
	[InlineData(64)]
	[InlineData(256)]
	public void The_facts_stop_at_the_next_read_of_a_cancelled_token(int cancelAt)
	{
		var text = new System.Text.StringBuilder("trivia = [' ']*\n");

		// A chain written against the order of its rules, each beginning with the next: every walk of the facts is long.
		for (var i = 1; i < 4000; i++)
			text.Append($"R{i} = R{i + 1} & (\"o{i}\" & R{i + 1})*\n");

		text.Append("R4000 = 'a' | 'b'\nparse R1\n");

		var graph   = RefusalRecorderTests.Graph(text.ToString());
		var machine = new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings());
		var outer   = Ambient.Current.Cancellation;
		var reads   = 0;

		using var cancellation = new CancellationTokenSource();

		Ambient.Current.Cancellation = cancellation.Token;
		DeepStack.Polled.Value       = () =>
		{
			if (++reads == cancelAt)
				cancellation.Cancel();
		};

		try
		{
			var thrown = Assert.ThrowsAny<OperationCanceledException>(() => machine.RefusalPlaces());

			Assert.Equal(cancelAt, reads);
			Assert.Equal(cancellation.Token, thrown.CancellationToken);
			Assert.Contains("RefusalPlacesOf", thrown.StackTrace, StringComparison.Ordinal);
		}
		finally
		{
			DeepStack.Polled.Value       = null;
			Ambient.Current.Cancellation = outer;
		}
	}
}
