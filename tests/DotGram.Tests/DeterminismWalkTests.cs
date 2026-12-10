using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What one walk of <see cref="Determinism.Of(Node, FollowSets.Continuation, RecognitionGraph, RuleSymbol?)"/>
/// costs, and that remembering every question it has asked, not only those on its path down, changes
/// no answer.
/// </summary>
public sealed class DeterminismWalkTests
{
	/// <summary>
	/// A tower of rules each looping over the next — the way a precedence table is written as levels —
	/// is walked once a level and a continuation, not twice a level for every level above it.
	/// </summary>
	/// <remarks>
	/// Each level calls the next from two places under one continuation: before its loop, and at the
	/// end of a turn. A walk that forgot a question on its way out asked the level below twice, that
	/// one the level below it four times, and a tower twenty deep took two minutes and six gigabytes
	/// to compile. Counted, not timed: the questions the walk took up.
	/// </remarks>
	[Fact]
	public void A_tower_of_left_recursive_levels_is_walked_in_polynomial_work()
	{
		var counts = new List<(int Levels, int Questions)>();

		// Linear in the levels, with room for a square: four times the questions for twice the levels.
		// Asked before the next size is walked, so that a walk exponential in them fails at 8, not hangs at 32.
		foreach (var levels in new[] { 4, 8, 16, 32 })
		{
			var graph = Graph(Tower(levels) + "\nparse Start");
			var start = graph.Rules.First(static one => one.Name == "E0");

			Assert.True(Determinism.Of(new Node.Call(start, []), Ends(';'), graph, null, out var questions));

			counts.Add((levels, questions));

			TestContext.Current.SendDiagnosticMessage($"L={levels}: {questions} questions");

			if (counts.Count > 1)
				Assert.True(
					questions <= 4 * counts[^2].Questions,
					$"L={levels}: {questions} questions against {counts[^2].Questions} at L={counts[^2].Levels}");
		}

		Assert.True(counts[^1].Questions < 100 * 32, $"{counts[^1].Questions} questions for 32 levels");
	}

	/// <summary>
	/// The walk answers as one that remembers only its path down would, over random grammars and
	/// every grammar in the repository.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The reference is that walk, written as plain recursion over the same steps (the turn's test,
	/// the choice's, and what precedes a part), and without the answers kept across walks for rules
	/// outside every cycle — so those are checked against it as well. It is exponential on a tower,
	/// so it is given a budget, and a question it cannot finish within it is left out, counted, and
	/// held to one in a hundred of those answered. Every answered question is asked again with what
	/// the walk does not read of its continuation changed, and must answer the same.
	/// </para>
	/// <para>
	/// The grammars are made to reach the shapes where remembering more could matter: rules that
	/// reach themselves on the left, directly or through each other, and through optional parts;
	/// looks ahead, atomic groups, word literals under <c>wordboundary</c>, and a rule with binding
	/// powers. Each rule, each repetition and each repetition's turn is asked under the rule's own
	/// continuation and several made ones, with and without the rule's seam.
	/// </para>
	/// <para>
	/// Made with <c>wordboundary</c>, about one grammar in ten of them keeps the follow sets' fixed point
	/// from ending, which is not this walk's defect; until it ends on every grammar those are asked
	/// only in the shapes written out below.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData(false)]
	[InlineData(true, Skip = "The follow sets' fixed point does not end on every grammar made with wordboundary")]
	public void Remembering_every_question_asked_changes_no_answer(bool words)
	{
		var tally = new Tally();

		for (var seed = 0; seed < 600; seed++)
			Compare(Random(new Random(seed), words), tally, wide: true);

		foreach (var text in Adversarial())
			Compare(text, tally, wide: true);

		Told(tally);

		Assert.Empty(tally.Differences);
		Assert.True(tally.Grammars > 400, $"{tally.Grammars} grammars");
		Assert.True(tally.Unfinished * 100 <= tally.Yes + tally.No, $"{tally.Unfinished} questions past the reference's budget");
		Assert.True(tally.Yes > 1_000 && tally.No > 1_000, $"{tally.Yes} yes, {tally.No} no");
	}

