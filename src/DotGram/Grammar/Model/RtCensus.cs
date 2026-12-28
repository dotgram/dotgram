using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;

#pragma warning disable RS1035 // probe only: reads its switch and writes its census directly

namespace DotGram.Grammar.Model;

// PROBE ONLY (rt-census): the terminator-group census. Never merged.
static class RtCensus
{
	static readonly object Lock = new();

	internal static void Run(RecognitionGraph graph, LexicalSplit? split, object options, bool settle)
	{
		var path = Environment.GetEnvironmentVariable("DOTGRAM_RTCENSUS");

		if (string.IsNullOrEmpty(path))
			return;

		var output = new StringBuilder();
		var type   = options.GetType();
		var name   = $"{type.GetProperty("Namespace")?.GetValue(options)}.{type.GetProperty("ClassName")?.GetValue(options)}";
		var file   = type.GetProperty("FileName")?.GetValue(options);
		var lex    = type.GetProperty("Lexical")?.GetValue(options) is true;
		var carry  = type.GetProperty("Carrier")?.GetValue(options)?.ToString() ?? "?";
		var throws = type.GetProperty("ConstructionsMayThrow")?.GetValue(options) is true;
		var key    = $"{name}|{file}|{(settle ? "settled" : "plain")}|rules={graph.Rules.Count}";

		try
		{
			new Walk(graph, split, key, lex, carry, throws, output).Run();
		}
		catch (Exception e)
		{
			output.Append("ERROR\t").Append(key).Append('\t').Append(e.GetType().Name).Append(": ")
				.Append(e.Message.Replace('\n', ' ')).Append(' ').Append((e.StackTrace ?? "").Replace('\n', ' ')).Append('\n');
		}

		lock (Lock)
			File.AppendAllText(path, output.ToString());
	}

	enum EndKind { Exact, Optional, Star, Plus, Repeated, OrLook, OrNothing, Look, Nothing, Mixed, Other }

	sealed record End(EndKind Kind, string Key, string Name, string Note)
	{
		public static End Of(EndKind kind, string note)
		{
			return new End(kind, "", "", note);
		}
	}

	/// <summary>A set of token kinds (over kinds) — a bit per kind number.</summary>
	sealed class Kinds
	{
		public readonly BitArray Bits;

		public Kinds(int size)
		{
			Bits = new BitArray(size);
		}

		public bool IsEmpty
		{
			get
			{
				foreach (bool bit in Bits)
					if (bit)
						return false;

				return true;
			}
		}

		public bool Intersects(Kinds other)
		{
			for (var i = 0; i < Bits.Length; i++)
				if (Bits[i] && other.Bits[i])
					return true;

			return false;
		}

		public bool SubsetOf(Kinds other)
		{
			for (var i = 0; i < Bits.Length; i++)
				if (Bits[i] && !other.Bits[i])
					return false;

			return true;
		}

		public bool OrWith(Kinds other)
		{
			var changed = false;

			for (var i = 0; i < Bits.Length; i++)
				if (other.Bits[i] && !Bits[i])
				{
					Bits[i]  = true;
					changed = true;
				}

			return changed;
		}

		public Kinds Copy()
		{
			var copy = new Kinds(Bits.Length);

			copy.Bits.Or(Bits);

			return copy;
		}

		public IEnumerable<int> Members()
		{
			for (var i = 0; i < Bits.Length; i++)
				if (Bits[i])
					yield return i;
		}

		public string Key()
		{
			return string.Join(",", Members());
		}
	}

	sealed record Family(string Name, Kinds Open, Kinds Close)
	{
		public bool Valid { get; set; }

		public string Why { get; set; } = "";
	}

	/// <summary>
	/// What a node reads in the context-free over-approximation: nullable; per bracket family its
	/// net depth (unique, or a conflict) and its least prefix depth; the tokens read at each depth
	/// of the summed depth.
	/// </summary>
	sealed class Sum
	{
		public const int Conflict = int.MinValue;
		public const int Bottom   = int.MaxValue;
		public const int Floor    = -1000;
		public const int Range    = 12;

		public bool IsVoid;
		public bool Nullable;
		public int[] Net = [];
		public int[] Min = [];
		public Dictionary<int, Kinds> Z = [];
		public bool Clamped;
		public string? Opaque;

		public static Sum Empty(int families)
		{
			var sum = new Sum { Nullable = true, Net = new int[families], Min = new int[families] };

			return sum;
		}

		public static Sum None(int families)
		{
			var sum = new Sum { IsVoid = true, Nullable = false, Net = new int[families], Min = new int[families] };

			for (var f = 0; f < families; f++)
			{
				sum.Net[f] = Bottom;
				sum.Min[f] = Bottom;
			}

			return sum;
		}

		public int TotalNet
		{
			get
			{
				var total = 0;

				foreach (var net in Net)
				{
					if (net is Conflict or Bottom)
						return net;

					total += net;
				}

				return total;
			}
		}

		public bool SameAs(Sum other)
		{
			if (IsVoid != other.IsVoid || Nullable != other.Nullable || Clamped != other.Clamped || Opaque != other.Opaque)
				return false;

			if (!Net.SequenceEqual(other.Net) || !Min.SequenceEqual(other.Min))
				return false;

			if (Z.Count != other.Z.Count)
				return false;

			foreach (var pair210 in Z)
			{
				if (!other.Z.TryGetValue(pair210.Key, out var theirs))
					return false;

				if (!pair210.Value.SubsetOf(theirs) || !theirs.SubsetOf(pair210.Value))
					return false;
			}

			return true;
		}
	}

