using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DotGram.Tests.RuleValues;

/// <summary>The evaluation of an input: it parses the input by the grammar, then reads the value off the route the parse took.</summary>
sealed partial class Grammar
{
	/// <summary>A parsed region: the expression and where it lies; a call also holds the rule it matched and that rule's tree.</summary>
	sealed class Node(Expr expr, int start, int end)
	{
		public Expr Expr { get; } = expr;

		public int Start { get; } = start;

		public int End { get; } = end;

		public List<Node> Kids { get; } = [];

		public Rule? Rule { get; init; }

		public Node? Body { get; init; }

		/// <summary>The tree is a step of a left-recursive rule.</summary>
		public bool Step { get; init; }
	}

	/// <summary>A capture of bytes fills a constructor parameter that takes no bytes.</summary>
	sealed class BytesIntoConstructor : Exception;

	sealed class Evaluation(Grammar grammar, Mode mode, string input)
	{
		readonly Dictionary<string, string> _bound = [];

		public Expectation Run()
		{
			var start = grammar.Start;
			var root  = Alternatives(start, 0).FirstOrDefault(m => m.End == input.Length);

			if (root is null)
				return new Expectation(Source.NoMatch, null, null, null, start.Groups[0].Row);

			return new Expectation(start.Groups[0].Source, Eval(start, root).Print, null, null, start.Groups[0].Row);
		}

		// ---- Matching: ordered choice and greedy repetition, each given back when what follows fails, and a left-recursive
		// rule as its seed and steps. Every way a piece can match is tried in the order of preference. ----

		IEnumerable<Node> Alternatives(Rule rule, int position)
		{
			if (!rule.LeftRecursive)
			{
				foreach (var alternative in rule.Alternatives)
					foreach (var matched in Match(alternative, position, rule))
						yield return matched;

				yield break;
			}

			foreach (var seed in rule.Seeds)
				foreach (var matched in Match(seed, position, rule))
					foreach (var grown in Grow(matched, rule))
						yield return grown;
		}

		// A step that moves on is taken as often as it can be, and given back one at a time.
		IEnumerable<Node> Grow(Node current, Rule rule)
		{
			foreach (var step in rule.Steps)
				foreach (var next in MatchStep(step, current, rule))
					if (next.End > current.End)
						foreach (var grown in Grow(next, rule))
							yield return grown;

			yield return current;
		}

		IEnumerable<Node> MatchStep(Expr alternative, Node previous, Rule rule)
		{
			var items = ((Sequence)alternative).Items;
			var self  = new Node(items[0], previous.Start, previous.End) { Rule = rule, Body = previous };

			foreach (var kids in MatchItems(items, 1, Seam(previous.End), rule, [self]))
			{
				var whole = new Node(alternative, previous.Start, kids[^1].End) { Step = true };

				whole.Kids.AddRange(kids);

				yield return whole;
			}
		}

		// The ways through items from the given one on, after the kids matched so far.
		IEnumerable<List<Node>> MatchItems(Expr[] items, int index, int at, Rule rule, List<Node> kids)
		{
			if (index == items.Length)
			{
				yield return kids;
				yield break;
			}

			// No trivia is woven before a guard, which reads nothing: what stands before it ends where its last operand did.
			foreach (var inner in Match(items[index], at, rule))
				foreach (var all in MatchItems(items, index + 1, index + 1 < items.Length && items[index + 1] is Guard or SwitchOn ? inner.End : Seam(inner.End), rule, [.. kids, inner]))
					yield return all;
		}

		// Trivia, where the grammar declares it, is read between the operands of a sequence.
		int Seam(int position)
		{
			while (grammar._shape.Trivia && position < input.Length && input[position] == ' ')
				position++;

			return position;
		}

