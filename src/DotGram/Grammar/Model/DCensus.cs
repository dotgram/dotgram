using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;

#pragma warning disable RS1035 // probe only: reads its switch and writes its census directly

namespace DotGram.Grammar.Model;

// PROBE ONLY (d-census): the census of repeated alternatives. Never merged.
sealed partial class GrammarNormalizer
{
	static readonly object DCensusLock = new();

	internal static void DCensusRun(RecognitionGraph graph, string grammar, bool lexical)
	{
		var path = Environment.GetEnvironmentVariable("DOTGRAM_DCENSUS");

		if (string.IsNullOrEmpty(path))
			return;

		var output = new StringBuilder();

		try
		{
			new DCensusWalk(graph, grammar, lexical, output).Run();
		}
		catch (Exception e)
		{
			output.Append("ERROR\t").Append(grammar).Append('\t').Append(e.GetType().Name).Append(": ").Append(e.Message.Replace('\n', ' ')).Append('\n');
		}

		lock (DCensusLock)
			File.AppendAllText(path, output.ToString());
	}

	readonly record struct DPart(Node Node, RuleSymbol? Owner);

	sealed class DCensusWalk(RecognitionGraph graph, string grammar, bool lexical, StringBuilder output)
	{
		public void Run()
		{
			output.Append($"GRAMMAR\t{grammar}\trules={graph.Rules.Count}\tlexical={lexical}\tcontext={graph.Context is not null}\tstate={graph.State is not null}\trecoveries={graph.Recoveries.Count}\n");

			var dump = Environment.GetEnvironmentVariable("DOTGRAM_DCENSUS_BODIES");

			foreach (var rule in graph.Rules)
			{
				if (!graph.Bodies.TryGetValue(rule, out var body))
					continue;

				if (dump is not null && (dump == "*" || dump.Split(',').Contains(rule.Name)))
					output.Append("BODY\t").Append(rule.Name).Append('\t').Append(body.ToString().Replace('\n', ' ')).Append('\n');

				var site = 0;

				foreach (var node in NodeWalk.Descendants(body))
				{
					if (node is not Node.Choice choice)
						continue;

					site++;

					for (var i = 0; i < choice.Nodes.Count; i++)
						for (var j = i + 1; j < choice.Nodes.Count; j++)
							Pair(rule, site, choice, i, j);
				}
			}
		}

		List<DPart> Parts(Node alternative, RuleSymbol owner, int depth, List<string> inlined)
		{
			var node = alternative;

			while (true)
			{
				if (node is Node.Construct(var built, _))
					node = built;
				else if (node is Node.Capture(_, var captured))
					node = captured;
				else if (node is Node.Marked(var marked, _))
					node = marked;
				else
					break;
			}

			if (node is Node.Sequence(var parts))
			{
				var flat = new List<DPart>();

				foreach (var part in parts)
					flat.Add(new DPart(part, owner));

				return flat;
			}

			if (node is Node.Call(var called, { Count: 0 }) && depth < 4 &&
				graph.Bodies.TryGetValue(called, out var body) && Single(body) && called != owner)
			{
				inlined.Add(called.Name);

				return Parts(body, called, depth + 1, inlined);
			}

			return [new DPart(node, owner)];
		}

		static bool Single(Node body)
		{
			while (true)
			{
				if (body is Node.Construct(var built, _))
					body = built;
				else if (body is Node.Capture(_, var captured))
					body = captured;
				else if (body is Node.Marked(var marked, _))
					body = marked;
				else
					break;
			}

			return body is not Node.Choice;
		}

		Node? TriviaOf(RuleSymbol? owner)
		{
			return owner is not null && graph.Trivia.TryGetValue(owner, out var trivia) ? trivia : null;
		}

		bool SameSeam(RuleSymbol? one, RuleSymbol? other)
		{
			var a = TriviaOf(one);
			var b = TriviaOf(other);

			return a is null ? b is null : b is not null && (ReferenceEquals(a, b) || a.ToString() == b.ToString());
		}

		static bool Same(Node one, Node other, out bool extended)
		{
			extended = false;

			if (SameShape(one, other))
				return true;

			if (Deep(one, other))
			{
				extended = true;

				return true;
			}

			return false;
		}

