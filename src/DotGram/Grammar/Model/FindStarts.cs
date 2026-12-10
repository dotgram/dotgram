using System;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// Where an occurrence of a rule can begin: what a <c>find</c> searches the text for before it
/// tries a position.
/// </summary>
/// <remarks>
/// <para>
/// A <c>find</c> tries the rule at every position in turn, and at almost every one of them the
/// rule fails on the first item it reads. What it begins with is known (<see cref="FirstSets"/>),
/// and a position whose item is not among those is one the rule fails at whatever follows: the
/// search skips it, with a search the runtime vectorizes, rather than a call into the reader that
/// answers no.
/// </para>
/// <para>
/// Exact, not a guess: every position the search passes over is one where the reading would have
/// failed, and every position it stops at is read as before, so the occurrences are the same ones.
/// What the sets are allowed to be is the safe direction of <see cref="FirstSets"/> — a set too
/// large costs a reading that fails, a set too small would lose an occurrence, and the sets are
/// never too small.
/// </para>
/// <para>
/// What a skipped reading would have done on its way to failing is not done, and that is why some
/// rules get no search. A rule that may match nothing matches at every position. A recognizer of
/// the host, or a construction whose alternative matched nothing, may run before the first item
/// is read; a reading that is not made does not call them, and how often those are called is not
/// the grammar's to change (docs/syntax.md §7.2). A recovering repetition steps over a bad first
/// element, so what it begins with is anything. A guard is asked a question and never told that
/// something happened, and a quiet reading may leave it uncalled where the path fails without it
/// (§3.6): a guard before the first item is no reason to try a position.
/// </para>
/// </remarks>
static class FindStarts
{
	/// <summary>
	/// What an occurrence begins with.
	/// </summary>
	/// <param name="Prefix">
	/// The text every occurrence begins with, two items or more; empty where nothing longer than
	/// one item is certain.
	/// </param>
	/// <param name="Ranges">
	/// The items an occurrence can begin with, sorted and merged (<see cref="FirstSets.First.Normalized"/>).
	/// Never all of them: there is nothing to search for then.
	/// </param>
	public sealed record Start(string Prefix, IReadOnlyList<CharRange> Ranges);

	/// <summary>The longest prefix searched for: a text longer than this is no faster to find.</summary>
	const int Longest = 32;

	/// <summary>
	/// What an occurrence of <paramref name="rule"/> begins with, or null where a position cannot
	/// be passed over without reading it.
	/// </summary>
	public static Start? Of(RecognitionGraph graph, RuleSymbol rule)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (!graph.Bodies.TryGetValue(rule, out var body))
			return null;

		if (FirstSets.Nullable(body, graph) || FirstSets.LedByRecovery(body, graph) || Recovers(graph, rule))
			return null;

		var first = FirstSets.Of(body, graph);
		var acts  = Acts(body, graph, []);

		// The trivia a rule sees is read before it where its reading begins; what it may begin with
		// is a place an occurrence may begin.
		var trivia = graph.Trivia.TryGetValue(rule, out var seam) ? seam : null;

		if (trivia is not null)
		{
			first = first.Or(FirstSets.Of(trivia, graph));
			acts |= Acts(trivia, graph, []);
		}

		if (acts || first.Anything || first.Nothing || first.Ranges is [{ From: CharRange.First, To: CharRange.Last }])
			return null;

		var prefix = trivia is null ? Leading(body, graph, []).Text : "";