		IEnumerable<Node> Match(Expr expr, int position, Rule rule)
		{
			switch (expr)
			{
				case Literal literal:
					if (position + literal.Text.Length <= input.Length && string.CompareOrdinal(input, position, literal.Text, 0, literal.Text.Length) == 0)
						yield return new Node(expr, position, position + literal.Text.Length);

					break;

				case Lexeme:
					if (Letters(position, 2) is { } end)
						yield return new Node(expr, position, end);

					break;

				case AnyItems any:
					if (position + any.Count <= input.Length)
						yield return new Node(expr, position, position + any.Count);

					break;

				case Guard or SwitchOn:
					yield return new Node(expr, position, position);
					break;

				case TriviaRef:
					yield return new Node(expr, position, Seam(position));
					break;

				case BackRef backRef:
				{
					var text = _bound[backRef.Name];

					if (position + text.Length <= input.Length && string.CompareOrdinal(input, position, text, 0, text.Length) == 0)
						yield return new Node(expr, position, position + text.Length);

					break;
				}

				case Call call:
					if (MatchLeaf(call, position) is { } leaf)
						yield return leaf;

					break;

				case SelfCall:
					foreach (var body in Alternatives(rule, position))
						yield return new Node(expr, position, body.End) { Rule = rule, Body = body };

					break;

				case RuleRef reference:
					foreach (var body in Alternatives(reference.Rule, position))
						yield return new Node(expr, position, body.End) { Rule = reference.Rule, Body = body };

					break;

				case Named named:
					foreach (var inner in Match(named.Inner, position, rule))
						yield return Around(expr, inner);

					break;

				case Bind bind:
					foreach (var inner in Match(bind.Inner, position, rule))
					{
						_bound[bind.Name] = input.Substring(inner.Start, inner.End - inner.Start);

						yield return Around(expr, inner);
					}

					break;

				case Group group:
					foreach (var inner in Match(group.Inner, position, rule))
						yield return inner;

					break;

				case Sequence sequence:
					foreach (var kids in MatchItems(sequence.Items, 0, position, rule, []))
					{
						var whole = new Node(expr, position, kids.Count == 0 ? position : kids[^1].End);

						whole.Kids.AddRange(kids);

						yield return whole;
					}

					break;

				case Choice choice:
					foreach (var alternative in choice.Alternatives)
						foreach (var inner in Match(alternative, position, rule))
							yield return Around(expr, inner);

					break;

				case Wrapped wrapped:
					foreach (var matched in MatchWrapped(wrapped, position, rule))
						yield return matched;

					break;

				default:
					throw new InvalidOperationException(expr.GetType().Name);
			}
		}

		static Node Around(Expr expr, Node inner)
		{
			var node = new Node(expr, inner.Start, inner.End);

			node.Kids.Add(inner);

			return node;
		}

		IEnumerable<Node> MatchWrapped(Wrapped wrapped, int position, Rule rule)
		{
			switch (wrapped.Wrap)
			{
				case Wrap.Optional:
					foreach (var inner in Match(wrapped.Inner, position, rule))
						yield return Around(wrapped, inner);

					yield return new Node(wrapped, position, position);
					break;

				case Wrap.Star or Wrap.Plus:
					foreach (var kids in Turns(wrapped, position, rule, []))
						if (kids.Count > 0 || wrapped.Wrap == Wrap.Star)
						{
							var node = new Node(wrapped, position, kids.Count == 0 ? position : kids[^1].End);

							node.Kids.AddRange(kids);

							yield return node;
						}

					break;

				case Wrap.Zero:
					yield return new Node(wrapped, position, position);
					break;

				case Wrap.Ahead:
					if (Match(wrapped.Inner, position, rule).Any())
						yield return new Node(wrapped, position, position);

					break;

				default:
					if (!Match(wrapped.Inner, position, rule).Any())
						yield return new Node(wrapped, position, position);

					break;
			}
		}