	sealed class Walk(
		RecognitionGraph source, LexicalSplit? split, string key, bool lexicalAsked, string carrier, bool mayThrow, StringBuilder output)
	{
		readonly RecognitionGraph _graph = split?.Syntax ?? source;
		readonly bool _kinds = split is not null;
		TerminalInventory? Inventory => split?.Inventory;
		int _size;
		List<Family> _families = [];
		List<Family> _valid = [];
		readonly Dictionary<RuleSymbol, Sum> _sums = [];
		readonly Dictionary<RuleSymbol, End> _ends = [];
		readonly HashSet<RuleSymbol> _ending = [];
		readonly HashSet<RuleSymbol> _triviaRules = [];
		readonly HashSet<string> _triviaText = [];
		readonly Dictionary<RuleSymbol, HashSet<string>> _flags = [];
		readonly Dictionary<RuleSymbol, List<bool>> _callSites = [];

		public void Run()
		{
			var mode = _kinds ? "kinds" : lexicalAsked ? "chars(lexical-requested-not-cut)" : "chars";

			foreach (var trivia in source.Trivia.Values)
				foreach (var call in NodeWalk.Descendants(trivia).OfType<Node.Call>())
					_triviaRules.Add(call.Rule);

			foreach (var trivia in source.Trivia.Values)
			{
				if (trivia is Node.Call call)
					_triviaRules.Add(call.Rule);

				_triviaText.Add(trivia.ToString());
			}

			output.Append($"GRAMMAR\t{key}\tmode={mode}\trules={_graph.Rules.Count}\tcarrier={carrier}\tmayThrow={mayThrow}\t" +
				$"context={_graph.Context is not null}\tstate={_graph.State is not null}\trecoveries={_graph.Recoveries.Count}\t" +
				$"givesBack={_graph.Rules.Count(rule => rule.GivesBack)}\n");

			if (_kinds)
			{
				_size = Inventory!.Kinds.Select(kind => kind.Number).DefaultIfEmpty(0).Max() + 2;

				foreach (var body in _graph.Bodies.Values)
					foreach (var element in NodeWalk.Descendants(body).OfType<Node.Element>())
						foreach (var range in element.Ranges)
							_size = Math.Max(_size, range.To + 2);

				foreach (var body in _graph.Bodies.Values)
					foreach (var literal in NodeWalk.Descendants(body).OfType<Node.Literal>())
						foreach (var c in literal.Text)
							_size = Math.Max(_size, c + 2);

				Families();
			}

			CallSites();
			Flags();

			if (_kinds)
				Settle();

			Census();
		}

		// ── Names ────────────────────────────────────────────────────────────────

		string KindName(int number)
		{
			var kind = Inventory!.Kinds.FirstOrDefault(one => one.Number == number);

			if (kind is null)
				return $"#{number}";

			var spelled = kind.Matched.Where(one => one is TerminalInventory.Pattern.Word or TerminalInventory.Pattern.Mark).ToList();

			return spelled.Count > 0 ? string.Join("/", spelled) : string.Join("/", kind.Matched);
		}

		/// <summary>The literal a set of kinds names, or null where it names a class.</summary>
		string? LiteralName(Kinds kinds)
		{
			var members = kinds.Members().ToList();

			if (members.Count == 0)
				return null;

			List<TerminalInventory.Pattern>? common = null;

			foreach (var member in members)
			{
				var kind = Inventory!.Kinds.FirstOrDefault(one => one.Number == member);

				if (kind is null)
					return null;

				var spelled = kind.Matched.Where(one => one is TerminalInventory.Pattern.Word or TerminalInventory.Pattern.Mark).ToList();

				common = common is null ? spelled : [.. common.Intersect(spelled)];
			}

			return common is { Count: > 0 } ? string.Join("/", common) : null;
		}

		// ── Token sets over kinds ────────────────────────────────────────────────

		Kinds OfElement(Node.Element element)
		{
			var kinds = new Kinds(_size);

			foreach (var range in element.Ranges)
				for (var k = (int)range.From; k <= range.To && k < _size; k++)
					kinds.Bits[k] = true;

			if (element.IsNegated)
			{
				kinds.Bits.Not();
				kinds.Bits[0] = false;
			}

			return kinds;
		}

		Kinds OfChar(char c)
		{
			var kinds = new Kinds(_size);

			kinds.Bits[c] = true;

			return kinds;
		}

		/// <summary>Where a node reads exactly one token, the tokens it may be; null otherwise.</summary>
		Kinds? Single(Node node, int depth = 0)
		{
			if (depth > 6)
				return null;

			switch (node)
			{
				case Node.Literal { Text.Length: 1 } literal:
					return OfChar(literal.Text[0]);
				case Node.Element element when element.References.Count == 0:
					return OfElement(element);
				case Node.Construct construct:
					return Single(construct.Body, depth + 1);
				case Node.Capture capture:
					return Single(capture.Body, depth + 1);
				case Node.Atomic atomic:
					return Single(atomic.Body, depth + 1);
				case Node.Call call when _graph.Bodies.TryGetValue(call.Rule, out var body):
					return Single(body, depth + 1);
				case Node.Choice choice when choice.Selection is null:
				{
					var all = new Kinds(_size);

					foreach (var alternative in choice.Nodes)
					{
						if (Single(alternative, depth + 1) is not { } one)
							return null;

						all.OrWith(one);
					}

					return all;
				}
				case Node.Sequence { Nodes: [Node.Lookahead look, var then] } when Single(look.Body, depth + 1) is { } seen && Single(then, depth + 1) is { } read:
				{
					var narrowed = read.Copy();

					if (look.IsPositive)
						narrowed.Bits.And(seen.Bits);
					else
						narrowed.Bits.And(seen.Copy().Bits.Not());

					return narrowed;
				}
				default:
					return null;
			}
		}

		// ── Bracket families ─────────────────────────────────────────────────────

		Kinds? KindsOfSpelling(string text)
		{
			var patterns = Inventory!.Patterns
				.Where(one => one is TerminalInventory.Pattern.Word(_, var word, var ignore) && (ignore ? string.Equals(word, text, StringComparison.OrdinalIgnoreCase) : word == text) ||
					one is TerminalInventory.Pattern.Mark(_, var mark, var ignoreMark) && (ignoreMark ? string.Equals(mark, text, StringComparison.OrdinalIgnoreCase) : mark == text))
				.ToList();

			if (patterns.Count == 0)
				return null;

			var kinds = new Kinds(_size);

			foreach (var pattern in patterns)
				foreach (var group in Inventory.KindsOf(pattern))
					for (var k = group.From; k <= group.To && k < _size; k++)
						kinds.Bits[k] = true;

			return kinds.IsEmpty ? null : kinds;
		}

		void Families()
		{
			var candidates = new List<(string Name, string[] Open, string[] Close)>
			{
				("()", ["("], [")"]),
				("[]", ["["], ["]"]),
				("{}", ["{"], ["}"]),
				("BEGIN+CASE/END", ["BEGIN", "CASE"], ["END"]),
				("BEGIN/END", ["BEGIN"], ["END"]),
				("CASE/END", ["CASE"], ["END"]),
			};

			var taken = new Kinds(_size);

			foreach (var (name, open, close) in candidates)
			{
				var opens  = open.Select(KindsOfSpelling).ToList();
				var closes = close.Select(KindsOfSpelling).ToList();

				if (opens.Any(one => one is null) || closes.Any(one => one is null))
				{
					output.Append($"FAMILY\t{key}\t{name}\tabsent\n");
					continue;
				}

				var o = new Kinds(_size);
				var c = new Kinds(_size);

				foreach (var one in opens)
					o.OrWith(one!);

				foreach (var one in closes)
					c.OrWith(one!);

				var family = new Family(name, o, c);

				Check(family);

				if (family.Valid && (o.Intersects(taken) || c.Intersects(taken)))
				{
					family.Valid = false;
					family.Why   = "overlaps a family already taken";
				}

				output.Append($"FAMILY\t{key}\t{name}\t{(family.Valid ? "valid" : "invalid")}\t" +
					$"open={string.Join(" ", o.Members().Select(KindName))}\tclose={string.Join(" ", c.Members().Select(KindName))}\t{family.Why}\n");

				_families.Add(family);

				if (family.Valid)
				{
					_valid.Add(family);
					taken.OrWith(o);
					taken.OrWith(c);
				}
			}

			// Whether END (or end) is ever read where something else could be: a name.
			if (KindsOfSpelling("END") is { } end)
			{
				var where = new List<string>();

				foreach (var rule in _graph.Rules)
				{
					if (!_graph.Bodies.TryGetValue(rule, out var body))
						continue;

					foreach (var pair492 in Reads(body))
						if (pair492.Item1.Intersects(end) && !pair492.Item1.SubsetOf(end))
						{
							where.Add(rule.Name);
							break;
						}
				}

				output.Append($"ENDNAME\t{key}\t{(where.Count == 0 ? "never-a-name" : "can-be-a-name")}\t{where.Count}\t{string.Join(" ", where.Take(12))}\n");
			}
		}

		/// <summary>
		/// Every single-token read in a body, with `?!S &amp; E` narrowed: what each element reads.
		/// </summary>
		IEnumerable<(Kinds Read, Node At)> Reads(Node body)
		{
			var list = new List<(Kinds, Node)>();

			ReadsIn(body, list);

			return list;
		}

		void ReadsIn(Node node, List<(Kinds, Node)> list)
		{
			switch (node)
			{
				case Node.Lookahead or Node.Condition or Node.Guard or Node.Behind:
					return;
				case Node.Literal literal:
					foreach (var c in literal.Text)
						list.Add((OfChar(c), node));

					return;
				case Node.Element element:
					list.Add((OfElement(element), node));
					return;
				case Node.Sequence sequence:
					for (var i = 0; i < sequence.Nodes.Count; i++)
					{
						if (sequence.Nodes[i] is Node.Lookahead look && i + 1 < sequence.Nodes.Count && Single(look.Body) is { } seen &&
							Leaf(sequence.Nodes[i + 1]) is { } leaf && Single(leaf) is { } read)
						{
							var copy = read.Copy();

							if (look.IsPositive)
								copy.Bits.And(seen.Bits);
							else
								copy.Bits.And(seen.Copy().Bits.Not());

							list.Add((copy, leaf));
							i++;
							continue;
						}

						ReadsIn(sequence.Nodes[i], list);
					}

					return;
				default:
					foreach (var child in node.Children)
						ReadsIn(child, list);

					return;
			}
		}

		static Node? Leaf(Node node)
		{
			while (true)
			{
				switch (node)
				{
					case Node.Capture capture:
						node = capture.Body;
						continue;
					case Node.Construct construct:
						node = construct.Body;
						continue;
					case Node.Literal or Node.Element:
						return node;
					default:
						return null;
				}
			}
		}

		void Check(Family family)
		{
			// Ambiguous reads: an element holding a bracket kind and something else.
			foreach (var rule in _graph.Rules)
			{
				if (!_graph.Bodies.TryGetValue(rule, out var body))
					continue;

				foreach (var pair588 in Reads(body))
				{
					var o = pair588.Item1.Intersects(family.Open);
					var c = pair588.Item1.Intersects(family.Close);

					if ((o && !pair588.Item1.SubsetOf(family.Open)) || (c && !pair588.Item1.SubsetOf(family.Close)))
					{
						family.Valid = false;
						family.Why   = $"mixed read in {rule.Name}: {Short(pair588.Item2, 80)}";

						return;
					}
				}
			}

			// Net depth per rule must be unique.
			var saved = _valid;

			_valid = [family];
			_sums.Clear();
			_firstConflict = null;

			Settle(netOnly: true);

			var bad = _sums.FirstOrDefault(one => one.Value.Net[0] == Sum.Conflict || one.Value.Opaque is not null);

			if (bad.Key is not null)
			{
				family.Valid = false;
				family.Why   = $"net depth not unique in {bad.Key.Name}{(bad.Value.Opaque is { } why ? " (" + why + ")" : "")}";

				family.Why += "; first conflict: " + _firstConflict;
			}
			else
			{
				family.Valid = true;

				var publications = _graph.Publications.Select(one => one.Rule).Distinct()
					.Where(_sums.ContainsKey)
					.Select(rule => $"{rule.Name}:net={Show(_sums[rule].Net[0])},min={Show(_sums[rule].Min[0])}");

				family.Why = "publications " + string.Join(" ", publications.Take(8));
			}

			_valid = saved;
			_sums.Clear();
		}

		string Blame(Node node, string where, HashSet<RuleSymbol> seen, int depth)
		{
			if (depth > 40)
				return where + ": deep";

			switch (node)
			{
				case Node.Construct construct:
					return Blame(construct.Body, where, seen, depth + 1);
				case Node.Capture capture:
					return Blame(capture.Body, where, seen, depth + 1);
				case Node.Atomic atomic:
					return Blame(atomic.Body, where, seen, depth + 1);
				case Node.Marked marked:
					return Blame(marked.Body, where, seen, depth + 1);
				case Node.Bind bind:
					return Blame(bind.Body, where, seen, depth + 1);
				case Node.Choice choice:
				{
					var nets = choice.Nodes.Select(one => Of(one).Net[0]).ToList();

					if (nets.All(one => one != Sum.Conflict))
						return $"{where}: choice of nets {string.Join(",", nets.Select(Show))}: " +
							string.Join(" | ", choice.Nodes.Select((one, i) => $"[{Show(nets[i])}] {Short(one, 100)}").Take(4));

					return Blame(choice.Nodes[nets.IndexOf(Sum.Conflict)], where, seen, depth + 1);
				}
				case Node.Sequence sequence:
					foreach (var part in sequence.Nodes)
						if (Of(part).Net[0] == Sum.Conflict)
							return Blame(part, where, seen, depth + 1);

					return $"{where}: sequence {Short(sequence, 120)}";
				case Node.Repeat or Node.Counted:
				{
					var body = node is Node.Repeat repeat ? repeat.Body : ((Node.Counted)node).Body;
					var net  = Of(body).Net[0];

					return net == Sum.Conflict ? Blame(body, where, seen, depth + 1) : $"{where}: repetition of net {Show(net)}: {Short(node, 120)}";
				}
				case Node.Call call when _graph.Bodies.TryGetValue(call.Rule, out var body) && seen.Add(call.Rule):
					return Blame(body, call.Rule.Name, seen, depth + 1);
				default:
					return $"{where}: {Short(node, 100)}";
			}
		}

		static string Show(int value)
		{
			return value switch
			{
				Sum.Conflict => "conflict",
				Sum.Bottom   => "none",
				Sum.Floor    => "-inf",
				_            => value.ToString(),
			};
		}

		// ── The fixpoint ─────────────────────────────────────────────────────────

		void Settle(bool netOnly = false)
		{
			_netOnly = netOnly;

			var families = _valid.Count;

			foreach (var rule in _graph.Rules)
				_sums[rule] = Sum.None(families);

			for (var round = 0; round < 400; round++)
			{
				var changed = false;

				foreach (var rule in _graph.Rules)
				{
					if (!_graph.Bodies.TryGetValue(rule, out var body))
						continue;

					var now = Of(body);
					var old = _sums[rule];

					now = Join(old, now);

					if (!now.SameAs(old))
					{
						if (_firstConflict is null && now.Net.Any(one => one == Sum.Conflict) && !old.Net.Any(one => one == Sum.Conflict))
							_firstConflict = rule.Name + " <= " + Blame(body, rule.Name, [], 0);

						_sums[rule] = now;
						changed    = true;
					}
				}

				if (!changed)
					return;
			}

			output.Append($"WARN\t{key}\tfixpoint did not settle in 400 rounds\n");
		}

		bool _netOnly;
		string? _firstConflict;

		Sum Token(Kinds read)
		{
			var families = _valid.Count;
			var sum      = new Sum { Nullable = false, Net = new int[families], Min = new int[families] };
			var total    = 0;

			for (var f = 0; f < families; f++)
			{
				if (read.Intersects(_valid[f].Open))
				{
					sum.Net[f] = read.SubsetOf(_valid[f].Open) ? 1 : Sum.Conflict;
					sum.Min[f] = 0;
					total     += 1;
				}
				else if (read.Intersects(_valid[f].Close))
				{
					sum.Net[f] = read.SubsetOf(_valid[f].Close) ? -1 : Sum.Conflict;
					sum.Min[f] = -1;
					total     -= 1;
				}
			}

			if (!_netOnly)
				sum.Z[0] = read.Copy();

			_ = total;

			return sum;
		}

		static int AddNet(int a, int b)
		{
			if (a == Sum.Bottom || b == Sum.Bottom)
				return Sum.Bottom;

			if (a == Sum.Conflict || b == Sum.Conflict)
				return Sum.Conflict;

			return a + b;
		}

		static int JoinNet(int a, int b)
		{
			if (a == Sum.Bottom)
				return b;

			if (b == Sum.Bottom)
				return a;

			return a == b ? a : Sum.Conflict;
		}

		static int JoinMin(int a, int b)
		{
			if (a == Sum.Bottom)
				return b;

			if (b == Sum.Bottom)
				return a;

			var min = Math.Min(a, b);

			return min < -Sum.Range ? Sum.Floor : min;
		}

		Sum Join(Sum a, Sum b)
		{
			var families = _valid.Count;

			if (a.IsVoid)
				return Join(b, Sum.Empty(families), keepNullable: false);

			if (b.IsVoid)
				return Join(a, Sum.Empty(families), keepNullable: false);

			return Join(a, b, keepNullable: true);
		}

		Sum Join(Sum a, Sum b, bool keepNullable)
		{
			var families = _valid.Count;

			if (a.IsVoid)
				return Sum.None(families);

			if (!keepNullable)
			{
				var copy = new Sum { Nullable = a.Nullable, Net = [.. a.Net], Min = [.. a.Min], Clamped = a.Clamped, Opaque = a.Opaque };

				foreach (var pair774 in a.Z)
					copy.Z[pair774.Key] = pair774.Value.Copy();

				return copy;
			}
			var sum      = new Sum { Nullable = a.Nullable || b.Nullable, Net = new int[families], Min = new int[families] };

			for (var f = 0; f < families; f++)
			{
				sum.Net[f] = JoinNet(a.Net[f], b.Net[f]);
				sum.Min[f] = JoinMin(a.Min[f], b.Min[f]);
			}

			foreach (var pair787 in a.Z)
				sum.Z[pair787.Key] = pair787.Value.Copy();

			foreach (var pair790 in b.Z)
			{
				if (sum.Z.TryGetValue(pair790.Key, out var mine))
					mine.OrWith(pair790.Value);
				else
					sum.Z[pair790.Key] = pair790.Value.Copy();
			}

			sum.Clamped = a.Clamped || b.Clamped;
			sum.Opaque  = a.Opaque ?? b.Opaque;

			return sum;
		}

		/// <summary>One reading of a, then one of b.</summary>
		Sum Then(Sum a, Sum b)
		{
			var families = _valid.Count;

			if (IsNone(a) || IsNone(b))
				return Sum.None(families);

			var sum = new Sum { Nullable = a.Nullable && b.Nullable, Net = new int[families], Min = new int[families] };

			for (var f = 0; f < families; f++)
			{
				sum.Net[f] = AddNet(a.Net[f], b.Net[f]);

				var shifted = a.Net[f] is Sum.Conflict ? Sum.Floor : b.Min[f] == Sum.Floor ? Sum.Floor : a.Net[f] + b.Min[f];

				sum.Min[f] = JoinMin(a.Min[f], shifted);
			}

			foreach (var pair823 in a.Z)
				sum.Z[pair823.Key] = pair823.Value.Copy();

			var shift = a.TotalNet;

			sum.Clamped = a.Clamped || b.Clamped;
			sum.Opaque  = a.Opaque ?? b.Opaque;

			if (shift == Sum.Conflict)
			{
				// Where b reads cannot be said: every token b reads may stand at any depth.
				if (b.Z.Count > 0)
				{
					sum.Clamped = true;

					var all = new Kinds(_size);

					foreach (var kinds in b.Z.Values)
						all.OrWith(kinds);

					for (var d = -Sum.Range; d <= Sum.Range; d++)
						Add(sum, d, all);
				}

				return sum;
			}

			foreach (var pair850 in b.Z)
			{
				var at = pair850.Key + shift;

				// Above the range is never depth 0 again in a prefix whose depth does not go below 0, which
				// the check asks of every prefix it passes; below it is.
				if (at > Sum.Range)
					continue;

				if (at < -Sum.Range)
				{
					sum.Clamped = true;
					continue;
				}

				Add(sum, at, pair850.Value);
			}

			return sum;
		}

		static void Add(Sum sum, int depth, Kinds kinds)
		{
			if (sum.Z.TryGetValue(depth, out var mine))
				mine.OrWith(kinds);
			else
				sum.Z[depth] = kinds.Copy();
		}

		static bool IsNone(Sum sum)
		{
			return sum.IsVoid;
		}

		Sum Star(Sum body)
		{
			// Any number of readings, none included: a fixpoint over the body's own shift.
			var families = _valid.Count;
			var acc      = Sum.Empty(families);

			for (var i = 0; i < 8; i++)
			{
				var next = Join(acc, Then(acc, body));

				if (next.SameAs(acc))
					return acc;

				acc = next;
			}

			// The body moves the depth, so its repetition has no single net depth.
			for (var f = 0; f < families; f++)
				if (body.Net[f] is not 0 and not Sum.Bottom)
					acc.Net[f] = Sum.Conflict;

			acc.Clamped = true;

			return acc;
		}

		Sum Of(Node node)
		{
			var families = _valid.Count;

			switch (node)
			{
				case Node.Empty or Node.Condition or Node.Guard or Node.Lookahead or Node.Behind or Node.Reading or Node.Glue:
					return Sum.Empty(families);
				case Node.Literal literal:
				{
					var sum = Sum.Empty(families);

					foreach (var c in literal.Text)
						sum = Then(sum, Token(OfChar(c)));

					return sum;
				}
				case Node.Element element:
				{
					var sum = Token(OfElement(element));

					if (element.References.Count > 0)
						sum.Opaque = "element with references";

					return sum;
				}
				case Node.Sequence sequence:
				{
					var sum = Sum.Empty(families);

					for (var i = 0; i < sequence.Nodes.Count; i++)
					{
						var part = sequence.Nodes[i];

						// `?!S & E`, `?=S & E` over one token: E narrowed, which is exact.
						if (part is Node.Lookahead look && i + 1 < sequence.Nodes.Count && Single(look.Body) is { } seen &&
							Leaf(sequence.Nodes[i + 1]) is { } leaf && Single(leaf) is { } read)
						{
							var copy = read.Copy();

							if (look.IsPositive)
								copy.Bits.And(seen.Bits);
							else
								copy.Bits.And(seen.Copy().Bits.Not());

							sum = Then(sum, Token(copy));
							i++;
							continue;
						}

						sum = Then(sum, Of(part));
					}

					return sum;
				}
				case Node.Choice choice:
				{
					var sum = Sum.None(families);

					foreach (var alternative in choice.Nodes)
						sum = Join(sum, Of(alternative));

					return sum;
				}
				case Node.Atomic atomic:
					return Of(atomic.Body);
				case Node.Marked marked:
					return Of(marked.Body);
				case Node.Capture capture:
					return Of(capture.Body);
				case Node.Bind bind:
					return Of(bind.Body);
				case Node.Construct construct:
					return Of(construct.Body);
				case Node.Repeat repeat:
				{
					var body = Of(repeat.Body);
					var sum  = Sum.Empty(families);

					for (var i = 0; i < repeat.Min && i < 4; i++)
						sum = Then(sum, body);

					if (repeat.Max is { } max && max <= 4)
					{
						var optional = Sum.Empty(families);
						var tail     = Sum.Empty(families);

						for (var i = repeat.Min; i < max; i++)
						{
							tail     = Then(tail, body);
							optional = Join(optional, tail);
						}

						return Then(sum, optional);
					}

					return Then(sum, Star(body));
				}
				case Node.Counted counted:
					return Star(Of(counted.Body));
				case Node.Call call:
				{
					if (_sums.TryGetValue(call.Rule, out var known))
					{
						if (call.Arguments.Count > 0)
						{
							var copy = Join(known, Sum.None(families));

							copy.Opaque ??= "call with arguments";

							return copy;
						}

						return known;
					}

					var opaque = Sum.Empty(families);

					opaque.Opaque = $"call to {call.Rule.Name} without a body";

					return opaque;
				}
				default:
				{
					var opaque = Sum.Empty(families);

					opaque.Opaque = node.GetType().Name;

					return opaque;
				}
			}
		}

		// ── Ends of alternatives ─────────────────────────────────────────────────

		bool ZeroWidth(Node node)
		{
			return node is Node.Condition or Node.Guard or Node.Empty or Node.Glue or Node.Behind or Node.Reading ||
				!_kinds && node is Node.Call call && _triviaRules.Contains(call.Rule) ||
				!_kinds && node is not (Node.Literal or Node.Element or Node.Choice or Node.Sequence) && _triviaText.Contains(node.ToString());
		}

		End EndOf(Node node, int depth)
		{
			if (depth > 8)
				return End.Of(EndKind.Other, "deep");

			switch (node)
			{
				case Node.Construct construct:
					return EndOf(construct.Body, depth + 1);
				case Node.Capture capture:
					return EndOf(capture.Body, depth + 1);
				case Node.Bind bind:
					return EndOf(bind.Body, depth + 1);
				case Node.Atomic atomic:
					return EndOf(atomic.Body, depth + 1);
				case Node.Marked marked:
					return EndOf(marked.Body, depth + 1);
				case Node.Sequence sequence:
				{
					var note = "";

					for (var i = sequence.Nodes.Count - 1; i >= 0; i--)
					{
						var part = sequence.Nodes[i];

						if (ZeroWidth(part))
						{
							note += part is Node.Guard or Node.Condition ? "when-after;" : part is Node.Call ? "trivia-after;" : "";
							continue;
						}

						if (part is Node.Lookahead)
							return End.Of(EndKind.Look, "ends with a look");

						var end = EndOf(part, depth + 1);

						return end with { Note = end.Note + note };
					}

					return End.Of(EndKind.Nothing, "empty sequence");
				}
				case Node.Choice choice:
				{
					var ends = choice.Nodes.Select(one => EndOf(one, depth + 1)).ToList();

					if (ends.All(one => one.Kind == EndKind.Exact) && ends.Select(one => one.Key).Distinct().Count() == 1)
						return ends[0] with { Note = ends[0].Note + "via-choice;" };

					var exact = ends.Where(one => one.Kind == EndKind.Exact).Select(one => one.Key).Distinct().ToList();

					if (exact.Count == 1 && ends.All(one => one.Kind is EndKind.Exact or EndKind.Look))
						return ends.First(one => one.Kind == EndKind.Exact) with { Kind = EndKind.OrLook };

					if (exact.Count == 1 && ends.All(one => one.Kind is EndKind.Exact or EndKind.Nothing))
						return ends.First(one => one.Kind == EndKind.Exact) with { Kind = EndKind.OrNothing };

					var keyed = ends.Where(one => one.Key.Length > 0).ToList();

					if (keyed.Count > 0 && keyed.Select(one => one.Key).Distinct().Count() == 1 &&
						ends.All(one => one.Key.Length > 0 || one.Kind is EndKind.Look or EndKind.Nothing))
						return new End(EndKind.Mixed, keyed[0].Key, keyed[0].Name,
							"forms " + string.Join(" | ", ends.Select(one => one.Kind.ToString())) + ";");

					return End.Of(EndKind.Mixed, "choice ends differ");
				}
				case Node.Repeat repeat:
				{
					if (repeat is { Min: 1, Max: 1 })
						return EndOf(repeat.Body, depth + 1);

					var inner = EndOf(repeat.Body, depth + 1);

					if (inner.Kind != EndKind.Exact)
						return End.Of(repeat.Min == 0 ? EndKind.Other : EndKind.Other, "ends with a repetition");

					var token = repeat.Body is Node.Literal or Node.Element || Leaf(repeat.Body) is not null;

					if (!token)
						return inner with { Kind = EndKind.Repeated };

					return inner with
					{
						Kind = repeat switch
						{
							{ Min: 0, Max: 1 } => EndKind.Optional,
							{ Min: 0 }         => EndKind.Star,
							_                  => EndKind.Plus,
						},
					};
				}
				case Node.Counted:
					return End.Of(EndKind.Other, "counted");
				case Node.Call call:
				{
					if (!_graph.Bodies.TryGetValue(call.Rule, out var body))
						return End.Of(EndKind.Other, "external call");

					if (_ends.TryGetValue(call.Rule, out var known))
						return known;

					if (!_ending.Add(call.Rule))
						return End.Of(EndKind.Other, "recursive end");

					var end = EndOf(body, depth + 1);

					_ending.Remove(call.Rule);

					end = end with { Note = end.Note + $"via {call.Rule.Name};" };

					_ends[call.Rule] = end;

					return end;
				}
				case Node.Literal literal when literal.Text.Length > 0:
				{
					if (_kinds)
					{
						var kinds = OfChar(literal.Text[^1]);

						return LiteralName(kinds) is { } spelled
							? new End(EndKind.Exact, kinds.Key(), spelled, "")
							: End.Of(EndKind.Other, "ends with a class token " + KindName(literal.Text[^1]));
					}

					var text = literal.Text + (literal.IgnoreCase ? "\"i" : "\"");

					return new End(EndKind.Exact, "\"" + text, "\"" + text, "");
				}
				case Node.Element element:
				{
					if (_kinds)
					{
						var kinds = OfElement(element);

						return LiteralName(kinds) is { } name
							? new End(EndKind.Exact, kinds.Key(), name, "")
							: End.Of(EndKind.Other, "ends with a class");
					}

					if (!element.IsNegated && element.Categories.Count == 0 && element.References.Count == 0 &&
						element.Ranges is [{ IsSingle: true } only])
						return new End(EndKind.Exact, only.ToString(), only.ToString(), "");

					return End.Of(EndKind.Other, "ends with a class");
				}
				case Node.Lookahead:
					return End.Of(EndKind.Look, "look");
				case Node.Empty:
					return End.Of(EndKind.Nothing, "none");
				default:
					return End.Of(EndKind.Other, node.GetType().Name);
			}
		}

		/// <summary>What an alternative reads before its final token, mirroring <see cref="EndOf"/>.</summary>
		Sum Before(Node node, int depth)
		{
			var families = _valid.Count;

			switch (node)
			{
				case Node.Construct construct:
					return Before(construct.Body, depth + 1);
				case Node.Capture capture:
					return Before(capture.Body, depth + 1);
				case Node.Bind bind:
					return Before(bind.Body, depth + 1);
				case Node.Atomic atomic:
					return Before(atomic.Body, depth + 1);
				case Node.Marked marked:
					return Before(marked.Body, depth + 1);
				case Node.Sequence sequence:
				{
					var last = sequence.Nodes.Count - 1;

					while (last >= 0 && ZeroWidth(sequence.Nodes[last]))
						last--;

					var sum = Of(new Node.Sequence([.. sequence.Nodes.Take(last)]));

					return Then(sum, Before(sequence.Nodes[last], depth + 1));
				}
				case Node.Choice choice:
				{
					var sum = Sum.None(families);

					foreach (var alternative in choice.Nodes)
						sum = Join(sum, Before(alternative, depth + 1));

					return sum;
				}
				case Node.Repeat repeat:
					return Before(repeat.Body, depth + 1);
				case Node.Call call:
					return Before(_graph.Bodies[call.Rule], depth + 1);
				case Node.Literal literal:
					return Of(new Node.Literal(literal.Text.Substring(0, literal.Text.Length - 1)));
				default:
					return Sum.Empty(families);
			}
		}

		/// <summary>Where in the alternative's prefix the terminator is read at depth 0: a path of rules.</summary>
		string Offending(Node node, Kinds t, int at, int depth, HashSet<RuleSymbol> seen)
		{
			if (depth > 6)
				return "…";

			switch (node)
			{
				case Node.Construct construct:
					return Offending(construct.Body, t, at, depth + 1, seen);
				case Node.Capture capture:
					return Offending(capture.Body, t, at, depth + 1, seen);
				case Node.Bind bind:
					return Offending(bind.Body, t, at, depth + 1, seen);
				case Node.Atomic atomic:
					return Offending(atomic.Body, t, at, depth + 1, seen);
				case Node.Marked marked:
					return Offending(marked.Body, t, at, depth + 1, seen);
				case Node.Repeat repeat:
					return Offending(repeat.Body, t, at, depth + 1, seen);
				case Node.Sequence sequence:
				{
					var prefix = Sum.Empty(_valid.Count);

					foreach (var part in sequence.Nodes)
					{
						var here  = prefix.TotalNet;
						var local = here is Sum.Conflict or Sum.Bottom ? at : at - here;
						var sum   = Of(part);

						if (sum.Z.TryGetValue(local, out var read) && read.Intersects(t))
							return Short(part, 60) + " > " + Offending(part, t, local, depth + 1, seen);

						prefix = Then(prefix, sum);
					}

					return "?";
				}
				case Node.Choice choice:
				{
					foreach (var alternative in choice.Nodes)
					{
						var sum = Of(alternative);

						if (sum.Z.TryGetValue(at, out var read) && read.Intersects(t))
							return Offending(alternative, t, at, depth + 1, seen);
					}

					return "?";
				}
				case Node.Call call:
				{
					if (!seen.Add(call.Rule) || !_graph.Bodies.TryGetValue(call.Rule, out var body))
						return call.Rule.Name;

					return call.Rule.Name + " > " + Offending(body, t, at, depth + 1, seen);
				}
				default:
					return Short(node, 40);
			}
		}

		// ── Flags through calls (exclusions) ─────────────────────────────────────

		HashSet<string> DirectFlags(Node body)
		{
			var flags = new HashSet<string>();

			foreach (var node in NodeWalk.Descendants(body))
			{
				switch (node)
				{
					case Node.Repeat when _graph.Recoveries.ContainsKey(node):
						flags.Add("recover");
						break;
					case Node.Guard guard:
						flags.Add(guard.Text.Contains("context") ? "when-context" : "when");
						break;
					case Node.Condition:
						flags.Add("condition");
						break;
					case Node.Marked:
						flags.Add("with-state");
						break;
					case Node.Construct { How: Construction.Expression expression }:
						flags.Add(expression.Text.Contains("context") ? "=>context" : "=>");
						break;
					case Node.Bind:
						flags.Add("bind");
						break;
					case Node.Same:
						flags.Add("backref");
						break;
				}
			}

			return flags;
		}

		void Flags()
		{
			foreach (var rule in _graph.Rules)
				_flags[rule] = _graph.Bodies.TryGetValue(rule, out var body) ? DirectFlags(body) : [];

			var calls = _graph.Rules.ToDictionary(
				rule => rule,
				rule => _graph.Bodies.TryGetValue(rule, out var body)
					? NodeWalk.Descendants(body).OfType<Node.Call>().Select(call => call.Rule).Where(_flags.ContainsKey).Distinct().ToList()
					: []);

			var changed = true;

			while (changed)
			{
				changed = false;

				foreach (var rule in _graph.Rules)
					foreach (var callee in calls[rule])
						foreach (var flag in _flags[callee])
							if (_flags[rule].Add(flag))
								changed = true;
			}
		}

		HashSet<string> FlagsOf(Node alternative, out HashSet<string> direct)
		{
			direct = DirectFlags(alternative);

			var all = new HashSet<string>(direct);

			foreach (var call in NodeWalk.Descendants(alternative).OfType<Node.Call>())
				if (_flags.TryGetValue(call.Rule, out var flags))
					all.UnionWith(flags);

			return all;
		}

		// ── Call sites, for "already sealed" over characters ─────────────────────

		void CallSites()
		{
			foreach (var rule in _graph.Rules)
				if (_graph.Bodies.TryGetValue(rule, out var body))
					Sites(body, false);

			foreach (var publication in _graph.Publications)
				if (!_callSites.ContainsKey(publication.Rule))
					_callSites[publication.Rule] = [];

			foreach (var publication in _graph.Publications)
				_callSites[publication.Rule].Add(false);
		}

		void Sites(Node node, bool braced)
		{
			if (node is Node.Call call)
			{
				if (!_callSites.TryGetValue(call.Rule, out var list))
					_callSites[call.Rule] = list = [];

				list.Add(braced);
			}

			var inner = braced || node is Node.Atomic;

			foreach (var child in node.Children)
				Sites(child, inner);
		}

		// ── The census ───────────────────────────────────────────────────────────

		void Census()
		{
			var choices    = 0;
			var switches   = 0;
			var candidates = new Dictionary<string, int[]>();
			var names      = new Dictionary<string, string>();

			foreach (var rule in _graph.Rules)
			{
				if (!_graph.Bodies.TryGetValue(rule, out var body))
					continue;

				var site = 0;

				Visit(body, rule, [], ref site, ref choices, ref switches, candidates, names);
			}

			output.Append($"COUNTS\t{key}\tchoices={choices}\tswitches={switches}\n");

			foreach (var pair1430 in candidates.OrderByDescending(one => one.Value[0]))
				output.Append($"CAND\t{key}\t{names[pair1430.Key]}\t" +
					string.Join("\t", Enum.GetNames(typeof(EndKind)).Select((kind, i) => $"{kind}={pair1430.Value[i]}")) + "\n");
		}

		readonly record struct Frame(Node Node, int Index);

		void Visit(
			Node node, RuleSymbol rule, List<Frame> path, ref int site, ref int choices, ref int switches,
			Dictionary<string, int[]> candidates, Dictionary<string, string> names)
		{
			if (node is Node.Choice choice)
			{
				site++;

				if (choice.Selection is not null)
					switches++;
				else
				{
					choices++;
					Choice(choice, rule, path, site, candidates, names);
				}
			}

			var children = node.Children.ToList();

			for (var i = 0; i < children.Count; i++)
			{
				path.Add(new Frame(node, i));
				Visit(children[i], rule, path, ref site, ref choices, ref switches, candidates, names);
				path.RemoveAt(path.Count - 1);
			}
		}

		void Choice(
			Node.Choice choice, RuleSymbol rule, List<Frame> path, int site,
			Dictionary<string, int[]> candidates, Dictionary<string, string> names)
		{
			var ends = choice.Nodes.Select(one => EndOf(one, 0)).ToList();

			foreach (var end in ends)
			{
				if (end.Key.Length == 0)
					continue;

				if (!candidates.TryGetValue(end.Key, out var counts))
				{
					candidates[end.Key] = counts = new int[11];
					names[end.Key]      = end.Name;
				}

				counts[(int)end.Kind]++;
			}

			// Runs of consecutive alternatives that end exactly with one token.
			var i = 0;

			while (i < ends.Count)
			{
				if (ends[i].Kind != EndKind.Exact)
				{
					i++;
					continue;
				}

				var j = i;

				while (j + 1 < ends.Count && ends[j + 1].Kind == EndKind.Exact && ends[j + 1].Key == ends[i].Key)
					j++;

				if (j > i)
					Group(choice, rule, path, site, i, j, ends[i]);
				else
					output.Append($"SINGLE\t{key}\t{rule.Name}\t{site}\t{i}\t{ends[i].Name}\n");

				i = j + 1;
			}
		}

		void Group(Node.Choice choice, RuleSymbol rule, List<Frame> path, int site, int from, int to, End end)
		{
			var alternatives = choice.Nodes.Skip(from).Take(to - from + 1).ToList();
			var shapes       = string.Join(" | ", alternatives.Select(one => Short(one, 70)));
			var exclusions   = new SortedSet<string>();
			var directAll    = new SortedSet<string>();

			foreach (var alternative in alternatives)
			{
				var flags = FlagsOf(alternative, out var direct);

				foreach (var flag in flags)
					exclusions.Add(flag);

				foreach (var flag in direct)
					directAll.Add(flag);
			}

			// Bindings made in the group read after the choice.
			var bound = new HashSet<TextBinding>(alternatives.SelectMany(one => NodeWalk.Descendants(one).OfType<Node.Bind>()).Select(one => one.Binding));

			if (bound.Count > 0 && _graph.Bodies.TryGetValue(rule, out var ruleBody))
			{
				var inside = new HashSet<Node>(alternatives.SelectMany(NodeWalk.Descendants), NodeIdentity.Instance);

				if (NodeWalk.Descendants(ruleBody).OfType<Node.Same>().Any(same => bound.Contains(same.Binding) && !inside.Contains(same)))
					exclusions.Add("binding-read-after");
			}

			// Back-references to bindings made outside the group.
			foreach (var alternative in alternatives)
			{
				var made = new HashSet<TextBinding>(NodeWalk.Descendants(alternative).OfType<Node.Bind>().Select(one => one.Binding));

				if (NodeWalk.Descendants(alternative).OfType<Node.Same>().Any(same => !made.Contains(same.Binding)))
					exclusions.Add("backref-outside");
			}

			// Already sealed?
			var braced   = path.Any(frame => frame.Node is Node.Atomic);
			var followed = false;

			for (var k = path.Count - 1; k >= 0; k--)
			{
				if (path[k].Node is Node.Sequence sequence &&
					sequence.Nodes.Skip(path[k].Index + 1).Any(one => !ZeroWidth(one) && one is not Node.Construct { Body: Node.Empty }))
				{
					followed = true;
					break;
				}

				if (path[k].Node is Node.Repeat)
				{
					followed = true;
					break;
				}
			}

			string sealedBy;

			if (_kinds)
				sealedBy = !rule.GivesBack ? "over-kinds (rule not marked ?)" : braced ? "braces in the rule" : !followed ? "nothing after it in the ? rule" : "no";
			else
			{
				var sites = _callSites.TryGetValue(rule, out var list) ? list : [];

				sealedBy = braced ? "braces in the rule"
					: !followed && sites.Count > 0 && sites.All(one => one) ? "every call site braced"
					: !followed && sites.Count == 0 ? "rule never called"
					: "no";
			}

			// The check.
			string verdict;
			var    detail = "";
			var    depthK = "";

			if (!_kinds)
				verdict = "over-characters";
			else
			{
				var t     = KindsFromKey(end.Key);
				var fails = new List<string>();
				var ks    = new HashSet<int>();

				for (var a = 0; a < alternatives.Count; a++)
				{
					var before = Before(alternatives[a], 0);
					var why    = new List<string>();

					if (before.Opaque is { } opaque)
						why.Add("opaque: " + opaque);

					for (var f = 0; f < _valid.Count; f++)
					{
						if (before.Net[f] == Sum.Conflict)
							why.Add($"{_valid[f].Name} net not unique");
						else if (before.Net[f] != 0 && before.Net[f] != Sum.Bottom)
							why.Add($"{_valid[f].Name} net {before.Net[f]} before the terminator");

						if (before.Min[f] < 0 && before.Min[f] != Sum.Conflict)
							why.Add($"{_valid[f].Name} dips to {Show(before.Min[f])}");
					}

					var total = before.TotalNet;

					ks.Add(total);

					if (before.Z.TryGetValue(0, out var zero) && zero.Intersects(t))
						why.Add("terminator at depth 0 at " + Offending(alternatives[a], t, 0, 0, []));

					if (before.Clamped)
						why.Add("clamped");

					if (why.Count > 0)
						fails.Add($"alt{from + a}: {string.Join("; ", why)}");

					// Generalized: the first terminator at depth k, k the alternative's own nesting.
					if (total is not (Sum.Conflict or Sum.Bottom) && total != 0)
					{
						var atK = before.Z.TryGetValue(total, out var zk) && zk.Intersects(t);

						depthK += $"alt{from + a}:k={total}{(atK ? ",t-at-k" : ",ok")};";
					}
				}

				verdict = fails.Count == 0 ? "pass" : "fail";
				detail  = string.Join(" || ", fails);

				if (ks.Count > 1)
					depthK += "k-differs;";
			}

			output.Append($"GROUP\t{key}\t{rule.Name}\t{site}\t{from}..{to}\t{end.Name}\t{verdict}\t" +
				$"excl={string.Join(",", exclusions)}\tdirect={string.Join(",", directAll)}\tgivesBack={rule.GivesBack}\tbraced={braced}\tfollowed={followed}\t" +
				$"sealed={sealedBy}\tnotes={string.Join(",", alternatives.Select(one => EndOf(one, 0).Note).Distinct())}\t" +
				$"detail={detail}\tdepthK={depthK}\tshapes={shapes}\n");
		}

		Kinds KindsFromKey(string key)
		{
			var kinds = new Kinds(_size);

			foreach (var part in key.Split(','))
				if (int.TryParse(part, out var k) && k < _size)
					kinds.Bits[k] = true;

			return kinds;
		}

		static string Short(object o, int max)
		{
			var text = (o.ToString() ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

			return text.Length <= max ? text : text.Substring(0, max) + "…";
		}
	}
}
