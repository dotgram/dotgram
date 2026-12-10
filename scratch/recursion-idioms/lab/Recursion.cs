using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace Lab;

/// <summary>
/// Every recursive component of every grammar, and every call edge inside it, classified by where the call stands in its rule:
/// left (nothing before it reads), tail (nothing after it must read, not under a loop), bracket (a fixed literal reads before it
/// and one after it in an enclosing sequence of the same rule), climb (a call of a rule with binding powers to itself),
/// other. A component is then: dyck (acyclic once bracket edges are cut), tail (acyclic once tail edges are cut), dyck+tail
/// (once both are), climb-only, or general. Observed = some rule of it builds a value, captures, guards, binds or recognizes.
/// </summary>
static class Recursion
{
	sealed record Edge(RuleSymbol From, RuleSymbol To, string Kind, string Open, string Close);

	public static int Run(string[] args)
	{
		var repo    = args[0];
		var buckets = args.Length > 1 ? args[1].Split(',') : null;
		var verbose = args.Contains("-v");
		var doors   = args.Contains("-d");
		var seen    = new HashSet<string>();
		var totals  = new SortedDictionary<string, int>(StringComparer.Ordinal);

		foreach (var source in Sources.All(repo, tests: buckets?.Contains("tests") ?? false, harness: false))
		{
			if (buckets is not null && !buckets.Contains(source.Bucket))
				continue;

			if (!seen.Add(source.Text))
				continue;

			var result = Norm.Of(source.Text);

			if (result.Graph is not { } graph)
				continue;

			var lines = new List<string>();
			var classOf = new Dictionary<RuleSymbol, string>();

			foreach (var component in graph.Calls.Components)
			{
				var rules = component.Where(r => graph.Bodies.ContainsKey(r)).ToHashSet();

				if (rules.Count == 0 || rules.Count == 1 && !graph.Calls.Recurses(rules.First()))
					continue;

				if (rules.All(Norm.IsStd) && source.Bucket != "std")
				{
					// The library's own (Std.Nested and friends) is counted once, under its own name.
					var key = "std:" + string.Join("+", rules.Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal));

					totals[key] = totals.GetValueOrDefault(key) + 1;
					continue;
				}

				var edges = new List<Edge>();

				foreach (var rule in rules)
				{
					Walk(graph, rule, rules, graph.Bodies[rule], [], [], false, edges);

					if (graph.Folds.TryGetValue(rule, out var fold))
						Walk(graph, rule, rules, fold.Loop, [], [], false, edges);
				}

				var kinds    = edges.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count());
				var observed = Observed(graph, rules);
				var shape    =
					Acyclic(rules, edges.Where(e => e.Kind != "bracket")) ? "dyck" :
					Acyclic(rules, edges.Where(e => e.Kind != "tail")) ? "tail" :
					Acyclic(rules, edges.Where(e => e.Kind is not ("bracket" or "tail"))) ? "dyck+tail" :
					Acyclic(rules, edges.Where(e => e.Kind is not ("bracket" or "tail" or "climb"))) ? "with-climb" :
					"general";
				var pairs = string.Join(" ", edges.Where(e => e.Kind == "bracket").Select(e => e.Open + e.Close).Distinct().OrderBy(s => s, StringComparer.Ordinal));
				var closed = rules.All(r => NodeWalk.Descendants(graph.Bodies[r]).OfType<Node.Call>().All(c => rules.Contains(c.Rule) || !graph.Calls.Recurses(c.Rule) && !OutsideRecursive(graph, c.Rule)));
				var key2  = $"{source.Bucket}:{shape}:{(observed ? "observed" : "unobserved")}{(shape == "dyck" && !closed ? ":open" : "")}";

				foreach (var r in rules)
					classOf[r] = $"{shape}:{(observed ? "observed" : "unobserved")}{(shape == "dyck" && !closed ? ":open" : "")}";

				totals[key2] = totals.GetValueOrDefault(key2) + 1;

				lines.Add($"  {shape,-10} {(observed ? "obs" : "UNOBS"),-5} rules={rules.Count,-4} edges[{string.Join(",", kinds.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value))}] pairs[{Trim(pairs, 80)}] {Trim(string.Join(",", rules.Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal)), 160)}");
			}

			if (doors)
			{
				try
				{
					var searched = SharedRecursion.Check(graph, null, 0.2);

					foreach (var pair in searched.Found)
					{
						var cls = pair.Cycle.Select(r => classOf.GetValueOrDefault(r)).FirstOrDefault(c => c is not null) ?? "unknown";
						var k = $"door9:{source.Bucket}:{cls}";

						totals[k] = totals.GetValueOrDefault(k) + 1;
						lines.Add($"  door9 {cls} rule={pair.Rule.Name} shape={pair.Shape} level={pair.Level} witness={Trim(pair.Witness, 60)}");
					}
				}
				catch (Exception e)
				{
					lines.Add("  door9 search threw " + e.GetType().Name);
				}
			}