		// The turns of a repetition: as many as can be read first, then one fewer at a time.
		IEnumerable<List<Node>> Turns(Wrapped wrapped, int position, Rule rule, List<Node> kids)
		{
			// Trivia is read between the turns of a sequence and of a rule that has a value, as between operands, and nowhere
			// else, over tokens as over characters (§4.5): the lexer skipped it, but the reading asks the tokens whether two
			// turns with no seam between them touch.
			var at = kids.Count == 0 ? position : Spaced(wrapped.Inner) ? Seam(kids[^1].End) : kids[^1].End;

			foreach (var turn in Match(wrapped.Inner, at, rule))
				if (turn.End > at)
					foreach (var more in Turns(wrapped, position, rule, [.. kids, turn]))
						yield return more;

			yield return kids;
		}

		static bool Spaced(Expr turn)
		{
			return turn switch
			{
				Sequence      => true,
				Group group   => Spaced(group.Inner),
				Named named   => Spaced(named.Inner),
				Call call     => call.Rule.Type is not null,
				RuleRef or SelfCall => true,
				_             => false,
			};
		}

		int? Letters(int position, int count)
		{
			return Scan(position, count, static c => c is >= 'a' and <= 'z');
		}

		int? Digits(int position, int count)
		{
			return Scan(position, count, static c => c is >= '0' and <= '9');
		}

		int? Scan(int position, int count, Func<char, bool> test)
		{
			if (position + count > input.Length)
				return null;

			for (var i = 0; i < count; i++)
				if (!test(input[position + i]))
					return null;

			return position + count;
		}

		// The shape of what each helper that is a single token reads.
		Node? MatchLeaf(Call call, int position)
		{
			int? end = call.Rule.Name switch
			{
				"Num" or "Dg" => Digits(position, 2),
				"Ch"          => Letters(position, 1),
				"Zw"          => position,
				"Esc"         => position + 2 <= input.Length && string.CompareOrdinal(input, position, "\\n", 0, 2) == 0 ? position + 2 : null,
				"Pair"        => Digits(position, 2) is { } a && a < input.Length && input[a] == '=' ? Digits(a + 1, 2) : null,
				_             => Letters(position, 2),
			};

			return end is { } e ? new Node(call, position, e) : null;
		}

		// ---- Values ----

		Val Leaf(string name, int start, int end)
		{
			var text = input.Substring(start, end - start);

			return name switch
			{
				"Word"        => Val.Str("W:" + text),
				"Zw"          => Val.Str("M"),
				"Nm" or "Dg"  => Val.Str(text),
				"Num"         => Val.Int(int.Parse(text, CultureInfo.InvariantCulture)),
				"O"           => new Val("object", "O:" + text, "\"O:" + text + "\""),
				"Ch"          => Val.Char('c'),
				"Esc"         => Val.Char('\n'),
				"Bx"          => Val.Host("Box", "box:" + text),
				"Bxa"         => Val.Host("Box", "box:A" + text),
				"Lf"          => Val.Host("Pr", "pr:" + text),
				"Lfa"         => Val.Host("Pr", "pr:A" + text),
				"Item"        => Val.Host("Item", "Item{X=\"" + text + "\"}"),
				"Pair"        => Val.Host("Pair", "Pair{A=" + text.Substring(0, 2) + ",B=" + text.Substring(3, 2) + "}"),
				"Sp"          => Val.Span(start + 100, end + 100),
				"Span" or "Gs" => Val.Span(start, end),
				_             => mode == Mode.B ? Val.Bytes(text) : Val.Str(text),
			};
		}

		/// <summary>The value of a call: a helper's, or the value of the rule it called.</summary>
		Val Value(Node call)
		{
			return call.Expr is Call c ? Leaf(c.Rule.Name, call.Start, call.End) : Eval(call.Rule!, call.Body!);
		}