	/// <summary>
	/// And over every grammar of the repository, each rule and repetition asked under the rule's own
	/// continuation and under anything, with the rule's own seam.
	/// </summary>
	[Fact]
	public void Remembering_every_question_asked_changes_no_answer_in_the_repository()
	{
		var tally = new Tally();
		var root  = SourceRoot.Directory;

		foreach (var path in Directory.EnumerateFiles(root, "*.gram", SearchOption.AllDirectories))
			if (!Scratch(root, path))
				Compare(File.ReadAllText(path), tally, wide: false);

		Told(tally);

		Assert.Empty(tally.Differences);
		Assert.True(tally.Grammars > 20, $"{tally.Grammars} grammars");
		Assert.True(tally.Unfinished * 100 <= tally.Yes + tally.No, $"{tally.Unfinished} questions past the reference's budget");
		Assert.True(tally.Yes > 1_000 && tally.No > 1_000, $"{tally.Yes} yes, {tally.No} no");
	}

	static void Told(Tally tally)
	{
		TestContext.Current.SendDiagnosticMessage(
			$"{tally.Grammars} grammars ({tally.Unread} not read), {tally.Yes} yes, {tally.No} no, " +
			$"{tally.Unfinished} past the reference's budget");
	}

	sealed class Tally
	{
		public int Grammars;
		public int Unread;
		public int Yes;
		public int No;
		public int Unfinished;
		public readonly List<string> Differences = [];
	}