		static bool Deep(Node one, Node other)
		{
			return (one, other) switch
			{
				(Node.Sequence(var a), Node.Sequence(var b)) => a.Count == b.Count && AllSame(a, b),
				(Node.Choice(var a), Node.Choice(var b)) => a.Count == b.Count && AllSame(a, b),
				(Node.Repeat(var a, var an, var ax), Node.Repeat(var b, var bn, var bx)) => an == bn && ax == bx && (SameShape(a, b) || Deep(a, b)),
				(Node.Capture(_, var a), Node.Capture(_, var b)) => SameShape(a, b) || Deep(a, b),
				(Node.Construct(var a, _), Node.Construct(var b, _)) => SameShape(a, b) || Deep(a, b),
				(Node.Atomic(var a), Node.Atomic(var b)) => SameShape(a, b) || Deep(a, b),
				(Node.Lookahead(var ap, var a), Node.Lookahead(var bp, var b)) => ap == bp && (SameShape(a, b) || Deep(a, b)),
				(Node.Call(var a, var aa), Node.Call(var b, var ba)) => a == b && aa.Count == ba.Count && AllSame(aa, ba),
				_ => false,
			};
		}

		static bool AllSame(IReadOnlyList<Node> a, IReadOnlyList<Node> b)
		{
			for (var k = 0; k < a.Count; k++)
				if (!SameShape(a[k], b[k]) && !Deep(a[k], b[k]))
					return false;

			return true;
		}

		static string Short(object o, int max = 160)
		{
			var text = (o.ToString() ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

			return text.Length <= max ? text : text.Substring(0, max) + "…";
		}

		void Pair(RuleSymbol rule, int site, Node.Choice choice, int i, int j)
		{
			var inlinedA = new List<string>();
			var inlinedB = new List<string>();
			var a = Parts(choice.Nodes[i], rule, 0, inlinedA);
			var b = Parts(choice.Nodes[j], rule, 0, inlinedB);

			var tail     = 0;
			var extended = false;

			while (tail < a.Count && tail < b.Count)
			{
				var pa = a[a.Count - 1 - tail];
				var pb = b[b.Count - 1 - tail];

				if (!Same(pa.Node, pb.Node, out var ext))
					break;

				// The seam after this part must be the same too (unless it is the last part).
				if (!SameSeam(pa.Owner, pb.Owner))
					break;

				extended |= ext;
				tail++;
			}

			if (tail == 0)
				return;

			var headA = a.Take(a.Count - tail).ToList();
			var headB = b.Take(b.Count - tail).ToList();
			var tailParts = a.Skip(a.Count - tail).ToList();

			var where = $"{grammar}\t{rule.Name}\t{site}\t{i}\t{j}\t{(inlinedA.Count > 0 ? string.Join(">", inlinedA) : "-")}\t{(inlinedB.Count > 0 ? string.Join(">", inlinedB) : "-")}";

			string verdict;

			try
			{
				verdict = new DProof(graph, lexical, headA, headB, tailParts, extended, null).Verdict();

				if (!verdict.StartsWith("PROVEN", StringComparison.Ordinal) && !verdict.StartsWith("DUPLICATE", StringComparison.Ordinal) &&
					graph.Trivia.TryGetValue(rule, out var trivia))
					verdict += "\tCTX:" + new DProof(graph, lexical, headA, headB, tailParts, extended, trivia).Verdict().Replace('\t', ' ');
			}
			catch (Exception e)
			{
				verdict = $"ERROR\t{e.GetType().Name}: {Short(e.Message)}";
			}

			output.Append("CAND\t").Append(where)
				.Append($"\t{headA.Count}\t{headB.Count}\t{tail}\text={extended}")
				.Append('\t').Append(Short(string.Join(" & ", headA.Select(static p => p.Node))))
				.Append('\t').Append(Short(string.Join(" & ", headB.Select(static p => p.Node))))
				.Append('\t').Append(Short(string.Join(" & ", tailParts.Select(static p => p.Node))))
				.Append('\t').Append(verdict).Append('\n');
		}
	}

	enum DRole
	{
		// What is not known is read as more text: used where a larger language is the safe side.
		Over,

		// What is not known is read as no text: A's head, which must not claim a reading it lacks.
		Under,
	}