		Val Eval(Rule rule, Node node)
		{
			switch (rule.Kind)
			{
				case Kind.S:
					return Val.Span(node.Start, node.End);

				case Kind.C:
				{
					var text = new StringBuilder();

					// A string whose every piece is its own text is the text it matched.
					if (rule.OwnText || !grammar.Impure(rule))
						text.Append(input, node.Start, node.End - node.Start);
					else
						Joined(node, text);

					return mode == Mode.B ? Val.Bytes(text.ToString()) : Val.Str(text.ToString());
				}

				case Kind.A:
				{
					var items = new List<Val>();

					Collect(node, rule.Type!, items);

					return Val.Array(items);
				}

				case Kind.Untyped:
					return EvalGenerated(rule, node);

				default:
					return EvalO(rule, node);
			}
		}

		// An untyped rule that writes names is a type of its own: one member per name, in the order the names are written,
		// each holding what its name captured (the text, or the value of the call). A name the route did not take is null. A
		// name captured more than once, or written under a repetition, accumulates over the captures: text is joined and spans
		// make an array; a capture of another type is not modelled, and the caller then has no exact value.
		Val EvalGenerated(Rule rule, Node node)
		{
			var captures = new Dictionary<string, List<(Val Value, bool Text)>>(StringComparer.Ordinal);
			var visited  = new HashSet<string>(StringComparer.Ordinal);

			void Capture(Node at)
			{
				var one = new Dictionary<string, Val>(StringComparer.Ordinal);

				Captures(at, null, one);

				foreach (var (name, value) in one)
				{
					if (!captures.TryGetValue(name, out var list))
						captures[name] = list = [];

					list.Add((value, at.Expr is not Named named || grammar.KindOfCapture(named.Inner, rule) == "text"));
				}
			}

			// Every name of the route counts, those written inside another name's expression too.
			void Gather(Node at)
			{
				switch (at.Expr)
				{
					case Named own:
						// A name written inside its own expression is not modelled.
						if (Walk([own.Inner], true).OfType<Named>().Any(n => n.Name == own.Name))
							throw new InvalidOperationException("the oracle does not model a name inside its own expression: " + own.Name);

						Capture(at);

						foreach (var kid in at.Kids)
							Gather(kid);

						break;

					case Wrapped { Wrap: Wrap.Zero }:
						Capture(at);
						break;

					case Wrapped { Wrap: Wrap.Ahead or Wrap.NotAhead }:
						break;

					case Wrapped { Wrap: Wrap.Star or Wrap.Plus } turns:
						visited.UnionWith(Walk([turns.Inner], true).OfType<Named>().Select(static n => n.Name));

						foreach (var kid in at.Kids)
							Gather(kid);

						break;

					default:
						foreach (var kid in at.Kids)
							Gather(kid);

						break;
				}
			}

			Gather(node);

			var named   = Walk(rule.Alternatives, true).OfType<Named>().ToList();
			var written = named.Select(static n => n.Name).Distinct().ToList();

			// The names written in a repetition with no choice or option between them and the repetition.
			var direct = new HashSet<string>(StringComparer.Ordinal);

			void Straight(Expr at)
			{
				switch (at)
				{
					case Named own:
						direct.Add(own.Name);
						Straight(own.Inner);
						break;

					case Sequence sequence:
						foreach (var item in sequence.Items)
							Straight(item);

						break;

					case Group group:
						Straight(group.Inner);
						break;

					case Wrapped { Wrap: Wrap.Star or Wrap.Plus } inner:
						Straight(inner.Inner);
						break;
				}
			}

			foreach (var turns in Walk(rule.Alternatives, true).OfType<Wrapped>().Where(static w => w.Wrap is Wrap.Star or Wrap.Plus))
				Straight(turns.Inner);

			var repeated = Walk(rule.Alternatives, true).OfType<Wrapped>().Where(static w => w.Wrap is Wrap.Star or Wrap.Plus)
				.SelectMany(w => Walk([w.Inner], true).OfType<Named>()).Select(static n => n.Name).ToHashSet(StringComparer.Ordinal);

			if (written.Count == 0)
				throw new InvalidOperationException("the oracle does not model the generated type of " + rule.Name);

			string Member(string name)
			{
				var list = captures.GetValueOrDefault(name) ?? [];
				var many = repeated.Contains(name);

				if (list.Count == 0)
				{
					// A name of an alternative or option the route did not take is null. A text name written straight in a repetition
					// that took no turn is an empty text.
					var text = named.Where(n => n.Name == name).All(n => grammar.KindOfCapture(n.Inner, rule) == "text");

					if (!many)
						return "<null>";

					if (text)
						return visited.Contains(name) && direct.Contains(name) ? "\"\"" : "<null>";

					throw new InvalidOperationException("the oracle does not model an empty repetition of " + name);
				}

				if (list.Count == 1 && !many)
					return list[0].Value.Print;

				// Over the turns text is joined and spans make an array; what else a call gives is not modelled.
				if (list.All(static c => c.Text && c.Value.Type == "string"))
					return Val.Str(string.Concat(list.Select(static c => c.Value.Raw))).Print;

				if (list.All(static c => c.Text && c.Value.Type == "bytes"))
					return Val.Bytes(string.Concat(list.Select(static c => c.Value.Raw))).Print;

				if (list.All(static c => c.Value.Type == "SourceSpan"))
					return Val.Array([.. list.Select(static c => c.Value)]).Print;

				throw new InvalidOperationException("the oracle does not model the accumulation of " + name);
			}

			var members = written.Select(n => char.ToUpperInvariant(n[0]) + n[1..] + "=" + Member(n)).ToList();

			return Val.Host(rule.Name, rule.Name + "{" + string.Join(",", members) + "}");
		}