		return new Start(prefix.Length >= 2 ? prefix : "", first.Ranges);
	}

	/// <summary>Whether a repetition that recovers is read anywhere under the rule.</summary>
	static bool Recovers(RecognitionGraph graph, RuleSymbol rule)
	{
		if (graph.Recoveries.Count == 0)
			return false;

		var seen    = new HashSet<RuleSymbol> { rule };
		var pending = new Stack<RuleSymbol>();

		pending.Push(rule);

		while (pending.Count > 0)
		{
			if (!graph.Bodies.TryGetValue(pending.Pop(), out var body))
				continue;

			foreach (var node in NodeWalk.Reading(body, graph))
			{
				if (node is Node.Repeat && graph.Recoveries.ContainsKey(node))
					return true;

				if (node is Node.Call(var called, _) && seen.Add(called))
					pending.Push(called);
			}
		}

		return false;
	}

	/// <summary>
	/// Whether what the host wrote may run where the reading begins, before it has read an item: a
	/// recognizer, or a construction over something that may match nothing.
	/// </summary>
	/// <remarks>
	/// A look is read whole where it stands, so anything in it counts, however far into the text it
	/// reads. Arguments of a call are answered as though the callee read them first, which is the
	/// direction that refuses a search rather than allows one.
	/// </remarks>
	static bool Acts(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Acts(node, graph, seen));

		switch (node)
		{
			case Node.External:
				return true;

			case Node.Construct(var built, _):
				return FirstSets.Nullable(built, graph) || Acts(built, graph, seen);

			case Node.Lookahead(_, var looked):
				return Anywhere(looked, graph, []);

			case Node.Capture (_, var captured): return Acts(captured, graph, seen);
			case Node.Atomic  (var body):        return Acts(body,     graph, seen);
			case Node.Marked  (var body, _):     return Acts(body,     graph, seen);
			case Node.Repeat  (var body, _, _):  return Acts(body,     graph, seen);
			case Node.Bind    (_, var bound, _): return Acts(bound,    graph, seen);
			case Node.Counted (var body, _, _):  return Acts(body,     graph, seen);

			case Node.Call(var called, var arguments):
			{
				foreach (var argument in arguments)
					if (Anywhere(argument, graph, []))
						return true;

				return seen.Add(called) && graph.Bodies.TryGetValue(called, out var body) && Acts(body, graph, seen);
			}

			case Node.Choice { Selection: not null }:
				return true;

			case Node.Choice(var alternatives):
				foreach (var alternative in alternatives)
					if (Acts(alternative, graph, seen))
						return true;

				return false;

			// A part that may read nothing leaves the next one to begin the sequence too.
			case Node.Sequence(var parts):
				foreach (var part in parts)
				{
					if (Acts(part, graph, seen))
						return true;

					if (!FirstSets.Nullable(part, graph))
						return false;
				}

				return false;

			default:
				return false;
		}
	}

	/// <summary>Whether a recognizer of the host or a construction stands anywhere under a node, through calls.</summary>
	static bool Anywhere(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Anywhere(node, graph, seen));

		foreach (var one in NodeWalk.Reading(node, graph))
		{
			if (one is Node.External or Node.Construct or Node.Choice { Selection: not null })
				return true;

			if (one is Node.Call(var called, _) && seen.Add(called) && graph.Bodies.TryGetValue(called, out var body) &&
				Anywhere(body, graph, seen))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// The text every match of a node begins with, and whether that text is all it ever matches.
	/// </summary>
	/// <remarks>
	/// What reads nothing is passed over: a look, a guard, a look behind are asked where the text
	/// is, and the text is the same. Only text compared as it is written counts; a literal that
	/// ignores case leaves its first item to the set.
	/// </remarks>
	static (string Text, bool Whole) Leading(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Leading(node, graph, seen));

		switch (node)
		{
			case Node.Literal { IgnoreCase: true }:
				return ("", false);

			case Node.Literal(var text):
				return (text, true);

			case Node.Element element:
				return FirstSets.OfElement(element) is { Anything: false, Nothing: false, Ranges: [{ IsSingle: true } one] }
					? (one.From.ToString(), true)
					: ("", false);

			case Node.Empty or Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading:
				return ("", true);

			case Node.Capture  (_, var captured): return Leading(captured, graph, seen);
			case Node.Construct(var built, _):    return Leading(built,    graph, seen);
			case Node.Atomic   (var body):        return Leading(body,     graph, seen);
			case Node.Marked   (var body, _):     return Leading(body,     graph, seen);
			case Node.Bind     (_, var bound, _): return Leading(bound,    graph, seen);

			// The turns a repetition must take are its text again, as long as each turn is that text
			// and nothing else.
			case Node.Repeat(var body, var least, var most) when least > 0:
			{
				var (text, whole) = Leading(body, graph, seen);

				if (!whole || text.Length == 0)
					return (text, false);

				var turns = new System.Text.StringBuilder();

				for (var turn = 0; turn < least && turns.Length < Longest; turn++)
					turns.Append(text);

				return (turns.ToString(), most == least && turns.Length == text.Length * least);
			}

			case Node.Call(var called, { Count: 0 }) when graph.Bodies.TryGetValue(called, out var body) && seen.Add(called):
			{
				var leading = Leading(body, graph, seen);

				seen.Remove(called);

				return leading;
			}

			case Node.Sequence(var parts):
			{
				var text = "";

				foreach (var part in parts)
				{
					var (more, whole) = Leading(part, graph, seen);

					text += more;

					if (!whole || text.Length >= Longest)
						return (text, false);
				}

				return (text, true);
			}

			case Node.Choice { Selection: null } choice:
			{
				string? common = null;
				var     whole  = true;

				foreach (var alternative in choice.Nodes)
				{
					var (text, all) = Leading(alternative, graph, seen);

					whole &= all && (common is null || text == common);
					common = common is null ? text : Shared(common, text);
				}

				return (common ?? "", whole && common is not null);
			}

			default:
				return ("", false);
		}
	}

	/// <summary>What two texts begin with alike.</summary>
	static string Shared(string one, string other)
	{
		var length = 0;

		while (length < one.Length && length < other.Length && one[length] == other[length])
			length++;

		return one.Substring(0, length);
	}
}