	/// <summary>The proof attempt for one candidate.</summary>
	sealed class DProof(RecognitionGraph graph, bool lexical, List<DPart> headA, List<DPart> headB, List<DPart> tail, bool extended, Node? context)
	{
		sealed class Nfa
		{
			public readonly List<List<(int Cls, int To)>> On = [];

			// An empty edge, taken only where the next character passes Guard (a fragment's first characters), or not.
			public readonly List<List<(int To, int Guard, bool Negative)>> Eps = [];
			public int Start;
			public int Accept;
			public bool Approx;
			public readonly SortedSet<string> Why = [];

			public int New()
			{
				if (On.Count > 40000)
					throw new BudgetException();

				On.Add([]);
				Eps.Add([]);

				return On.Count - 1;
			}

			public void Empty(int from, int to)
			{
				Eps[from].Add((to, -1, false));
			}
		}

		sealed class BudgetException : Exception;

		sealed class NotRegular(string why) : Exception(why);

		readonly List<Func<char, bool>> _classes = [];
		readonly Dictionary<string, int> _classIds = [];
		int _any = -1;

		int Class(string key, Func<char, bool> test)
		{
			if (_classIds.TryGetValue(key, out var id))
				return id;

			_classes.Add(test);
			_classIds[key] = _classes.Count - 1;

			return _classes.Count - 1;
		}

		int AnyClass()
		{
			if (_any < 0)
				_any = Class("\u0000any", static _ => true);

			return _any;
		}

		int ElementClass(Node.Element element)
		{
			if (element.References.Count > 0)
				throw new NotRegular($"reference in class {element}");

			var mask = 0;

			foreach (var category in element.Categories)
				mask |= UnicodeCategories.Mask(category);

			var ranges  = element.Ranges.ToArray();
			var negated = element.IsNegated;

			return Class("E" + element, c =>
			{
				var hit = false;

				foreach (var range in ranges)
					if (c >= range.From && c <= range.To)
					{
						hit = true;
						break;
					}

				if (!hit && mask != 0)
					hit = ((1 << (int)UnicodeCategories.Of(c)) & mask) != 0;

				return hit != negated;
			});
		}

		int CharClass(char c, bool ignoreCase)
		{
			if (!ignoreCase)
				return Class("C" + c, x => x == c);

			var set = new HashSet<char>(CaseFold.Of(c));

			return Class("I" + string.Concat(set.OrderBy(static x => x)), x => set.Contains(x));
		}

		static Node Bare(Node node)
		{
			while (true)
			{
				switch (node)
				{
					case Node.Capture(_, var body):   node = body; break;
					case Node.Marked(var body, _):    node = body; break;
					case Node.Construct(var body, _): node = body; break;
					default: return node;
				}
			}
		}

		Node Resolve(Node node)
		{
			for (var depth = 0; depth < 6; depth++)
			{
				node = Bare(node);

				if (node is Node.Call(var called, { Count: 0 }) && graph.Bodies.TryGetValue(called, out var body))
					node = body;
				else
					break;
			}

			return node;
		}

		/// <summary>The class of one character the node reads, where it reads exactly one.</summary>
		int? OneClass(Node node)
		{
			node = Resolve(node);

			return node switch
			{
				Node.Element element when element.References.Count == 0 => ElementClass(element),
				Node.Literal { Text.Length: 1 } literal => CharClass(literal.Text[0], literal.IgnoreCase),
				Node.Choice(var alternatives) when alternatives.All(one => OneClass(one) is not null) => Union(alternatives.Select(one => OneClass(one)!.Value).ToList()),
				_ => null,
			};
		}

		int Union(List<int> classes)
		{
			var tests = classes.Select(k => _classes[k]).ToArray();

			return Class("U" + string.Join(",", classes), c => tests.Any(t => t(c)));
		}

		/// <summary>A fragment whose first characters are the class: what a guard on the next character asks.</summary>
		int Fragment(Nfa n, int cls)
		{
			var start = n.New();

			n.On[start].Add((cls, n.New()));

			return start;
		}

		int Dead(Nfa n, string why)
		{
			n.Why.Add("dropped:" + why);

			return n.New();
		}