		// Rule C: the pieces of the route, joined, and between two pieces that give any, the input from where the first one's
		// own reading ends to where the second begins: the trivia read there, the trivia a joined string read after its last
		// piece included. Nothing before the first such piece or after the last. Names change nothing; lookaheads, {0} and
		// guards give nothing, and an untyped rule is read as if written in place.
		void Joined(Node node, StringBuilder into)
		{
			var pieces = new List<(int Start, int End, string Text)>();

			Join(node, pieces);

			var last = -1;

			foreach (var (start, end, text) in pieces)
			{
				if (text.Length == 0)
					continue;

				if (last >= 0 && start > last)
					into.Append(input, last, start - last);

				into.Append(text);
				last = end;
			}
		}

		void Join(Node node, List<(int Start, int End, string Text)> into)
		{
			switch (node.Expr)
			{
				case Literal or Lexeme or AnyItems:
					into.Add((node.Start, node.End, input.Substring(node.Start, node.End - node.Start)));
					break;

				case Call c:
					into.Add((node.Start, node.End, Leaf(c.Rule.Name, node.Start, node.End).Raw));
					break;

				// A typed rule's piece ends where its own reading does: the trivia a joined string read after its last piece is
				// not its text, and is the input between it and the piece after it. A string that is its own text is the text it
				// matched, that trivia included.
				case SelfCall or RuleRef:
					if (node.Rule!.Kind == Kind.Untyped)
						Join(node.Body!, into);
					else
						into.Add((node.Start, node.Rule.Kind == Kind.C && !node.Rule.OwnText && grammar.Impure(node.Rule) ? OwnEnd(node.Body!) : node.End,
							Eval(node.Rule, node.Body!).Raw));

					break;

				case BackRef:
					into.Add((node.Start, node.End, input.Substring(node.Start, node.End - node.Start)));
					break;

				case Bind:
					Join(node.Kids[0], into);
					break;

				case Wrapped { Wrap: Wrap.Ahead or Wrap.NotAhead or Wrap.Zero } or Guard or SwitchOn or TriviaRef:
					break;

				default:
					foreach (var kid in node.Kids)
						Join(kid, into);

					break;
			}
		}

		// Where what a node read ends, the trivia after its last piece of input left out; where it read none, where it begins.
		static int OwnEnd(Node node)
		{
			var end = -1;

			Last(node, ref end);

			return end < 0 ? node.Start : end;
		}

