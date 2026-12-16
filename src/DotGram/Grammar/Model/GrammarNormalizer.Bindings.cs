using System;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// Bindings, references and lengths (<c>$q: X</c>, <c>$q</c>, <c>X{#q}</c>): which symbol each
/// one stands for, and where one cannot stand (docs/syntax.md §3.5.1).
/// </summary>
/// <remarks>
/// <para>
/// A binding is resolved once, while its rule is lowered, to a <see cref="TextBinding"/>: one per
/// name in each top-level alternative. Every pass after that sees symbols, not names, so a copy of
/// a body into another rule or another specialization cannot make one binding read another's text.
/// </para>
/// <para>
/// What is checked here is checked on the graph as lowering made it — before any pass reshapes a
/// rule — because a reference is an error unless every route that reaches it bound the text first,
/// and the routes are what the author wrote.
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	/// <summary>A reference or a length read where, on some route, nothing bound the text.</summary>
	public const string UnboundReference = "GRAM4032";

	/// <summary>
	/// A binding's text read where a value goes: in C# after <c>=&gt;</c> or <c>when</c>, in
	/// <c>when … is …</c>, or in a call's argument.
	/// </summary>
	public const string MisplacedBinding = "GRAM4033";

	/// <summary>A binding inside a lookahead, which gives back what it read.</summary>
	public const string BindingInLookahead = "GRAM4060";

	/// <summary>One name bound twice on one route.</summary>
	public const string BoundTwice = "GRAM4061";

	/// <summary>A reference or a length inside its own binding.</summary>
	public const string ReadInOwnBinding = "GRAM4062";

	/// <summary>A binding and its reference on two sides of a constructing group.</summary>
	public const string ReadAcrossGroup = "GRAM4063";

	/// <summary>A binding in a step of a left-recursive rule, or around its leading call to itself.</summary>
	public const string BindingInFold = "GRAM4064";

	/// <summary>A piece of grammar, a group or an operator, written where a value goes.</summary>
	public const string GrammarAsValue = "GRAM4065";

	/// <summary>A binding where this version of the compiler does not support one yet.</summary>
	public const string BindingNotSupported = "GRAM4034";

	/// <summary>A binding or a reference in a rule read over token kinds.</summary>
	public const string BindingOverKinds = "GRAM4035";

	/// <summary>
	/// The symbol each <c>$q:</c>, <c>$q</c> and <c>#q</c> of the body being lowered stands for,
	/// keyed by the syntax node that wrote it.
	/// </summary>
	Dictionary<object, TextBinding> _texts = new(ObjectIdentity.Instance);

	/// <summary>A rule's body lowered, with its bindings resolved for it alone.</summary>
	/// <remarks>
	/// Saved and restored around the lowering, because lowering one rule may lower another — an
	/// element set merges what the rule it names is made of — and each specialization of a
	/// parameterized rule is lowered again from the same text and gets symbols of its own.
	/// </remarks>
	Node LowerBody(RuleSymbol rule, Expr body, GrammarNamespace ns)
	{
		var outer = _texts;

		_texts = BoundTexts(rule, body);

		var lowered = Lower(body, ns);

		_texts = outer;

		return lowered;
	}

	/// <summary>
	/// One symbol per name in each top-level alternative, made for every binding, reference and
	/// length in it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Per top-level alternative and not per rule: the alternatives of a rule are routes that
	/// exclude each other, and a reference reads only what its own alternative bound. Bindings of one
	/// name inside one alternative share the symbol — those on routes that exclude each other are one
	/// binding however many times it is written, and two on one route are refused by the checks.
	/// </para>
	/// <para>
	/// A reference whose alternative binds nothing of its name gets a symbol nothing binds, so that it
	/// is reported where it stands, by the same check as any other reference read unbound.
	/// </para>
	/// </remarks>
	static Dictionary<object, TextBinding> BoundTexts(RuleSymbol rule, Expr body)
	{
		var texts        = new Dictionary<object, TextBinding>(ObjectIdentity.Instance);
		var alternatives = body is Expr.Choice(var written) ? written : [body];
		var index        = 0;

		foreach (var alternative in alternatives)
		{
			var names = new Dictionary<string, TextBinding>(StringComparer.Ordinal);

			// Bindings first, so that a reference standing to the left of its binding still reads the
			// alternative's symbol and is reported as read too early rather than as unknown.
			Walk(alternative, binds: true);
			Walk(alternative, binds: false);

			void Walk(Expr expression, bool binds)
			{
				switch (expression)
				{
					case Expr.Bind(var name, _) when binds:
						texts[expression] = Named(name, expression.At.Position);
						break;

					case Expr.Same(var name) when !binds:
						texts[expression] = Named(name, expression.At.Position);
						break;

					case Expr.Quantified quantified when !binds:
						if (quantified.MinLength is { } low)
							texts[low] = Named(low.Name, low.At.Position);

						if (quantified.MaxLength is { } high)
							texts[high] = Named(high.Name, high.At.Position);

						break;
				}

				foreach (var child in Dump.Children(expression))
					Walk(child, binds);
			}

			TextBinding Named(string name, int at)
			{
				if (!names.TryGetValue(name, out var binding))
					names[name] = binding = new TextBinding(rule, index++, name, at);

				return binding;
			}
		}

		return texts;
	}

	/// <summary>The symbol a syntax node was resolved to, or a fresh one where it was not.</summary>
	/// <remarks>
	/// Fresh where lowering reaches text that no rule body holds — nothing does today, but a symbol
	/// nothing binds is still reported where it is read rather than lowered into a crash.
	/// </remarks>
	TextBinding TextOf(object written, string name, int at)
	{
		if (!_texts.TryGetValue(written, out var binding))
			_texts[written] = binding = new TextBinding(_currentRule ?? Unresolved(name), -1, name, at);

		return binding;
	}

	/// <summary><c>q: X</c>, and <c>q: ($q: X)</c> as <c>$q: (q: X)</c>.</summary>
	/// <remarks>
	/// A capture of a binding is the way to have both, and both stand on the same span: the
	/// capture outside would see a binding where it looks for the rule it takes a value from,
	/// and keep text where <c>q: X</c> keeps <c>X</c>'s value. Inside, it is <c>q: X</c> exactly.
	/// </remarks>
	Node LowerCapture(string name, Expr operand, GrammarNamespace ns)
	{
		var lowered = Lower(operand, ns);

		if (lowered is Node.Bind bind)
			return bind with { Body = new Node.Capture(name, bind.Body) };

		return new Node.Capture(name, lowered);
	}

	/// <summary><c>$q: X</c>.</summary>
	Node LowerBind(Expr expression, string name, Expr operand, GrammarNamespace ns)
	{
		var binding = TextOf(expression, name, expression.At.Position);

		return new Node.Bind(binding, Lower(operand, ns), expression.At.Position);
	}

	/// <summary><c>$q</c>.</summary>
	Node LowerSame(Expr expression, string name)
	{
		return new Node.Same(TextOf(expression, name, expression.At.Position), expression.At.Position);
	}

	/// <summary>
	/// A repetition, with a binding that is all it repeats lifted out of it: <c>($q: X)*</c> is
	/// <c>$q: (X*)</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// By definition and unconditionally, unlike a text capture's hoist: a binding is always text,
	/// and the turns of a repetition are contiguous, so the turns joined are the run. What that buys
	/// is that the binding happened on every route through the repetition — after no turns it is
	/// "", the text of none.
	/// </para>
	/// <para>
	/// Except for an option, <c>($q: X)?</c>, which either happened or did not: lifted, the route
	/// that skipped it would bind "" where the author wrote a binding that did not happen. Left as
	/// written, a reference after it is reported, with <c>$q: (X?)</c> as the way to say "".
	/// </para>
	/// </remarks>
	Node Repetition(Node lowered, int min, int? max, GrammarNamespace ns)
	{
		if (lowered is Node.Bind bind && (min, max) != (0, 1))
			return bind with { Body = Repeated(bind.Body, min, max, ns) };

		return Repeated(lowered, min, max, ns);
	}

	/// <summary><c>X{#q}</c>, <c>X{#q,}</c>, <c>X{n,#q}</c>, <c>X{#q,m}</c>, <c>X{#q,#r}</c>.</summary>
	/// <remarks>
	/// A side that is a number — written, or a value parameter's — is resolved to that number here,
	/// as for any count; only a length is left to be read while the parser runs. A binding that is
	/// all the count repeats is lifted out of it, as <see cref="Repetition"/> lifts one out of any
	/// repetition: a count of a binding is never an option.
	/// </remarks>
	Node LowerCounted(Expr.Quantified quantified, GrammarNamespace ns)
	{
		var lowered = Lower(quantified.Operand, ns);

		CountBound min = quantified.MinLength is { } low
			? new CountBound.Length(TextOf(low, low.Name, low.At.Position), low.At.Position)
			: new CountBound.Items(Counted(quantified.Min, quantified.MinName, quantified) ?? 0);

		CountBound? max = quantified.MaxLength is { } high
			? new CountBound.Length(TextOf(high, high.Name, high.At.Position), high.At.Position)
			: quantified.Max is null && quantified.MaxName is null
				? null
				: Counted(quantified.Max, quantified.MaxName, quantified) is { } most
					? new CountBound.Items(most)
					: null;

		if (lowered is Node.Bind bind)
			return bind with { Body = CountedRun(bind.Body, min, max, ns) };

		return CountedRun(lowered, min, max, ns);
	}

	/// <summary>A counted repetition, spaced between its turns as <see cref="Repeated"/> spaces any.</summary>
	/// <remarks>
	/// A length is never 0 or 1 when the parser is generated, so a count by one is spaced unless its
	/// upper bound is a number that rules out a second turn.
	/// </remarks>
	Node CountedRun(Node body, CountBound min, CountBound? max, GrammarNamespace ns)
	{
		if (max is CountBound.Items { Count: 0 or 1 } ||
			body is not Node.Sequence(var operands) ||
			TriviaFor(ns) is not { } trivia ||
			IsSeam(operands[0], trivia))
			return new Node.Counted(body, min, max);

		var spaced = new List<Node>(operands.Count + 1) { trivia };

		spaced.AddRange(operands);

		return new Node.Counted(new Node.Sequence(spaced), min, max);
	}

	/// <summary>
	/// Reports a binding or a reference written where a value goes, which is read before or apart
	/// from the input the rule reads: C# in <c>=&gt;</c> or <c>when</c>, an argument, a condition.
	/// </summary>
	/// <returns>Whether there was one.</returns>
	bool RefuseBoundText(Expr value, string where)
	{
		var found = false;

		Visit(value);

		return found;

		void Visit(Expr expression)
		{
			var name = expression switch
			{
				Expr.Bind(var bound, _) => bound,
				Expr.Same(var read)     => read,
				_                       => null,
			};

			if (name is not null)
			{
				found = true;

				Report(
					MisplacedBinding,
					$"'${name}' stands {where}. A binding is read again only as a recognizer, later in " +
					"the alternative that bound it (docs/syntax.md §3.5.1).",
					new Location(expression.At.Position, name.Length + 1));
			}

			foreach (var child in Dump.Children(expression))
				Visit(child);
		}
	}

	// ── The checks ──────────────────────────────────────────────────────────────

	/// <summary>
	/// A capture read by a <c>when</c> inside a lookahead: <c>c: 'b'* &amp; ?=(when @(c.Length == 0))</c>.
	/// </summary>
	/// <remarks>
	/// A lookahead is a reading of its own (§3.4), compiled apart and handed none of the captures made
	/// before it: its guard was handed nothing called <c>c</c> (CS0103), and given the rule's slots it read
	/// another reading's. Refused (GRAM4006, beside a capture inside one) until a lookahead carries what
	/// the rule captured. A guard reads nothing, so it needs no lookahead around it: written beside the
	/// lookahead it says the same, and <c>?!(when @(g))</c> is <c>when @(!(g))</c>.
	/// </remarks>
	void CheckLookedCaptures(RuleSymbol rule)
	{
		if (rule.Declaration is null)
			return;

		var body = _bodies[rule];

		foreach (var alternative in body is Node.Choice choice ? choice.Nodes : [body])
		{
			// Only an alternative with a guard inside a lookahead has anything to ask, and that is few of
			// them: the rest are not walked again.
			if (!NodeWalk.Descendants(alternative).Any(static node => node is Node.Lookahead(_, var seen) &&
				NodeWalk.Descendants(seen).Any(static inner => inner is Node.Guard)))
			{
				continue;
			}

			// The captures read before each lookahead, in the order the grammar is written: a capture
			// after the lookahead, or one around it, is not bound when its guard runs, and the name is
			// then whatever the C# around it says (a member of the host, say), as it always was.
			var before = new List<(string Name, HashSet<Node> Inside)>();

			foreach (var look in NodeWalk.Descendants(alternative))
			{
				if (look is Node.Capture(var bound, var held))
				{
					before.Add((bound, NodeWalk.ByIdentity(NodeWalk.Descendants(held))));

					continue;
				}

				if (look is not Node.Lookahead(_, var seen))
					continue;

				var captured = before.Where(one => !one.Inside.Contains(look)).Select(static one => one.Name).ToList();

				if (captured.Count == 0)
					continue;

				foreach (var node in NodeWalk.Descendants(seen))
					if (node is Node.Guard(var text) && _language.NamesUsed(text) is { } free &&
						captured.FirstOrDefault(free.Contains) is { } name &&
						!rule.Declaration.Params.Any(one => one.Name == name))
					{
						Report(
							UnbuiltCapture,
							$"The capture '{name}' is read by a 'when' inside a lookahead in '{rule.Name}', which is not " +
							"supported yet: a lookahead is a reading of its own and is not handed what the rule captured " +
							"before it. A guard reads nothing, so it needs no lookahead around it — write it beside the " +
							"lookahead, and '?!(when @(g))' as 'when @(!(g))' (docs/syntax.md §3.4, §3.6).",
							rule.Declaration.At);

						return;
					}
			}
		}
	}

	/// <summary>
	/// A binding's name read as C#, in a <c>=&gt;</c> or a <c>when</c> of the alternative that binds it.
	/// </summary>
	/// <remarks>
	/// <c>$q: 'a' &amp; $q =&gt; @(q)</c>: a binding is no capture and no value of C# (§3.5.1), so the C#
	/// is handed nothing called <c>q</c>, and the consumer's compiler said CS0103 in a file the author
	/// did not write. Said here, where the name was written, unless the host answers to the name, or the alternative also captures or the
	/// rule takes something of that name. Read by the C# scanner, as the other checks of names in C#
	/// are; where it cannot read the text, nothing is said.
	/// </remarks>
	void CheckBindingNames(RuleSymbol rule)
	{
		if (rule.Declaration is null)
			return;

		var body = _bodies[rule];

		foreach (var alternative in body is Node.Choice choice ? choice.Nodes : [body])
		{
			List<string>? bound = null;
			var captured = new HashSet<string>(StringComparer.Ordinal);

			foreach (var node in NodeWalk.Descendants(alternative))
				if (node is Node.Bind(var binding, _, _))
					(bound ??= []).Add(binding.Name);
				else if (node is Node.Capture(var name, _))
					captured.Add(name);

			if (bound is null)
				continue;

			foreach (var node in NodeWalk.Descendants(alternative))
			{
				var text = node switch
				{
					Node.Construct { How: Construction.Expression { Text: var built } } => built,
					Node.Guard(var asked) => asked,
					_ => null,
				};

				if (text is null || _language.NamesUsed(text) is not { } free)
					continue;

				foreach (var name in bound)
				{
					// A name the C# around the generated call answers to — a member of the host, a type —
					// is that, and compiles as it did; only where nothing does is it refused. Asked only of a
					// language that knows the host's names; without one, nothing is refused.
					if (!free.Contains(name) || captured.Contains(name) || rule.Declaration.Params.Any(one => one.Name == name) ||
						!_language.KnowsHostNames || _language.HostAnswersTo(name, Usings(_model.Root)))
						continue;

					Report(
						MisplacedBinding,
						$"'{name}' is read as {HostLanguage} in '{rule.Name}', and is the name of a binding, '${name}': a binding is " +
						$"read again only as a recognizer, '${name}', and is no value the {HostLanguage} of a '=>' or a 'when' is " +
						$"handed. Capture the text as well, '{name}: (${name}: …)', or give the binding another name " +
						"(docs/syntax.md §3.5.1).",
						rule.Declaration.At);

					return;
				}
			}
		}
	}

	/// <summary>Whether a node is, or holds, a binding, a reference or a count by a length.</summary>
	internal static bool HoldsBoundText(Node node)
	{
		foreach (var each in NodeWalk.Descendants(node))
			if (each is Node.Bind or Node.Same or Node.Counted)
				return true;

		return false;
	}

	/// <summary>The first binding, reference or length in a node, in the order written.</summary>
	static (TextBinding Binding, int At)? FirstBoundText(Node node)
	{
		foreach (var each in NodeWalk.Descendants(node))
			foreach (var found in BoundTextAt(each))
				return found;

		return null;
	}

	/// <summary>What one node binds or reads, and where it was written.</summary>
	internal static IEnumerable<(TextBinding Binding, int At)> BoundTextAt(Node node)
	{
		switch (node)
		{
			case Node.Bind(var binding, _, var at):
				yield return (binding, at);
				break;

			case Node.Same(var binding, var at):
				yield return (binding, at);
				break;

			case Node.Counted(_, var min, var max):
				if (min is CountBound.Length(var low, var lowAt))
					yield return (low, lowAt);

				if (max is CountBound.Length(var high, var highAt) && max != min)
					yield return (high, highAt);

				break;
		}
	}

	/// <summary>Where a binding, a reference or a length was written, as a diagnostic marks it.</summary>
	static Location Marked(TextBinding binding, int at)
	{
		return at < 0 ? new Location(0, 0) : new Location(at, binding.Name.Length + 1);
	}

	/// <summary>
	/// Every binding, reference and length of every rule, held to where each can stand.
	/// </summary>
	/// <remarks>
	/// Right after lowering: what is asked is about the routes the author wrote, and every later
	/// pass may reshape them. Rules with none of the three are passed over at the cost of one walk.
	/// </remarks>
	void CheckBoundTexts()
	{
		foreach (var rule in _rules)
			if (_bodies.TryGetValue(rule, out var body) && HoldsBoundText(body))
				CheckBoundTexts(rule, body);

		// A recovery point is where a parse goes on past input it could not read; what it skips and
		// where it resumes are not a route a binding can be followed along yet.
		foreach (var pair in _recoveries)
			if ((FirstBoundText(pair.Key) ?? FirstBoundText(pair.Value.Sync)) is var (binding, at))
				Report(
					BindingNotSupported,
					$"'${binding.Name}' stands in a repetition that recovers ('recover', docs/syntax.md §8.2), " +
					"and a binding, a reference or a length there is not supported yet.",
					Marked(binding, at));
	}

	void CheckBoundTexts(RuleSymbol rule, Node body)
	{
		var order   = new Dictionary<Node, int>(NodeIdentity.Instance);
		var binds   = new List<(Node.Bind Node, Node[] Around)>();
		var reads   = new List<(Node Site, TextBinding Binding, int At, Node[] Around)>();
		var around  = new List<Node>();
		var refused = new List<(TextBinding Binding, Node Bind)>();

		Walk(body);

		foreach (var (site, binding, at, outer) in reads)
		{
			if (outer.Any(one => one is Node.Bind(var bound, _, _) && ReferenceEquals(bound, binding)))
			{
				Report(
					ReadInOwnBinding,
					$"'${binding.Name}' is read inside its own binding in '{rule.Name}', while the text it would " +
					"match is still being bound. Read it after the binding (docs/syntax.md §3.5.1).",
					Marked(binding, at));

				continue;
			}

			// A binding refused where it stands (GRAM4060) is why a read finds nothing bound only where,
			// counted as if the lookahead kept it, it binds the read on every route: said once, as the
			// refusal. A read the refused binding never reaches — in a sibling branch, or past a route
			// that skips it — is unbound on its own account and still said.
			if (refused.Any(one => ReferenceEquals(one.Binding, binding)) &&
				BindsBefore(body, site, binding, throughLookaheads: true))
				continue;

			if (!BindsBefore(body, site, binding))
				Report(UnboundReference, Unbound(rule, body, site, binding, binds, order), Marked(binding, at));
		}

		void Walk(Node node)
		{
			if (!order.ContainsKey(node))
				order[node] = order.Count;

			var outer = around.ToArray();

			switch (node)
			{
				case Node.Bind(var binding, _, var at) bind:
					binds.Add((bind, outer));

					// A lookahead gives back what it read, and its own records with it: a binding made
					// inside one would be gone, or would be text nothing consumed.
					if (outer.Any(one => one is Node.Lookahead))
					{
						Report(
							BindingInLookahead,
							$"'${binding.Name}' is bound inside a lookahead in '{rule.Name}', which is not " +
							"supported: a lookahead gives back what it read. Bind it outside the lookahead; a " +
							"reference inside one, as in '?!$q', reads an outer binding (docs/syntax.md §3.5.1).",
							Marked(binding, at));

						refused.Add((binding, bind));
					}

					else if (outer.Any(one => one is Node.Bind(var bound, _, _) && ReferenceEquals(bound, binding)))
						Report(
							BoundTwice,
							$"'${binding.Name}' is bound twice on one route in '{rule.Name}'. A name is bound once " +
							"on each route; give the inner binding another name (docs/syntax.md §3.5.1).",
							Marked(binding, at));

					// A recovery point inside the binding, written there or in a rule it calls. The check
					// over the recoveries in CheckBoundTexts() looks inside each recovering repetition;
					// this is the binding around one, which holds the same route from outside.
					if (_recoveries.Count > 0 && ReachesRecovery(bind.Body))
						Report(
							BindingNotSupported,
							$"'${binding.Name}' binds a repetition that recovers ('recover', docs/syntax.md §8.2), " +
							"written in it or in a rule it calls, and a binding over a recovery point is not " +
							"supported yet.",
							Marked(binding, at));

					break;

				case Node.Same(var binding, var at):
					reads.Add((node, binding, at, outer));
					break;

				case Node.Counted:
					foreach (var (binding, at) in BoundTextAt(node))
						reads.Add((node, binding, at, outer));

					break;

				// Two operands of one sequence that both bind a name bind it twice on the route
				// through both — whichever way each binds it.
				case Node.Sequence(var nodes):
				{
					var earlier = new HashSet<TextBinding>();

					foreach (var operand in nodes)
					{
						var here = new HashSet<TextBinding>();

						foreach (var inner in NodeWalk.Descendants(operand))
							if (inner is Node.Bind(var binding, _, var at) && here.Add(binding) && earlier.Contains(binding))
								Report(
									BoundTwice,
									$"'${binding.Name}' is bound twice on one route in '{rule.Name}'. A name is " +
									"bound once on each route; give the second binding another name " +
									"(docs/syntax.md §3.5.1).",
									Marked(binding, at));

						earlier.UnionWith(here);
					}

					break;
				}
			}

			around.Add(node);

			foreach (var child in node.Children)
				Walk(child);

			around.RemoveAt(around.Count - 1);
		}
	}

	/// <summary>
	/// Whether reading <paramref name="node"/> can run a repetition that recovers: one written in it,
	/// or one in the body of a rule it calls, however many calls away.
	/// </summary>
	bool ReachesRecovery(Node node)
	{
		var called  = new HashSet<RuleSymbol>();
		var pending = new Stack<Node>([node]);

		while (pending.Count > 0)
			foreach (var each in NodeWalk.Descendants(pending.Pop()))
			{
				if (_recoveries.ContainsKey(each))
					return true;

				if (each is Node.Call(var rule, _) && called.Add(rule) && _bodies.TryGetValue(rule, out var body))
					pending.Push(body);
			}

		return false;
	}

	/// <summary>Why a reference may be read unbound, in the words that say how to fix it.</summary>
	static string Unbound(
		RuleSymbol rule, Node body, Node site, TextBinding binding,
		List<(Node.Bind Node, Node[] Around)> binds, Dictionary<Node, int> order)
	{
		var name  = "$" + binding.Name;
		var mine  = binds.Where(one => ReferenceEquals(one.Node.Binding, binding)).ToList();
		var start = $"'{name}' may be read in '{rule.Name}' where nothing bound it";

		if (mine.Count == 0)
			return binds.Any(one => one.Node.Binding.Name == binding.Name)
				? $"'{name}' is bound in another alternative of '{rule.Name}', and a reference reads only what " +
					"its own alternative bound (docs/syntax.md §3.5.1)."
				: $"'{name}' is not bound in this alternative of '{rule.Name}' (docs/syntax.md §3.5.1).";

		if (mine.All(one => order[one.Node] > order[site]))
			return $"'{name}' is read in '{rule.Name}' before it is bound: its binding stands to the right of " +
				"it. A reference reads text bound to its left (docs/syntax.md §3.5.1).";

		// The repetition a binding of it stands in, where the reference is not inside it too: an
		// option, which may have been skipped, or a run whose turns hold more than the binding.
		bool Skipped(bool option)
		{
			return mine.Any(one => one.Around.Any(outer => !Holds(outer, site) && outer switch
			{
				Node.Repeat { Min: 0, Max: 1 } => option,
				Node.Repeat or Node.Counted    => !option,
				_                              => false,
			}));
		}

		if (Skipped(option: true))
			return start + $": '({name}: X)?' binds nothing on the route that skips it. Write '{name}: (X?)', " +
				"which binds \"\" there (docs/syntax.md §3.5.1).";

		if (Skipped(option: false))
			return start + ": it is bound inside a repetition whose turns hold more than the binding, so it " +
				$"is read only within the turn that bound it. Bind the whole run instead, as in " +
				$"'{name}: (X & ',')*' (docs/syntax.md §3.5.1).";

		return start + $": on some route before it, '{name}:' is not matched. A reference needs its text bound " +
			"on every route to it (docs/syntax.md §3.5.1).";
	}

	/// <summary>
	/// Whether every route that reaches <paramref name="site"/> binds <paramref name="binding"/>
	/// before it.
	/// </summary>
	/// <remarks>
	/// <see cref="WritesBefore"/>'s question, asked of a binding rather than a capture, and with two
	/// differences. A lookahead holding the site is a route to it — a reference inside <c>?!$q</c>
	/// reads the outer binding. And what binds is <see cref="Binds"/>, where a repetition never does:
	/// one that only repeats a binding was lifted out of it while lowering. With
	/// <paramref name="throughLookaheads"/>, a binding inside a lookahead counts as bound past it:
	/// whether a refused binding would have reached the site.
	/// </remarks>
	internal static bool BindsBefore(Node node, Node site, TextBinding binding, bool throughLookaheads = false)
	{
		if (ReferenceEquals(node, site))
			return false;

		switch (node)
		{
			case Node.Sequence(var nodes):
			{
				var held = false;
				var all  = true;

				for (var index = 0; index < nodes.Count; index++)
				{
					if (!Holds(nodes[index], site))
						continue;

					held = true;
					var here = BindsBefore(nodes[index], site, binding, throughLookaheads);

					for (var earlier = 0; earlier < index && !here; earlier++)
						here = Binds(nodes[earlier], binding, throughLookaheads);

					all &= here;
				}

				return held && all;
			}

			case Node.Choice(var nodes):
			{
				var held = false;
				var all  = true;

				foreach (var one in nodes)
					if (Holds(one, site))
					{
						held = true;
						all &= BindsBefore(one, site, binding, throughLookaheads);
					}

				return held && all;
			}

			case Node.Repeat   (var body, _, _): return BindsBefore(body, site, binding, throughLookaheads);
			case Node.Counted  (var body, _, _): return BindsBefore(body, site, binding, throughLookaheads);
			case Node.Bind     (_, var body, _): return BindsBefore(body, site, binding, throughLookaheads);
			case Node.Capture  (_, var body):    return BindsBefore(body, site, binding, throughLookaheads);
			case Node.Atomic   (var body):       return BindsBefore(body, site, binding, throughLookaheads);
			case Node.Marked   (var body, _):    return BindsBefore(body, site, binding, throughLookaheads);
			case Node.Construct(var body, _):    return BindsBefore(body, site, binding, throughLookaheads);
			case Node.Lookahead(_, var body):    return BindsBefore(body, site, binding, throughLookaheads);

			// The opener, then the body: a site in the body is bound by either. Its role pattern is read only at
			// later line breaks, which no binding of the rule reaches.
			case Node.Block block:
				return Holds(block.Body, site)
					? BindsBefore(block.Body, site, binding, throughLookaheads) || Binds(block.Opener, binding, throughLookaheads)
					: Holds(block.Opener, site) && BindsBefore(block.Opener, site, binding, throughLookaheads);

			default:                             return false;
		}
	}

	/// <summary>Whether matching the whole of a node always binds <paramref name="binding"/>.</summary>
	/// <remarks>
	/// With <paramref name="throughLookaheads"/>, a binding inside a lookahead counts, as if the
	/// lookahead kept it: what a binding refused there would have bound.
	/// </remarks>
	internal static bool Binds(Node node, TextBinding binding, bool throughLookaheads = false)
	{
		return node switch
		{
			Node.Bind(var bound, var body, _) => ReferenceEquals(bound, binding) || Binds(body, binding, throughLookaheads),
			Node.Capture(_, var body)         => Binds(body, binding, throughLookaheads),
			Node.Atomic(var body)             => Binds(body, binding, throughLookaheads),
			Node.Marked(var body, _)          => Binds(body, binding, throughLookaheads),
			Node.Construct(var body, _)       => Binds(body, binding, throughLookaheads),
			Node.Lookahead(_, var body) when throughLookaheads => Binds(body, binding, throughLookaheads),
			Node.Sequence(var nodes)          => nodes.Any(child => Binds(child, binding, throughLookaheads)),
			Node.Choice(var nodes)            => nodes.All(child => Binds(child, binding, throughLookaheads)),
			Node.Block block                  => Binds(block.Opener, binding, throughLookaheads) || Binds(block.Body, binding, throughLookaheads),

			// A repetition binds nothing a reading after it can rely on: one that repeats only a
			// binding was lifted out of it while lowering, and what is left is an option — which may
			// not have happened — or turns that each rebind it with more around it. A lookahead
			// gives back what it read, and a binding inside one is refused.
			_ => false,
		};
	}

	/// <summary>
	/// Reports each binding a lifted constructing group would carry out of the rule that reads it,
	/// and each reference it would carry away from its binding.
	/// </summary>
	/// <remarks>
	/// A constructing group becomes a rule of its own, and a binding is read only in the rule that
	/// bound it, so a binding and its references stand both inside the group or both outside it.
	/// </remarks>
	void RefuseCrossing(RuleSymbol owner, Node group, Node whole)
	{
		if (!HoldsBoundText(whole))
			return;

		var inside = NodeWalk.ByIdentity(NodeWalk.Descendants(group));
		var bound  = new HashSet<TextBinding>();

		foreach (var node in inside)
			if (node is Node.Bind(var binding, _, _))
				bound.Add(binding);

		foreach (var node in NodeWalk.Descendants(whole))
			if (node is not Node.Bind)
				foreach (var (binding, at) in BoundTextAt(node))
					if (inside.Contains(node) != bound.Contains(binding))
						Report(
							ReadAcrossGroup,
							$"'${binding.Name}' is read across a constructing group '( … => … )' in '{owner.Name}'. " +
							"The group builds its value as a rule of its own, and a binding is read only in the " +
							"rule that bound it: bind and read it both inside the group or both outside it " +
							"(docs/syntax.md §3.5.1).",
							Marked(binding, at));
	}

	/// <summary>Reports a step of a left-recursive rule that binds, reads or counts by a length.</summary>
	/// <remarks>
	/// A fold's steps are read as a loop of their own after the base, each step once per operator,
	/// so what one binds is not there for the next, and a step reading the base's binding reads
	/// across the loop. Written in a rule the step calls, the same binding is read per call.
	/// </remarks>
	void RefuseFoldStep(RuleSymbol rule, Node step)
	{
		if (FirstBoundText(step) is var (binding, at))
			Report(
				BindingInFold,
				$"'${binding.Name}' stands in a step of the left-recursive rule '{rule.Name}' (docs/syntax.md §4.3), " +
				"where it is not supported: the steps are read as a loop of their own. Bind and read it inside " +
				"a rule the step calls.",
				Marked(binding, at));
	}

	/// <summary>The rules refused by <see cref="RefuseBoundHead"/>.</summary>
	readonly HashSet<RuleSymbol> _boundHeads = [];

	/// <summary>
	/// The outermost binding an alternative's leading call to <paramref name="rule"/> stands in, or
	/// null where that call is not bound or the alternative does not begin with one.
	/// </summary>
	/// <remarks>
	/// Looks through what the left-recursion check looks through on the way to a leading call —
	/// groups that construct, capture, mark, hold atomically or repeat, and each alternative of a
	/// choice — so that a rule it would report as reaching itself through another rule is told
	/// about its binding instead. The first operand of a sequence is the leading one.
	/// </remarks>
	static Node.Bind? BoundHead(Node node, RuleSymbol rule, Node.Bind? found = null)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => BoundHead(node, rule, found));

		switch (node)
		{
			case Node.Construct(var built, _)       : return BoundHead(built, rule, found);
			case Node.Capture  (_, var captured)    : return BoundHead(captured, rule, found);
			case Node.Marked   (var marked, _)      : return BoundHead(marked, rule, found);
			case Node.Atomic   (var atomic)         : return BoundHead(atomic, rule, found);
			case Node.Counted  (var counted, _, _)  : return BoundHead(counted, rule, found);
			case Node.Repeat   (var repeated, _, _) : return BoundHead(repeated, rule, found);
			case Node.Bind     (_, var bound, _) b  : return BoundHead(bound, rule, found ?? b);
			case Node.Sequence (var operands)       : return operands.Count > 0 ? BoundHead(operands[0], rule, found) : null;
			case Node.Call     (var called, _)      : return ReferenceEquals(called, rule) ? found : null;

			case Node.Choice(var alternatives):
				foreach (var alternative in alternatives)
					if (BoundHead(alternative, rule, found) is { } head)
						return head;

				return null;

			default:
				return null;
		}
	}

	/// <summary>Reports a binding around the leading call of a left-recursive rule to itself.</summary>
	/// <remarks>
	/// The rewrite reads such a rule as its base followed by a loop of steps (docs/syntax.md §4.3):
	/// the leading call is what it takes away, and the text it would have matched is never read by
	/// itself, so there is nothing for the binding to hold.
	/// </remarks>
	void RefuseBoundHead(RuleSymbol rule, Node.Bind head)
	{
		_boundHeads.Add(rule);

		Report(
			BindingInFold,
			$"'${head.Binding.Name}' binds the leading call of the left-recursive rule '{rule.Name}' " +
			"(docs/syntax.md §4.3), which is not supported: the rule is read as its base followed by a loop " +
			"of steps, so that call is never read on its own. Bind and read the text inside the base, or " +
			"inside a rule a step calls.",
			Marked(head.Binding, head.At));
	}

	/// <summary>Compares syntax nodes and the counts they hold by identity.</summary>
	sealed class ObjectIdentity : IEqualityComparer<object>
	{
		public static readonly ObjectIdentity Instance = new();

		public new bool Equals(object? x, object? y)
		{
			return ReferenceEquals(x, y);
		}

		public int GetHashCode(object node)
		{
			return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node);
		}
	}
}