		int Build(Nfa n, Node node, int from, List<RuleSymbol> stack, DRole role)
		{
			try
			{
				return BuildCore(n, node, from, stack, role);
			}
			catch (NotRegular e) when (role == DRole.Over)
			{
				n.Approx = true;
				n.Why.Add("approx:" + e.Message);

				var loop = n.New();

				n.Empty(from, loop);
				n.On[loop].Add((AnyClass(), loop));

				return loop;
			}
		}

		int BuildCore(Nfa n, Node node, int from, List<RuleSymbol> stack, DRole role)
		{
			switch (node)
			{
				case Node.Empty:
				case Node.Glue:
					return from;

				case Node.Literal literal:
				{
					var at = from;

					foreach (var c in literal.Text)
					{
						var to = n.New();

						n.On[at].Add((CharClass(c, literal.IgnoreCase), to));
						at = to;
					}

					return at;
				}

				case Node.Element element:
				{
					var to = n.New();

					n.On[from].Add((ElementClass(element), to));

					return to;
				}

				case Node.Sequence(var parts):
				{
					var at = from;

					foreach (var part in parts)
						at = Build(n, part, at, stack, role);

					return at;
				}

				case Node.Choice(var alternatives):
				{
					var end = n.New();

					foreach (var alternative in alternatives)
					{
						var start = n.New();

						n.Empty(from, start);
						n.Empty(Build(n, alternative, start, stack, role), end);
					}

					return end;
				}

				case Node.Repeat(var body, var min, var max):
					return Repeat(n, body, from, stack, role, min, max);

				case Node.Counted(var body, var min, var max):
					if (min is CountBound.Items(var lo) && (max is null || max is CountBound.Items))
						return Repeat(n, body, from, stack, role, lo, (max as CountBound.Items)?.Count);

					throw new NotRegular("counted by a binding");

				case Node.Lookahead(var positive, var body):
				{
					if (OneClass(body) is { } cls)
					{
						var to = n.New();

						n.Eps[from].Add((to, Fragment(n, cls), !positive));

						return to;
					}

					if (role == DRole.Over)
					{
						n.Why.Add("look ignored");

						return from;
					}

					return Dead(n, "look");
				}

				case Node.Behind:
					if (role == DRole.Over || AtStart(n, from))
						return from;

					return Dead(n, "behind");

				case Node.Reading:
					if (role == DRole.Over)
						return from;

					return Dead(n, "reading");

				case Node.Atomic(var body):
					return Braces(n, body, from, stack, role);

				case Node.Capture(_, var body):
					return Build(n, body, from, stack, role);

				case Node.Marked(var body, _):
					return Build(n, body, from, stack, role);

				case Node.Construct(var body, _):
					return Build(n, body, from, stack, role);

				case Node.Bind(_, var body, _):
					return Build(n, body, from, stack, role);

				case Node.Condition:
				case Node.Guard:
					if (role == DRole.Over)
						return from;

					return Dead(n, "guard");

				case Node.Same:
					throw new NotRegular("back-reference");

				case Node.External(var name):
					throw new NotRegular($"external {name}");

				case Node.Call(var called, var arguments):
				{
					if (arguments.Count > 0)
						throw new NotRegular($"parametrized call {called.Name}");

					if (called.Name == "eof")
					{
						// Nothing follows: no character passes.
						var to = n.New();

						n.Eps[from].Add((to, Fragment(n, AnyClass()), true));

						return to;
					}

					if (stack.Contains(called))
						throw new NotRegular($"recursive {called.Name}");

					if (stack.Count > 48)
						throw new NotRegular("depth");

					if (!graph.Bodies.TryGetValue(called, out var body))
						throw new NotRegular($"no body {called.Name}");

					stack.Add(called);

					try
					{
						return Build(n, body, from, stack, role);
					}
					finally
					{
						stack.RemoveAt(stack.Count - 1);
					}
				}

				default:
					throw new NotRegular($"node {node.GetType().Name}");
			}
		}

		static bool AtStart(Nfa n, int state)
		{
			var seen = new HashSet<int>();
			var pending = new Stack<int>();

			pending.Push(n.Start);

			while (pending.Count > 0)
			{
				var s = pending.Pop();

				if (s == state)
					return true;

				if (!seen.Add(s))
					continue;

				foreach (var (to, _, _) in n.Eps[s])
					pending.Push(to);
			}

			return false;
		}