		static void Last(Node node, ref int end)
		{
			switch (node.Expr)
			{
				case TriviaRef:
					break;

				// A call that reads nothing and gives a text stands where it is read, the trivia before it read.
				case Call:
					end = Math.Max(end, node.End);
					break;

				case Literal or Lexeme or AnyItems or BackRef:
					if (node.End > node.Start)
						end = Math.Max(end, node.End);

					break;

				case SelfCall or RuleRef:
					Last(node.Body!, ref end);
					break;

				default:
					foreach (var kid in node.Kids)
						Last(kid, ref end);

					break;
			}
		}

		// Rule A: the value of every call of the element type, in order; the value so far of a left-recursive rule is its elements.
		void Collect(Node node, string element, List<Val> into)
		{
			switch (node.Expr)
			{
				case Call c:
					if (LeafInfo(c.Rule.Name).Type == element)
						into.Add(Leaf(c.Rule.Name, node.Start, node.End));

					break;

				case SelfCall:
					into.AddRange(Eval(node.Rule!, node.Body!).Items!);
					break;

				case RuleRef:
					if (node.Rule!.Kind == Kind.Untyped)
						Collect(node.Body!, element, into);
					else if (node.Rule.Type == element && node.Rule.Kind == Kind.A)
						into.AddRange(Eval(node.Rule, node.Body!).Items!);
					else if (node.Rule.Type == element)
						into.Add(Eval(node.Rule, node.Body!));

					break;

				case Wrapped { Wrap: Wrap.Ahead or Wrap.NotAhead or Wrap.Zero } or Guard or SwitchOn:
					break;

				default:
					foreach (var kid in node.Kids)
						Collect(kid, element, into);

					break;
			}
		}

		// Rule O: the one operand, or the construction the names fill. A step of a left-recursive rule reads the value so far as its call.
		Val EvalO(Rule rule, Node node)
		{
			var decision = rule.Groups[node.Step ? 1 : 0];

			if (decision.Source == Source.Operand)
			{
				var operands = new List<Node>();

				Operands(node, rule, false, operands);

				if (operands.Count != 1)
					throw new InvalidOperationException("the oracle read " + operands.Count + " operands where the rule has one on every route");

				return Value(operands[0]);
			}

			var captured = new Dictionary<string, Val>(StringComparer.Ordinal);

			Captures(node, Parameters(rule.Type), captured);

			// Over bytes a text capture is a span of bytes: no constructor of a host type takes it, and C# says so, whether or
			// not the route made it.
			if (mode == Mode.B && captured.Keys.Concat(grammar.NamesMade(node.Expr, rule)).Any(n => grammar.NameIsText(rule, n)))
				throw new BytesIntoConstructor();

			switch (rule.Type)
			{
				case "Box":
					// The constructor is C#'s to pick: a name `inner` that holds text binds Box(string), as `name` does.
					return captured.TryGetValue("inner", out var inner) && inner.Type == "Box"
						? Val.Host("Box", "box:[" + inner.Raw + "]")
						: captured.TryGetValue("inner", out var text) ? Val.Host("Box", "box:" + text.Raw)
						: Val.Host("Box", "box:" + captured["name"].Raw);

				case "Pr":
					return Val.Host("Pr", "pr:" + (captured.TryGetValue("t", out var t) ? t.Raw : "")
						+ (captured.TryGetValue("l", out var l) ? "[" + l.Raw + "]" : "")
						+ (captured.TryGetValue("r", out var r) ? "[" + r.Raw + "]" : ""));

				case "Item":
					return Val.Host("Item", "Item{X=\"" + captured["x"].Raw + "\"}");

				case "Pair":
					return Val.Host("Pair", "Pair{A=" + captured["a"].Raw + ",B=" + captured["b"].Raw + "}");

				// The constructor this alternative is built by (§7.3): its own largest, or the rule's handed nothing.
				case "Hx":
				{
					var made  = grammar.NamesMade(node.Expr, rule);
					var whole = Grammar.Whole("Hx", grammar.NamesOf(rule), out _)!;
					var built = Grammar.ConstructionOf("Hx", whole, made, out _)!;
					// Printed alike where a name is missing, null or, where captures are spans, an empty text.
					var b     = captured.TryGetValue("b", out var bv) && bv.Raw.Length > 0 ? bv.Raw : "-";

					return Val.Host("Hx", built.Count switch
					{
						1 => "hx1:" + captured["a"].Raw,
						2 => "hx2:" + captured["a"].Raw + "/" + b,
						_ => "hx3:" + captured["a"].Raw + "/" + b + "/" + (captured.TryGetValue("c", out var c) ? c.Raw : "dc"),
					});
				}

				case "Hd":
					return Val.Host("Hd", "hd:" + captured["a"].Raw + "/" + (captured.TryGetValue("c", out var dc) ? dc.Raw : "dc"));

				case "Ht":
					return Val.Host("Ht", "ht3:" + captured["a"].Raw + captured["b"].Raw + captured["c"].Raw);

				case "Hp":
					return Val.Host("Hp", "hp:" + captured["a"].Raw + "/" + (captured.TryGetValue("rest", out var rest) ? rest.Raw : ""));

				case "Hq":
					return Val.Host("Hq", "hq:" + captured["a"].Raw + "/" + (captured.TryGetValue("b", out var qb) ? qb.Raw : "-"));

				default:
					throw new InvalidOperationException("a construction of " + rule.Type);
			}
		}