	/// <summary>
	/// Asks a grammar's questions of the walk and of the reference: under made continuations and
	/// without the seam as well where <paramref name="wide"/>, else only as the grammar has them. A
	/// grammar of the repository publishes its own rules; a made one is given <c>Start</c>.
	/// </summary>
	static void Compare(string text, Tally tally, bool wide)
	{
		RecognitionGraph graph;

		try
		{
			graph = Graph(wide ? text + "\nparse Start" : text);
		}
		catch (Exception)
		{
			tally.Unread++;

			return;
		}

		tally.Grammars++;

		var follows = FollowSets.Of(graph);
		var made    = new[]
		{
			FollowSets.Continuation.All,
			FollowSets.Continuation.End,
			Ends(';'),
			Ends('a'),
			Ends('x'),
		};

		foreach (var rule in graph.Rules.ToList())
		{
			if (!graph.Bodies.TryGetValue(rule, out var body))
				continue;

			var asked         = wide ? made : [FollowSets.Continuation.All];
			var continuations = follows.TryGetValue(rule, out var own) ? asked.Append(own) : asked;
			var seam          = FollowSets.SeamOf(rule, graph);
			var questions     = new List<Node> { new Node.Call(rule, []), body };

			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Repeat repeat)
					questions.AddRange([repeat, repeat.Body]);

			foreach (var question in questions)
				foreach (var following in continuations)
					foreach (var seamed in seam is null || !wide ? new[] { seam } : [null, seam])
						Ask(question, following, seamed);

			void Ask(Node question, FollowSets.Continuation following, RuleSymbol? seamed)
			{
				var budget   = wide ? 20_000 : 2_000;
				var expected = Reference(question, [], following, graph, seamed, ref budget);

				if (budget < 0)
				{
					tally.Unfinished++;

					return;
				}

				var answer = Determinism.Of(question, following, graph, seamed);

				if (answer)
					tally.Yes++;
				else
					tally.No++;

				if (answer != expected && tally.Differences.Count < 20)
					tally.Differences.Add($"{rule.Name}: {question} under {following.Plain}: {answer}, the path alone {expected}\n{text}");

				// The walk takes two continuations alike in their plain halves and their halves after
				// the seam for one question, so nothing else of a continuation may change an answer.
				foreach (var (changed, how) in Unread(following))
					if (Determinism.Of(question, changed, graph, seamed) != answer && tally.Differences.Count < 20)
						tally.Differences.Add($"{rule.Name}: {question} under {following.Plain}: {answer}, {how}: {!answer}\n{text}");
			}
		}
	}

	/// <summary>
	/// A continuation with what the walk does not read of it changed: its lead, what it begins with
	/// behind a word, and its view, each dropped and each set to something else.
	/// </summary>
	static IEnumerable<(FollowSets.Continuation Changed, string How)> Unread(FollowSets.Continuation following)
	{
		yield return (new FollowSets.Continuation(following.Plain, following.AfterSeam), "with the two halves alone");

		yield return (
			(following with { Lead = FollowSets.Lead.Ending, View = new FollowSets.Split(FollowSets.Continuation.Stop) })
				.NarrowedBehind(FirstSets.First.None, FirstSets.First.All),
			"with another lead, view and narrowing");
	}

	/// <summary>
	/// The walk as it was when it remembered only its path: a rule met again on the path under the
	/// same continuation is assumed yes, and forgotten once the walk is out of it.
	/// </summary>
	static bool Reference(
		Node node, Dictionary<RuleSymbol, List<FollowSets.Continuation>> path, FollowSets.Continuation following,
		RecognitionGraph graph, RuleSymbol? seam, ref int budget)
	{
		if (--budget < 0)
			return false;

		switch (node)
		{
			case Node.Empty or Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading:
			case Node.Literal or Node.Element or Node.External or Node.Atomic or Node.Same:
				return true;

			case Node.Capture(_, var body):   return Reference(body, path, following, graph, seam, ref budget);
			case Node.Construct(var body, _): return Reference(body, path, following, graph, seam, ref budget);
			case Node.Marked(var body, _):    return Reference(body, path, following, graph, seam, ref budget);
			case Node.Bind(_, var body, _):   return Reference(body, path, following, graph, seam, ref budget);

			case Node.Sequence(var parts):
			{
				var after = following;

				for (var at = parts.Count - 1; at >= 0; at--)
				{
					if (!Reference(parts[at], path, after, graph, seam, ref budget))
						return false;

					after = FollowSets.Precedes(parts[at], after, graph, seam);
				}

				return true;
			}

			case Node.Choice(var options):
			{
				if (!Determinism.Distinguishable(options, graph))
					return false;

				foreach (var option in options)
					if (!Reference(option, path, following, graph, seam, ref budget))
						return false;

				return true;
			}

			case Node.Repeat(var body, _, _):
				return Determinism.Turns(body, following, graph, seam, out var within) &&
					Reference(body, path, within, graph, seam, ref budget);

			case Node.Call(var rule, _):
			{
				if (!graph.Bodies.TryGetValue(rule, out var called))
					return false;

				if (!path.TryGetValue(rule, out var on))
					path[rule] = on = [];

				foreach (var seen in on)
					if (FirstSets.Same(seen.Plain, following.Plain) && FirstSets.Same(seen.AfterSeam, following.AfterSeam))
						return true;

				on.Add(following);

				var answer = Reference(called, path, following, graph, seam, ref budget);

				on.RemoveAt(on.Count - 1);

				return answer;
			}

			default:
				return false;
		}
	}

	/// <summary>A grammar of a few rules that call each other freely, on the left included.</summary>
	static string Random(Random random, bool words)
	{
		var rules = random.Next(2, 7);
		var text  = new StringBuilder();

		if (random.Next(3) == 0 && words)
			text.Append("wordboundary = ['a'..'z']\n");

		if (random.Next(3) == 0)
			text.Append("trivia = { ' '* }\n");

		var powered = random.Next(3) == 0;

		if (powered)
			text.Append(
				"P = P & '+' & P << 1 | P & '*' & P << 2 | P & '^' & P >> 3 | '-' & P >> 4 | P & '!' << 5 | '(' & P & ')' | ['0'..'9']+\n");

		for (var rule = 0; rule < rules; rule++)
		{
			var alternatives = random.Next(1, 4);
			var written      = new List<string>();

			for (var alternative = 0; alternative < alternatives; alternative++)
				written.Add(Sequence(random, rules, powered, 2));

			// A way out of every rule, so that most of them read something.
			if (random.Next(2) == 0)
				written.Add(Leaf(random));

			text.Append($"R{rule} = {string.Join(" | ", written)}\n");
		}

		text.Append("Start = R0 & ';'");

		return text.ToString();
	}

	static string Sequence(Random random, int rules, bool powered, int depth)
	{
		var parts = new List<string>();
		var count = random.Next(1, 4);

		for (var at = 0; at < count; at++)
			parts.Add(Part(random, rules, powered, depth));

		return string.Join(" & ", parts);
	}

	static string Part(Random random, int rules, bool powered, int depth)
	{
		var pick = random.Next(depth > 0 ? 12 : 6);

		return pick switch
		{
			0 or 1 or 2 => $"R{random.Next(rules)}",
			3 or 4      => Leaf(random),
			5           => powered ? "P" : Leaf(random),
			6           => $"({Sequence(random, rules, powered, depth - 1)})?",
			7           => $"({Sequence(random, rules, powered, depth - 1)})*",
			8           => $"({Sequence(random, rules, powered, depth - 1)} | {Sequence(random, rules, powered, depth - 1)})+",
			9           => random.Next(2) == 0 ? "?!'a'" : "?('b' | 'x')",
			10          => $"{{ {Sequence(random, rules, powered, depth - 1)} }}",
			_           => $"({Sequence(random, rules, powered, depth - 1)} | {Leaf(random)})",
		};
	}

	static string Leaf(Random random)
	{
		return random.Next(7) switch
		{
			0 => "'a'",
			1 => "'b'",
			2 => "\"ab\"",
			3 => "\"if\"",
			4 => "['x'..'z']",
			5 => "['a'..'z']+",
			_ => "'('",
		};
	}

	/// <summary>Shapes written to find a difference if there is one.</summary>
	static IEnumerable<string> Adversarial()
	{
		foreach (var levels in new[] { 2, 3, 5, 8 })
			yield return Tower(levels);

		// Mutual left recursion, and left recursion through an optional part.
		yield return "A = B & 'a' | 'x'\nB = A & 'b' | 'y'\nStart = A & ';'";
		yield return "A = B? & A & 'a' | 'x'\nB = 'b'\nStart = A & ';'";
		yield return "A = B & 'a' | 'x'\nB = (A & 'b')? & 'c'\nStart = A & ';'";

		// A rule met under two continuations on one path: the reference whose type arguments are optional.
		yield return
			"Reference = Name & TypeArgs?\nTypeArgs = '<' & Type & (',' & Type)* & '>'\nType = Reference & '[]'*\n" +
			"Name = ['a'..'z']+\nStart = Reference & ';'";

		// Two places that call one rule under the same continuation, inside a cycle and outside it.
		yield return "A = '(' & B & ')' | B & B | 'x'\nB = 'b' & A? | 'c'\nStart = A & ';'";
		yield return "A = C & '+' & C | C\nC = '[' & A & ']' | D\nD = ['0'..'9']+\nStart = A & ';'";

		// Word literals under a word boundary, and a rule with binding powers.
		yield return "wordboundary = ['a'..'z']\nK = \"if\" & K | \"ifx\" | ['a'..'z']+\nStart = K & ';'";
		yield return
			"E = E & '+' & E << 1 | E & '*' & E << 2 | '-' & E >> 3 | '(' & E & ')' | ['0'..'9']+\nS = E & (',' & E)*\n" +
			"Start = S & ';'";

		// A rule whose one reading depends on a look ahead.
		yield return "A = ?!'a' & ['a'..'z'] & A | 'a'\nStart = A & ';'";
	}

	/// <summary>
	/// <c>E0 = E0 &amp; op0 &amp; E1 | E1</c> and so on down, each level with an operator of its own, over a
	/// primary that brackets the whole again.
	/// </summary>
	static string Tower(int levels)
	{
		var text = new StringBuilder();

		for (var level = 0; level < levels; level++)
			text.Append($"E{level} = E{level} & '{Operator(level)}' & E{level + 1} | E{level + 1}\n");

		text.Append($"E{levels} = ['0'..'9']+ | '(' & E0 & ')'\n");
		text.Append("Start = E0 & ';'");

		return text.ToString();

		static char Operator(int level)
		{
			return level < 26 ? (char)('A' + level) : (char)('a' + level - 26);
		}
	}

	static bool Scratch(string root, string path)
	{
		var below = path.Substring(root.Length);

		return
			below.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
			below.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
			below.Contains($"{Path.DirectorySeparatorChar}.work{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
	}

	static FollowSets.Continuation Ends(char c)
	{
		var only = FirstSets.First.Chars([new CharRange(c, c)]);

		return new FollowSets.Continuation(only, only);
	}

	static RecognitionGraph Graph(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(
					GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}
}