		/// <summary>
		/// Braces: read exactly where they hold fixed text ending in at most one run of one class (the run is
		/// read to its end); a braced run of items is read as the run, then a character no item begins with
		/// (Under: a subset of what the braces read) or as the run unbraced (Over: a superset).
		/// </summary>
		int Braces(Nfa n, Node body, int from, List<RuleSymbol> stack, DRole role)
		{
			var resolved = Resolve(body);
			var parts = resolved is Node.Sequence(var seq) ? seq.Select(Resolve).ToList() : [resolved];

			bool Fixed(Node part)
			{
				return OneClass(part) is not null || Resolve(part) is Node.Literal;
			}

			var last = parts[^1];

			if (parts.Take(parts.Count - 1).All(Fixed))
			{
				if (Fixed(last))
					return Build(n, body, from, stack, role);

				if (last is Node.Repeat(var item, _, null) && OneClass(item) is { } runClass)
				{
					var end = Build(n, body, from, stack, role);
					var to  = n.New();

					n.Eps[end].Add((to, Fragment(n, runClass), true));

					return to;
				}
			}

			if (role == DRole.Over)
				return Build(n, body, from, stack, role);

			if (resolved is Node.Repeat(var repeated, _, null))
			{
				// The run, and then a character no turn can begin with.
				var end   = Build(n, body, from, stack, role);
				var first = n.New();

				Build(n, repeated, first, stack, DRole.Over);

				var to = n.New();

				n.Eps[end].Add((to, first, true));
				n.Why.Add("braced run: under");

				return to;
			}

			return Dead(n, "braces");
		}

		int Repeat(Nfa n, Node body, int from, List<RuleSymbol> stack, DRole role, int min, int? max)
		{
			if (min > 24 || (max is { } m && m - min > 24))
				throw new NotRegular("count bound");

			var at = from;

			for (var k = 0; k < min; k++)
				at = Build(n, body, at, stack, role);

			if (max is null)
			{
				var loop = n.New();

				n.Empty(at, loop);
				n.Empty(Build(n, body, loop, stack, role), loop);

				return loop;
			}

			var end = n.New();

			n.Empty(at, end);

			for (var k = min; k < max; k++)
			{
				at = Build(n, body, at, stack, role);
				n.Empty(at, end);
			}

			return end;
		}

		Nfa Of(List<DPart> parts, DRole role, bool anyAfter, List<DPart>? then = null)
		{
			var n = new Nfa();

			n.Start = n.New();

			var at = n.Start;

			foreach (var part in then is null ? parts : [.. parts, .. then])
				at = Build(n, part.Node, at, part.Owner is { } o ? [o] : [], role);

			if (anyAfter)
			{
				var sink = n.New();

				n.Empty(at, sink);
				n.On[sink].Add((AnyClass(), sink));
				at = sink;
			}

			n.Accept = at;

			return n;
		}

		// ── atoms and stepping ────────────────────────────────────────────────────────
		List<char> _atomChar = [];
		bool[][] _classAtoms = [];

		void Atoms()
		{
			var signatures = new Dictionary<string, int>();
			var bits = new char[_classes.Count];

			for (var c = 0; c < 65536; c++)
			{
				for (var k = 0; k < _classes.Count; k++)
					bits[k] = _classes[k]((char)c) ? '1' : '0';

				var key = new string(bits);

				if (!signatures.ContainsKey(key))
				{
					signatures[key] = signatures.Count;
					_atomChar.Add((char)c);
				}
			}

			_classAtoms = new bool[_classes.Count][];

			for (var k = 0; k < _classes.Count; k++)
			{
				_classAtoms[k] = new bool[signatures.Count];

				foreach (var pair in signatures)
					_classAtoms[k][pair.Value] = pair.Key[k] == '1';
			}
		}

		bool Begins(Nfa n, int fragment, int atom)
		{
			// The guard fragments hold no guards of their own that matter: unguarded empty edges only.
			foreach (var s in Close(n, [fragment], -1, null))
				foreach (var (cls, _) in n.On[s])
					if (_classAtoms[cls][atom])
						return true;

			return false;
		}