			if (lines.Count > 0 && (verbose || source.Bucket is "shipped" or "external" or "examples"))
			{
				Console.WriteLine($"## [{source.Bucket}] {source.Name}");

				foreach (var line in lines)
					Console.WriteLine(line);
			}
		}

		Console.WriteLine();
		Console.WriteLine("## totals (components)");

		foreach (var (key, count) in totals)
			Console.WriteLine($"{key,-50} {count}");

		return 0;
	}

	/// <summary>Whether a rule reaches a recursive rule (so what calls it is not regular).</summary>
	static bool OutsideRecursive(RecognitionGraph graph, RuleSymbol rule)
	{
		var seen = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		pending.Push(rule);

		while (pending.Count > 0)
		{
			var one = pending.Pop();

			if (!seen.Add(one))
				continue;

			if (graph.Calls.Recurses(one) && !Norm.IsStd(one))
				return true;

			if (graph.Bodies.TryGetValue(one, out var body))
				foreach (var call in NodeWalk.Descendants(body).OfType<Node.Call>())
					pending.Push(call.Rule);
		}

		return false;
	}

	static string Trim(string text, int length)
	{
		return text.Length > length ? text[..length] + "…" : text;
	}

	/// <summary>Walks a body, carrying what stands before and after the current node in the enclosing sequences of the rule.</summary>
	static void Walk(RecognitionGraph graph, RuleSymbol rule, HashSet<RuleSymbol> component, Node node, List<Node> before, List<Node> after, bool looped, List<Edge> edges)
	{
		switch (node)
		{
			case Node.Call(var called, _):
				if (component.Contains(called))
					edges.Add(Classify(graph, rule, called, before, after, looped));
				break;

			case Node.Sequence(var parts):
				for (var i = 0; i < parts.Count; i++)
				{
					var b = new List<Node>(before);
					b.AddRange(parts.Take(i));
					var a = new List<Node>(parts.Skip(i + 1));
					a.AddRange(after);
					Walk(graph, rule, component, parts[i], b, a, looped, edges);
				}
				break;

			case Node.Repeat(var body, var min, var max):
				Walk(graph, rule, component, body, before, after, looped || max != 1, edges);
				break;

			case Node.Lookahead(_, var body):
				// A look reads and gives back: nothing after it is "after" in the sense of reading.
				Walk(graph, rule, component, body, before, [], looped, edges);
				break;

			default:
				foreach (var child in node.Children)
					Walk(graph, rule, component, child, before, after, looped, edges);
				break;
		}
	}

	static Edge Classify(RecognitionGraph graph, RuleSymbol from, RuleSymbol to, List<Node> before, List<Node> after, bool looped)
	{
		if (from == to && graph.Climbing.ContainsKey(from))
			return new Edge(from, to, "climb", "", "");

		var open  = before.AsEnumerable().Reverse().Select(Fixed).FirstOrDefault(t => t is not null);
		var close = after.Select(Fixed).FirstOrDefault(t => t is not null);

		if (open is not null && close is not null && !looped)
			return new Edge(from, to, "bracket", open, close);

		if (open is not null && close is not null)
			return new Edge(from, to, "bracket", open, close);

		if (before.All(n => Nullable(graph, n, [])))
			return new Edge(from, to, "left", "", "");

		if (!looped && after.All(n => Nullable(graph, n, [])))
			return new Edge(from, to, "tail", "", "");

		return new Edge(from, to, "other", "", "");
	}

	/// <summary>The text of a fixed literal that must be read (directly, captured, or as a rule that is only that literal).</summary>
	static string? Fixed(Node node)
	{
		return node switch
		{
			Node.Literal { Text.Length: > 0 } literal => literal.Text,
			Node.Capture(_, var body) => Fixed(body),
			Node.Marked(var body, _) => Fixed(body),
			Node.Atomic(var body) => Fixed(body),
			_ => null,
		};
	}

	static bool Nullable(RecognitionGraph graph, Node node, HashSet<RuleSymbol> seen)
	{
		switch (node)
		{
			case Node.Literal literal: return literal.Text.Length == 0;
			case Node.Element: return false;
			case Node.Repeat(var body, var min, _): return min == 0 || Nullable(graph, body, seen);
			case Node.Choice(var nodes): return nodes.Any(n => Nullable(graph, n, seen));
			case Node.Sequence(var nodes): return nodes.All(n => Nullable(graph, n, seen));
			case Node.Lookahead: return true;
			case Node.Behind: return true;
			case Node.Guard: return true;
			case Node.Condition: return true;
			case Node.Call(var rule, _):
				if (rule.IsBuiltIn) return rule.Name is not "any";
				if (!seen.Add(rule)) return false;
				return graph.Bodies.TryGetValue(rule, out var b) && Nullable(graph, b, seen);
			default:
				return node.Children.All(n => Nullable(graph, n, seen));
		}
	}

	static bool Observed(RecognitionGraph graph, HashSet<RuleSymbol> rules)
	{
		foreach (var rule in rules)
		{
			if (graph.Types.ContainsKey(rule) || graph.Climbing.ContainsKey(rule))
				return true;

			foreach (var node in NodeWalk.Descendants(graph.Bodies[rule]))
				if (node is Node.Capture or Node.Construct or Node.Guard or Node.Condition or Node.Bind or Node.Same or Node.External or Node.Counted)
					return true;
		}

		return false;
	}

	static bool Acyclic(HashSet<RuleSymbol> rules, IEnumerable<Edge> edges)
	{
		var next = rules.ToDictionary(r => r, _ => new List<RuleSymbol>());

		foreach (var edge in edges)
			next[edge.From].Add(edge.To);

		var state = new Dictionary<RuleSymbol, int>();

		foreach (var rule in rules)
			if (Cycle(rule))
				return false;

		return true;

		bool Cycle(RuleSymbol rule)
		{
			if (state.TryGetValue(rule, out var s))
				return s == 1;

			state[rule] = 1;

			foreach (var to in next[rule])
				if (Cycle(to))
					return true;

			state[rule] = 2;

			return false;
		}
	}
}