		void Operands(Node node, Rule rule, bool author, List<Node> into)
		{
			switch (node.Expr)
			{
				case Call or SelfCall or RuleRef:
					if (!author && grammar.IsOperand(node.Expr, rule))
						into.Add(node);

					break;

				case Named named:
					foreach (var kid in node.Kids)
						Operands(kid, rule, author || NamesACall(named.Inner), into);

					break;

				case Wrapped { Wrap: Wrap.Ahead or Wrap.NotAhead or Wrap.Zero }:
					break;

				default:
					foreach (var kid in node.Kids)
						Operands(kid, rule, author, into);

					break;
			}
		}

		// A name's capture: the value of the call it names, or the text it matched.
		void Captures(Node node, string[]? parameters, Dictionary<string, Val> into)
		{
			switch (node.Expr)
			{
				case Named named when parameters is null || parameters.Contains(named.Name):
				{
					var inner = node.Kids[0];

										while (inner.Expr is Group or Wrapped && inner.Kids.Count == 1)
						inner = inner.Kids[0];

					var text = IsCall(inner.Expr) ? null : input.Substring(inner.Start, inner.End - inner.Start);

					// A text capture repeated by turns is the turns, joined.
					var value = text is null ? Value(inner) : Val.Str(text);

					into[named.Name] = into.TryGetValue(named.Name, out var earlier) && earlier.Type == value.Type && value.Type is "string" or "bytes"
						? value.Type == "bytes" ? Val.Bytes(earlier.Raw + value.Raw) : Val.Str(earlier.Raw + value.Raw)
						: value;
					break;
				}

				// A name written in X{0} fills its parameter with an empty text.
				case Wrapped { Wrap: Wrap.Zero } zero:
					foreach (var named in Walk([zero.Inner], true).OfType<Named>())
						if (parameters is null || parameters.Contains(named.Name))
							into[named.Name] = Val.Str("");

					break;

				// A repetition with no turn: a name written in it is an empty capture.
				case Wrapped { Wrap: Wrap.Star } star when node.Kids.Count == 0:
					foreach (var named in Walk([star.Inner], true).OfType<Named>())
						if (parameters is null || parameters.Contains(named.Name))
							into.TryAdd(named.Name, Val.Str(""));

					break;

				case Call or SelfCall or RuleRef or Wrapped { Wrap: Wrap.Ahead or Wrap.NotAhead }:
					break;

				default:
					foreach (var kid in node.Kids)
						Captures(kid, parameters, into);

					break;
			}
		}
	}
}