		/// <summary>The empty closure, taking a guarded edge only where the next atom passes it (-1: none known, all pass).</summary>
		int[] Close(Nfa n, IEnumerable<int> states, int next, bool[]? live)
		{
			var seen = new HashSet<int>();
			var pending = new Stack<int>(states);

			while (pending.Count > 0)
			{
				var s = pending.Pop();

				if (!seen.Add(s))
					continue;

				foreach (var (to, guard, negative) in n.Eps[s])
					if (guard < 0 || next < 0 || Begins(n, guard, next) != negative)
						pending.Push(to);
			}

			var result = live is null ? seen : seen.Where(s => live[s]);

			return [.. result.OrderBy(static s => s)];
		}

		/// <summary>The raw states after reading <paramref name="atom"/> (not closed: the next atom closes them).</summary>
		int[] Step(Nfa n, int[] raw, int atom, bool[]? live)
		{
			var next = new SortedSet<int>();

			foreach (var s in Close(n, raw, atom, null))
				foreach (var (cls, to) in n.On[s])
					if (_classAtoms[cls][atom] && (live is null || live[to]))
						next.Add(to);

			return [.. next];
		}

		bool AcceptsBefore(Nfa n, int[] raw, int next)
		{
			return Close(n, raw, next, null).Contains(n.Accept);
		}

		static bool[] Live(Nfa n)
		{
			var back = new List<int>[n.On.Count];

			for (var s = 0; s < n.On.Count; s++)
				back[s] = [];

			for (var s = 0; s < n.On.Count; s++)
			{
				foreach (var (_, to) in n.On[s]) back[to].Add(s);
				foreach (var (to, _, _) in n.Eps[s]) back[to].Add(s);
			}

			var live = new bool[n.On.Count];
			var pending = new Stack<int>();

			pending.Push(n.Accept);

			while (pending.Count > 0)
			{
				var s = pending.Pop();

				if (live[s])
					continue;

				live[s] = true;

				foreach (var p in back[s])
					pending.Push(p);
			}

			return live;
		}

		static string Key(int[] a, int[] b, int[] c)
		{
			return string.Join(",", a) + "|" + string.Join(",", b) + "|" + string.Join(",", c);
		}

		string Shown(IEnumerable<int> atoms)
		{
			var text = new StringBuilder();

			foreach (var atom in atoms)
			{
				var c = _atomChar[atom];

				text.Append(c is >= ' ' and < (char)127 ? c.ToString() : $"\\u{(int)c:x4}");
			}

			return text.ToString();
		}

		public string Verdict()
		{
			var reasons = new List<string>();

			if (lexical)
				reasons.Add("over-kinds");

			if (graph.Context is not null)
				reasons.Add("(d)context");

			if (graph.State is not null)
				reasons.Add("(d)state");

			var exclusions = new SortedSet<string>();

			foreach (var part in headA.Concat(headB))
				Exclusions(part.Node, exclusions, [], deep: true);

			foreach (var part in tail)
				Exclusions(part.Node, exclusions, [], deep: false);

			foreach (var e in exclusions)
				reasons.Add("(d)" + e);

			if (headA.Count == 0 && headB.Count == 0)
				return "DUPLICATE\tidentical alternatives\t-\t" + string.Join(";", reasons);

			// T1: the tail through its first part that cannot read nothing, and the one-character looks after it.
			var t1 = new List<DPart>();
			var k = 0;

			for (; k < tail.Count; k++)
			{
				t1.Add(tail[k]);

				if (!Nullable(tail[k].Node))
					break;
			}

			if (k == tail.Count)
				return "UNPROVEN\ttail can read nothing\t-\t" + string.Join(";", reasons);

			for (k++; k < tail.Count && tail[k].Node is Node.Lookahead; k++)
				t1.Add(tail[k]);

			Nfa na, nb, nat, n1;

			try
			{
				na = Of(headA, DRole.Under, anyAfter: false);
			}
			catch (NotRegular e)
			{
				return $"UNPROVEN\t(f)A head not regular: {e.Message}\t-\t" + string.Join(";", reasons);
			}
			catch (BudgetException)
			{
				return "UNPROVEN\t(f)A head budget\t-\t" + string.Join(";", reasons);
			}

			try
			{
				nb  = Of(headB, DRole.Over, anyAfter: false);
				nat = Of(headA, DRole.Over, anyAfter: true, then: t1);
				n1  = Of(t1, DRole.Over, anyAfter: false);
			}
			catch (BudgetException)
			{
				return "UNPROVEN\tbudget\t-\t" + string.Join(";", reasons);
			}

			var dropped = na.Why.Where(static w => w.StartsWith("dropped:", StringComparison.Ordinal) || w.StartsWith("braced", StringComparison.Ordinal)).ToList();

			if (dropped.Count > 0)
				reasons.Add("A head under-approximated: " + string.Join(",", dropped));

			if (nb.Approx)
				reasons.Add("B head over-approximated: " + string.Join(",", nb.Why.Where(static w => w.StartsWith("approx:", StringComparison.Ordinal))));

			var liveB  = Live(nb);

			_nbStates = nb.On.Count;
			_liveCount = liveB.Count(static x => x);
			var liveAt = Live(nat);
			var live1  = Live(n1);

			var startB  = new[] { nb.Start };
			var startA  = new[] { na.Start };
			var startAt = new[] { nat.Start };

			// The seam context: the choice is reached only past braced trivia, so no trivia item begins there.
			Nfa? nt = null;
			bool[]? liveT = null;

			if (context is not null)
			{
				var item = Resolve(context);

				if (item is Node.Atomic(var braced))
					item = Resolve(braced);

				if (item is Node.Repeat(var turn, _, _))
					item = turn;

				nt = Of([new DPart(item, null)], DRole.Over, anyAfter: true);
				liveT = Live(nt);
				reasons.Add("assumes: no trivia item begins at the choice");
			}

			var startT = nt is null ? [] : new[] { nt.Start };

			Atoms();

			var atoms = _atomChar.Count;
			var start1  = new[] { n1.Start };

			var seen  = new HashSet<string>();
			var queue = new Queue<(int[] B, int[] A, int[] At, int[] T, List<int> Path)>();
			string? bad = null;
			string? overlap = null;
			string? pastH = null;
			var budget = 0;

			queue.Enqueue((startB, startA, startAt, startT, []));
			seen.Add(Key(startB, startA, startAt) + "#" + string.Join(",", startT));

			while (queue.Count > 0 && bad is null)
			{
				var (sb, sa, sat, st, path) = queue.Dequeue();

				_visited++;

				if (++budget > 40000)
					return Final("UNPROVEN", "search budget", overlap, reasons);

				// (c): B's head can still read once H has matched.
				if (pastH is null && Close(nat, sat, -1, null).Contains(nat.Accept) &&
					Close(nb, sb, -1, liveB).Any(s => nb.On[s].Count > 0))
					pastH = Shown(path);

				for (var atom = 0; atom < atoms; atom++)
				{
					// Where u = path ends and the next character is this atom.
					if (AcceptsBefore(nb, sb, atom))
					{
						_bAccepts++;
						var aHas = AcceptsBefore(na, sa, atom);
						var s1   = Step(n1, start1, atom, live1);
						var at2  = Step(nat, sat, atom, liveAt);
						var st2  = nt is null ? [] : Step(nt, st, atom, liveT);

						if (s1.Length > 0) _s1Ok++;
						if (at2.Length > 0) _atOk++;

						if (s1.Length > 0 && at2.Length > 0 && !(nt is not null && Close(nt, st2, -1, null).Contains(nt.Accept)))
						{
							var witness = SecondPhase(n1, nat, s1, at2, live1, liveAt, [.. path, atom], nt, st2, liveT);

							if (witness is not null)
							{
								if (!aHas)
								{
									bad = $"u='{Shown(path)}' s1='{witness}'";

									break;
								}

								overlap ??= $"u='{Shown(path)}' s1='{witness}'";
							}
						}
					}

					var nbb = Step(nb, sb, atom, liveB);



					if (nbb.Length == 0)
						continue;

					var nat2 = Step(nat, sat, atom, liveAt);

					if (nat2.Length == 0)
						continue;

					var na2 = Step(na, sa, atom, null);
					var nt2 = nt is null ? [] : Step(nt, st, atom, liveT);

					if (nt is not null && Close(nt, nt2, -1, null).Contains(nt.Accept))
						continue;

					if (seen.Add(Key(nbb, na2, nat2) + "#" + string.Join(",", nt2)))
						queue.Enqueue((nbb, na2, nat2, nt2, [.. path, atom]));
				}
			}

			if (bad is not null)
				return Final("UNPROVEN", "B head reads what A does not on an H-text: " + bad, overlap, reasons);

			if (pastH is not null)
				reasons.Add($"(c)B head can read past H, e.g. after '{pastH}'");

			return Final("PROVEN", "inclusion holds on H-texts", overlap, reasons);
		}

		string? SecondPhase(Nfa n1, Nfa nat, int[] s1Start, int[] atStart, bool[] live1, bool[] liveAt, List<int> prefix, Nfa? nt, int[] stStart, bool[]? liveT)
		{
			var seen = new HashSet<string>();
			var queue = new Queue<(int[] One, int[] At, int[] T, List<int> Path)>();

			queue.Enqueue((s1Start, atStart, stStart, prefix));
			seen.Add(Key(s1Start, atStart, stStart));

			var budget = 0;

			while (queue.Count > 0)
			{
				var (s1, at, st, path) = queue.Dequeue();

				if (++budget > 20000)
					return Shown(path) + "(budget)";

				if (Close(n1, s1, -1, null).Contains(n1.Accept))
					return Shown(path);

				for (var atom = 0; atom < _atomChar.Count; atom++)
				{
					var one = Step(n1, s1, atom, live1);

					if (one.Length == 0)
						continue;

					var next = Step(nat, at, atom, liveAt);

					if (next.Length == 0)
						continue;

					var t2 = nt is null ? [] : Step(nt, st, atom, liveT);

					if (nt is not null && Close(nt, t2, -1, null).Contains(nt.Accept))
						continue;

					if (seen.Add(Key(one, next, t2)))
						queue.Enqueue((one, next, t2, [.. path, atom]));
				}
			}

			return null;
		}

		int _bAccepts, _s1Ok, _atOk, _visited;
		string _nbFirst = "", _natFirst = "";
		int _nbStates, _liveCount;

		string Final(string verdict, string why, string? overlap, List<string> reasons)
		{
			reasons.Add($"trace:atoms={_atomChar.Count},visited={_visited},bAcc={_bAccepts},s1={_s1Ok},at={_atOk}");
			var blocking = reasons.Where(static r => r.StartsWith("(d)", StringComparison.Ordinal) || r.StartsWith("over-kinds", StringComparison.Ordinal) || r.StartsWith("(c)", StringComparison.Ordinal)).ToList();

			if (verdict == "PROVEN" && blocking.Count > 0)
				verdict = "PROVEN-AUTOMATON-ONLY";

			if (verdict.StartsWith("PROVEN", StringComparison.Ordinal) && overlap is null)
				verdict += "-VACUOUS";

			return $"{verdict}\t{why}{(extended ? " [ext-shape]" : "")}\t{overlap ?? "-"}\t{string.Join(";", reasons)}";
		}

		bool Nullable(Node node)
		{
			return node switch
			{
				Node.Empty or Node.Glue or Node.Lookahead or Node.Behind or Node.Condition or Node.Guard or Node.Reading => true,
				Node.Literal literal => literal.Text.Length == 0,
				Node.Element => false,
				Node.Sequence(var parts) => parts.All(Nullable),
				Node.Choice(var alternatives) => alternatives.Any(Nullable),
				Node.Repeat(var body, var min, _) => min == 0 || Nullable(body),
				Node.Counted => true,
				Node.Atomic(var body) => Nullable(body),
				Node.Capture(_, var body) => Nullable(body),
				Node.Marked(var body, _) => Nullable(body),
				Node.Construct(var body, _) => Nullable(body),
				Node.Bind(_, var body, _) => Nullable(body),
				Node.Call(var called, _) => !graph.Nullable.TryGetValue(called, out var nullable) || nullable,
				_ => true,
			};
		}

		void Exclusions(Node node, SortedSet<string> found, HashSet<RuleSymbol> walked, bool deep)
		{
			foreach (var one in NodeWalk.Descendants(node))
			{
				if (graph.Recoveries.ContainsKey(one))
					found.Add("recover");

				switch (one)
				{
					case Node.Guard:     found.Add("guard"); break;
					case Node.Condition: found.Add("condition"); break;
					case Node.Call(var called, _) when deep && walked.Add(called) && walked.Count < 400 && graph.Bodies.TryGetValue(called, out var body):
						Exclusions(body, found, walked, deep);
						break;
				}
			}
		}
	}
}
