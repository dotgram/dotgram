using System;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// Turning the bound tree into nodes: one pass down a rule, and the folds that are
/// safe to make on the way (§11).
/// </summary>
sealed partial class GrammarNormalizer
{
	/// <summary>
	/// Every declared rule, collected before any of them is lowered.
	/// </summary>
	/// <remarks>
	/// Two passes rather than one, so that lowering may ask for another rule's body and
	/// get it whatever the declaration order was — which a reference inside an element
	/// set needs, since it has to be merged into the set that names it.
	/// </remarks>
	void Collect(GrammarNamespace ns)
	{
		// A parameterized rule is not a rule until it is called: its body names things
		// that only a call gives values to (§4.2). What goes in the graph is the
		// specializations, made where the calls are, so the template itself is left out —
		// lowering it here would report a count with nothing passed for it, and emit a
		// recognizer nobody could call.
		foreach (var rule in ns.Rules.Values)
			if (rule.Declaration is { Params.Count: 0 })
				_rules.Add(rule);

		foreach (var nested in ns.Nested)
			Collect(nested);
	}

	void LowerAll()
	{
		// Indexed, because lowering registers built-ins and appends them.
		for (var i = 0; i < _rules.Count; i++)
			BodyOf(_rules[i]);

		foreach (var rule in _rules)
			if (rule.Declaration is not null && TriviaFor(rule.Namespace) is { } trivia)
				_trivia[rule] = trivia;
	}

	/// <summary>A rule's lowered body, lowering it now if that has not happened yet.</summary>
	Node BodyOf(RuleSymbol rule)
	{
		if (_bodies.TryGetValue(rule, out var body))
			return body;

		if (rule.Declaration is null)
			return Node.Empty.Instance;

		// Placed before lowering: a rule whose body reaches itself would otherwise
		// recurse for ever here rather than being reported by the left-recursion check.
		_bodies[rule] = Node.Empty.Instance;

		var outerRule = _currentRule;
		_currentRule  = rule;

		var lowered = LowerBody(rule, rule.Declaration.Body, rule.Namespace);

		_currentRule = outerRule;

		return _bodies[rule] = lowered;
	}

	/// <summary>
	/// The rule whose body is currently being lowered — which of it a pending
	/// <c>with (...)</c> site's rewrite has to be spliced back into once lowering is
	/// done (§18). Saved and restored around every place a top-level <see cref="Lower"/>
	/// result is assigned into <see cref="_bodies"/>, <see cref="BodyOf"/> and
	/// <see cref="Specialize"/> — including the reentrant case where an elementary
	/// rule's own <see cref="BodyOf"/> is asked for from inside another rule's lowering.
	/// </summary>
	RuleSymbol? _currentRule;

	Node Lower(Expr expression, GrammarNamespace ns)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Lower(expression, ns));

		return expression switch
		{
			Expr.Literal(_, var value) { IgnoreCase: var ignoreCase } => Bounded(Segmented(value, expression), ns, ignoreCase),
			Expr.ElementSet(var negated, var items) => SegmentedPredicates(LowerElementSet(negated, items, expression)),
			Expr.Group(var body) => Lower(body, ns),
			Expr.Atomic(var body) => new Node.Atomic(Lower(body, ns)),
			Expr.Capture(var name, var operand) => LowerCapture(name, operand, ns),
			Expr.Bind(var name, var operand) => LowerBind(expression, name, operand, ns),
			Expr.Same(var name) => LowerSame(expression, name),
			Expr.Lookahead(var positive, var operand) => Looked(positive, Lower(operand, ns), ns),
			Expr.Guard(var value) { OnFail: var said } => Guarded(NotARule(value)) is var guard && said is not null
				? ((Node.Guard)guard) with { OnFail = said }
				: guard,
			Expr.Switch(var value, var cases) => new Node.Choice(cases.Select(one => Lower(one.Body, ns)).ToArray())
			{
				Selection = new Node.SwitchSelection((Node.Guard)Guarded(value), cases.Select(one => one.Label).ToArray()),
			},
			Expr.Condition(var test) =>
				new Node.Condition(
					Lowered(test, ns),
					Parsing.Test.Operands(test) is [var first, ..] ? StartOf(first) : -1),
			Expr.HostFragment(var text) => new Node.Guard(Substituted($"@({text})"), StartOf(expression)),
			Expr.Construct(var pattern, var value) => LowerConstruct(pattern, value, ns),
			Expr.Bound(var body, var isLeft, var level) => LowerBound(body, isLeft, level, ns),

			// Parsed and refused rather than parsed and ignored: a `recover` that means
			// nothing would swallow a bad record in silence.
			Expr.Recovering(var body, var sync, var factory) => LowerRecovery(body, sync, factory, ns, expression),

			// A count by the length of a bound text is read while the parser runs, so it is a
			// node of its own rather than a repetition with numbers for bounds.
			Expr.Quantified { MinLength: not null } or Expr.Quantified { MaxLength: not null } =>
				Placed(LowerCounted((Expr.Quantified)expression, ns), expression.At),

			// §4.2: a count may be a parameter's name, and inside a specialization it stands
			// for the number the call passed.
			Expr.Quantified(var operand, var kind, var min, var minName, var max, var maxName) =>
				Placed(
					Repetition(
						Lower(operand, ns),
						Bounds(kind, Counted(min, minName, expression)).Min,
						Bounds(kind, Counted(max, maxName, expression)).Max,
						ns),
					expression.At),

			Expr.Sequence(var operands) => LowerSequence(operands, ns),
			Expr.Glued(var operands) => LowerGlued(operands, ns),
			Expr.Choice(var alternatives) => LowerChoice(alternatives, ns),
			Expr.Call(var target, var arguments) => LowerCall(RuleOf(expression, target.Name), arguments, ns, expression.At),
			Expr.Reference(_, var name, _) => LowerReference(expression, name, ns),
			Expr.With(var operand, _) => LowerWith(expression, operand, ns),
			Expr.Marked(var operand, var value) => new Node.Marked(Lower(operand, ns), Substituted(Valued(value, "in the value of a 'with state'"))),
			_ => Node.Empty.Instance,
		};
	}

	/// <summary><c>=&gt; expr</c>.</summary>
	Node LowerConstruct(Expr pattern, Expr value, GrammarNamespace ns)
	{
		return new Node.Construct(
			Lower(pattern, ns),
			new Construction.Expression(Substituted(Valued(value, $"in the value of a '=>', which is {HostLanguage}")), StartOf(value)));
	}

	// Substituted, because a value parameter is allowed anywhere a value is expected and
	// this is one of those places (§4.2, GrammarNormalizer.Values.cs). Off every path but
	// a specialization's own: outside one there is nothing to substitute and the text is
	// handed back as it was written.
	Node Guarded(Expr value)
	{
		return new Node.Guard(Substituted(Valued(value, $"in a 'when', which is {HostLanguage}")), StartOf(value));
	}

	/// <summary>
	/// A guard's value, said to be no guard where it is a rule's name: <c>when Version</c> asks nothing
	/// of C#, which a guard is written in with <c>@</c>, and the question about a rule is asked with
	/// <c>is</c> (§3.6). It used to reach C# as written, which knows no <c>Version</c> (CS0103 on the
	/// grammar's line). A capture or a parameter named bare is the C# value it holds, as it always was.
	/// </summary>
	Expr NotARule(Expr value)
	{
		if (value is Expr.Reference(false, var name, _) &&
			_model.Bindings.TryGetValue(value, out var bound) && bound is RuleSymbol &&
			_said.Add((Parsing.GramParser.ExpectedIs, value.At.Position)))
			Report(
				Parsing.GramParser.ExpectedIs,
				$"'{name}' after `when` is a rule, and a rule is asked about with `is`: `when {name} is \"…\"`. " +
				$"A guard is {HostLanguage}, written with '@': `when @(…)`.",
				value.At);

		return value;
	}

	/// <summary>
	/// <see cref="Text(Expr)"/>, where a binding or a reference written in the value is reported:
	/// it is C#, and what <c>$q</c> bound is not a C# value (docs/syntax.md §3.5.1).
	/// </summary>
	string Valued(Expr value, string where)
	{
		RefuseBoundText(value, where);
		RefuseGrammarValue(value, where);

		return Text(value);
	}

	/// <summary>
	/// Reports a piece of grammar written where a value goes: after <c>=&gt;</c> or <c>when</c>, or in
	/// the arguments of a call there. A value is a name, a call, a literal or a number, or C# after
	/// <c>@</c>; a group, a sequence, a choice, a repetition and the rest are what a rule reads, and
	/// have no C# to be handed over (they went across as the compiler's own spelling of the tree,
	/// CS0246 on a type nobody wrote).
	/// </summary>
	void RefuseGrammarValue(Expr value, string where)
	{
		// Follows the arguments of calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				RefuseGrammarValue(value, where);

				return true;
			});

			return;
		}

		switch (value)
		{
			case Expr.HostFragment or Expr.Reference or Expr.Literal or Expr.Number:
				return;

			case Expr.Call(_, var arguments):
				foreach (var argument in arguments)
					RefuseGrammarValue(argument, where);

				return;
		}

		// A binding or a reference is told apart by its own diagnostic (RefuseBoundText).
		if (value is Expr.Bind or Expr.Same || !_said.Add((GrammarAsValue, value.At.Position)))
			return;

		Report(
			GrammarAsValue,
			$"{(value is Expr.Group ? "A parenthesized group" : "An expression of the grammar")} stands {where}. " +
			$"A value there is a name, a call, a literal, or {HostLanguage} after '@': write the parentheses of an " +
			"expression as `@(…)`, as in `=> @(l + r)`; `(…)` is a group of what a rule reads.",
			value.At);
	}

	/// <summary>A condition with every recognizer under it lowered.</summary>
	Test Lowered(Parsing.Test test, GrammarNamespace ns)
	{
		return test switch
		{
			Parsing.Test.Meets(var left, var right, var negated) =>
				new Test.Meets(Condition(left, ns), Condition(right, ns), negated),
			Parsing.Test.Runs(var value) => new Test.Runs(Substituted(Text(value)), StartOf(value)),
			Parsing.Test.All(var items) => new Test.All([.. items.Select(one => Lowered(one, ns))]),
			Parsing.Test.Any(var items) => new Test.Any([.. items.Select(one => Lowered(one, ns))]),
			_ => throw new InvalidOperationException($"Unhandled test kind: {test.GetType().Name}"),
		};
	}

	/// <summary>One side of <c>when A is B</c>, which is decided before anything is read.</summary>
	Node Condition(Expr operand, GrammarNamespace ns)
	{
		return RefuseBoundText(operand, "in 'when … is …', which is decided before the parser reads anything")
			? Node.Empty.Instance
			: Lower(operand, ns);
	}

	/// <summary>
	/// Where the C# of an expression starts, which is not always where the expression does.
	/// </summary>
	/// <remarks>
	/// The <c>@</c> is the grammar saying that C# follows (§2); it is not part of the C#
	/// and is not written out. So the text emitted begins one character further along than
	/// the expression does, and a <c>#line</c> that ignored that would put every column one
	/// to the left — under the <c>@</c> rather than under the code.
	/// </remarks>
	static int StartOf(Expr value)
	{
		return value switch
		{
			Expr.HostFragment => value.At.Position + 1,
			Expr.Call(var target, _) => target.IsHost ? value.At.Position + 1 : value.At.Position,
			Expr.Reference(var csharp, _, _) => csharp ? value.At.Position + 1 : value.At.Position,
			_ => value.At.Position,
		};
	}

	/// <summary>
	/// A bare name standing where an operand goes: a rule to call, or something else.
	/// </summary>
	/// <remarks>
	/// A bare C# name here is unambiguously §7.1's input-consuming recognizer. A predicate
	/// over one item appears inside an element set instead, as <c>[@Name]</c>.
	/// </remarks>
	Node LowerReference(Expr expression, string name, GrammarNamespace ns)
	{
		if (!_model.Bindings.TryGetValue(expression, out var symbol))
			return new Node.Element(false, [], [], [Unresolved(name)]);

		// §4.2: inside a specialization a parameter stands for whatever the call passed.
		// It used to lower to an element set with nothing in it — a rule that compiled,
		// ran, and matched nothing whatever the input was.
		if (symbol is ParameterSymbol && _arguments.TryGetValue(name, out var argument))
			return argument;

		// A value parameter standing where an operand goes is the other half of the same
		// silence: §4.2 allows a value where a value is expected — a count, an argument of
		// `@Method`, inside `@(...)` — and this is none of those. Left alone it lowered to
		// an empty element set and the parse refused everything, naming a set the author
		// never wrote (found by writing `open & item & close` against `open: char`).
		if (symbol is ParameterSymbol && _values.ContainsKey(name))
		{
			Report(
				UnbuiltCall,
				$"'{name}' is a value (docs/syntax.md §4.2) and stands here where a piece of " +
				"grammar goes. A value is allowed where a value is expected — a count, an " +
				"argument of '@Method', inside '@(...)'. Drop its type to make it a recognizer.",
				expression.At);

			return Node.Empty.Instance;
		}

		// §4.2: a parameterized rule is a rule only once a call gives it its arguments, and its
		// name alone is no call. Left alone it went on as a call to the template, which has no
		// body, and the compiler failed with an exception rather than telling the grammar.
		if (symbol is RuleSymbol { Declaration.Params.Count: > 0 and var count })
		{
			Report(
				UnbuiltCall,
				$"'{name}' takes {count} {(count == 1 ? "parameter" : "parameters")} and is named here " +
				$"without arguments. Call it with them, '{name}(...)' (docs/syntax.md §4.2).",
				expression.At);

			return Refused();
		}

		if (symbol is RuleSymbol rule)
			return CallTo(rule.IsBuiltIn && rule.Name == "word" ? WordFor(ns, expression) : rule, []);

		// §7.1: the method reads the input itself. Nothing is checked about what it does
		// with the position it is handed — the `ref` is it saying that it moves one, and
		// a grammar that reaches into the parse takes the parse's invariants on. Which of
		// the second row (text) or the third (a value of its own) is asked of the host,
		// since bare `@Name` does not say — the two are told apart only by which overload
		// the method has.
		//
		// The host is asked about the method by its name; the call names it as the grammar wrote it,
		// type arguments and all: `@F<int>` is called as `F<int>(…)`, which C# cannot infer from
		// the arguments, and is another recognizer than `@F<long>`.
		//
		// A site that marks its read length (`@Op:+`) carries the mark on its node, and a recognizer with a value of its
		// own has a rule per mark, so that the value read again is read under the same mark.
		var least = expression is Expr.Reference { Least: var marked } ? marked : 0;

		if (symbol is HostSymbol reader)
			switch (_language.ExternalValue(reader.Name, against: null, out var valueType))
			{
				case ExternalValueResolution.Found:
					return CallTo(ExternalRuleFor(ExternalName(expression), valueType!, least), []);

				case ExternalValueResolution.Ambiguous:
					Report(
						AmbiguousExternal,
						$"'{reader.Name}' has more than one '{_language.Wording.ValuedRecognizerParameters}' " +
						$"overload, with different T. Bare '@{reader.Name}' cannot say which is meant " +
						"(docs/syntax.md §7.1); give it one such overload, or none.",
						expression.At);

					goto default;

				default:
					// And whether it can be called at all. Without this the grammar compiled and the C#
					// compiler refused the call, in a generated file, at a line of it the author never
					// wrote. The host says no only where it is sure (RoslynSymbolResolver).
					switch (_language.ExternalMethod(ExternalName(expression), ExternalMethodRole.Recognizer))
					{
						case ExternalMethodResolution.NoMethod:
							Report(
								UnresolvedExternal,
								$"'@{reader.Name}' names no method the parser can call. An external recognizer is " +
								$"'{_language.Wording.RecognizerDeclaration(reader.Name)}', or the same " +
								$"with {_language.Wording.RecognizerValueParameter}, declared in the class the grammar is attached " +
								$"to, a class around it, or one it derives from. Buffered recognizers use {_language.Wording.BufferedInputType} " +
								"and may also take the grammar context last (docs/syntax.md §7.1).",
								expression.At);

							break;

						case ExternalMethodResolution.NoOverload:
							Report(
								UnresolvedExternal,
								$"'{reader.Name}' has no overload the parser can call as an external recognizer: " +
								$"'{_language.Wording.RecognizerDeclaration(reader.Name)}', or the same " +
								$"with {_language.Wording.RecognizerValueParameter}, that the class the grammar is attached to can " +
								$"reach. Buffered recognizers use {_language.Wording.BufferedInputType} and may also take the grammar " +
								"context last (docs/syntax.md §7.1).",
								expression.At);

							break;

						case ExternalMethodResolution.Hidden:
							Report(UnresolvedExternal, HiddenByPublication(reader.Name), expression.At);

							break;
					}

					return ExternalNode(ExternalName(expression)) with { Least = least };
			}

		return new Node.Element(false, [], [], [symbol]);
	}

	/// <summary>What is said of an external named like a method a publication is written as.</summary>
	static string HiddenByPublication(string name)
	{
		return $"'@{name}' is the name of a method the generated class writes for a publication, which " +
			"hides every method of that name outside the class where the parser calls it. Rename the method, " +
			"or give the publication another name with 'as' (docs/syntax.md §6).";
	}

	/// <summary>
	/// The name of a recognizer of the host as a call writes it: the method, and the type arguments
	/// written after it.
	/// </summary>
	internal static string ExternalName(Expr expression, ITargetLanguage language)
	{
		return expression is Expr.Reference(_, var name, var types) ? Referenced(name, types, language) : expression.ToString();
	}

	/// <summary>The same, in the language this grammar is normalized for.</summary>
	string ExternalName(Expr expression)
	{
		return ExternalName(expression, _language);
	}

	/// <summary>The method a call written <c>F&lt;int&gt;</c> names, which is what the host is asked about.</summary>
	static string MethodOf(string written)
	{
		var open = written.IndexOf('<');

		return open < 0 ? written : written.Substring(0, open);
	}

	/// <remarks>Asked as the call is written, type arguments and all, which is what C# looks the name up by.</remarks>
	Node.External ExternalNode(string written)
	{
		var resolution = _language.ExternalMethod(written, ExternalMethodRole.Recognizer);

		return new Node.External(written)
		{
			UsesInputView = resolution is ExternalMethodResolution.FoundInput or ExternalMethodResolution.FoundInputWithContext,
			UsesContext   = resolution is ExternalMethodResolution.FoundInputWithContext,
		};
	}

	/// <summary>Every value-returning external recognizer synthesized so far, by method name and read-length mark.</summary>
	readonly Dictionary<(string Written, int Least), RuleSymbol> _externals = [];

	/// <summary>
	/// The one rule standing for a value-returning external recognizer named this — §7.1's
	/// third row, given a rule-shaped identity so everything downstream (<c>BuildsValue</c>,
	/// <c>ValueRule</c>, materialization) treats it as an ordinary typed rule and needs no
	/// case of its own.
	/// </summary>
	/// <remarks>
	/// Never looked up by name — nothing in a grammar can write this rule's name — so its
	/// namespace is a placeholder rather than one that matters: nothing downstream reads
	/// <see cref="RuleSymbol.Namespace"/> for a rule whose <see cref="RuleSymbol.Declaration"/>
	/// is null (confirmed at <c>ComputeTypes</c>'s first line, the same guarantee every
	/// built-in already relies on).
	/// </remarks>
	RuleSymbol ExternalRuleFor(string written, string valueType, int least)
	{
		if (_externals.TryGetValue((written, least), out var existing))
			return existing;

		// Named as the site writes it, the mark included, so that the two rules of one method marked and not are two.
		var name = least > 0 ? $"@{written}:+" : "@" + written;
		var rule = new RuleSymbol(name, new GrammarNamespace("<external>", null), Declaration: null);

		_externals[(written, least)] = rule;
		_rules.Add(rule);
		_bodies[rule] = ExternalNode(written) with { HasValue = true, Least = least };
		_types[rule]  = valueType;

		return rule;
	}

	/// <summary>
	/// A rule whose whole body is a call to a value-returning external recognizer takes
	/// that value — the same shape as §4.1 case 3's pass-through, applied to a producer
	/// that is not a rule the grammar wrote.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Rewritten directly rather than through <c>_produces</c>/<c>PassThrough</c>'s own
	/// generic machinery, and for a specific reason: that machinery settles whether an
	/// operand's value fits the declared type by asking <see cref="ITargetLanguage.Fits"/> as an ordinary, separately cached question — which needs both types
	/// known from grammar syntax alone, ahead of asking. The type on this side of the
	/// question is discovered by <em>this same call</em> (<see cref="ITargetLanguage.ExternalValue"/>'s <c>against</c> parameter already verified it), so
	/// nothing upstream could have pre-asked an ordinary <c>Fits</c> question about it —
	/// asking one here would be the exact "question the collector did not foresee" defect
	/// <see cref="AnsweredSymbolResolver"/> exists to catch. Fitness is settled once, by the
	/// one call already made for this exact (method, declared type) pair; what remains is
	/// mechanical — wrap the call in the same implicit capture <c>Collected</c> would have
	/// produced and give it the same <see cref="Construction.Operand"/> marker
	/// <c>PassThrough</c> would have.
	/// </para>
	/// <para>
	/// Deliberately narrow: only a rule with no capture of its own and a body that is
	/// exactly one call to a synthesized external rule. A captured use is already handled,
	/// for free, by <see cref="CaptureLayout"/> once <see cref="ExternalRuleFor"/> gives
	/// the callee a type — and is left alone here.
	/// </para>
	/// </remarks>
	void ProduceFromExternals()
	{
		foreach (var rule in _rules)
			if (rule.Declaration?.Type is { } type &&
				_bodies[rule] is Node.Call(var called, _) &&
				_bodies[called] is Node.External(var written) { HasValue: true } &&
				_language.ExternalValue(MethodOf(written), TypeName(type), out _) == ExternalValueResolution.Found)
			{
				_bodies[rule] = new Node.Construct(
					new Node.Capture("item0", _bodies[rule]), new Construction.Operand("item0"));
			}
	}

	/// <summary>What <c>&lt;&lt; n</c> or <c>&gt;&gt; n</c> said, by the alternative it was said on.</summary>
	readonly Dictionary<Node, (bool IsLeft, int Level)> _bounds = new(NodeIdentity.Instance);

	readonly Dictionary<RuleSymbol, IReadOnlyDictionary<Node, int>> _climbing = [];
	readonly Dictionary<Node, int>                                  _powers   = new(NodeIdentity.Instance);
	readonly Dictionary<Node, int>                                  _ceilings = new(NodeIdentity.Instance);

	/// <summary>
	/// <c>… &lt;&lt; 2</c> — the alternative, with what it said about its own strength
	/// recorded beside it (§4.3.1).
	/// </summary>
	/// <remarks>
	/// Beside rather than inside, like <c>recover</c>: the alternative is an ordinary one
	/// and everything that reads a body — nullability, captures, results — must go on
	/// reading it without knowing about this.
	/// </remarks>
	Node LowerBound(Expr body, bool isLeft, int level, GrammarNamespace ns)
	{
		var alternative = Lower(body, ns);

		_bounds[alternative] = (isLeft, level);

		return alternative;
	}

	readonly Dictionary<Node, Recovery> _recoveries = new(NodeIdentity.Instance);

	/// <summary>
	/// What a refusal of a rule says where the rule that said it is gone: keyed by the rule
	/// that took its place (§4's <c>on fail</c>, <see cref="RecognitionGraph.Says"/>).
	/// </summary>
	/// <remarks>
	/// By rule and not by node, so that no pass which rebuilds a body has to carry it — and
	/// only what <c>CollapseTransparent</c> hands on is here, since what an author wrote is
	/// read off the declaration and needs nobody to carry it at all.
	/// </remarks>
	readonly Dictionary<RuleSymbol, string> _says = [];

	/// <summary>
	/// <c>R* recover eol</c> — the repetition, with what to do about a broken element
	/// recorded beside it (§8.2).
	/// </summary>
	/// <remarks>
	/// The repetition itself is left an ordinary one, so backtracking, forgetting and
	/// collecting apply to it unchanged. What recovery adds is one more way out of the
	/// loop, taken where the ordinary one would have ended it.
	/// </remarks>
	Node LowerRecovery(Expr body, Expr sync, Expr? factory, GrammarNamespace ns, Expr at)
	{
		var repetition = Lower(body, ns);

		// `($q: X)* recover …` is a binding of the run by now, and `X{#q} recover …` a count; both
		// are refused with the rest of what a recovering repetition may not hold yet, rather than
		// as a `recover` on something that is not a repetition.
		if (repetition is Node.Bind or Node.Counted)
		{
			Report(
				BindingNotSupported,
				"A repetition that recovers ('recover', docs/syntax.md §8.2) may not hold a binding, a " +
				"reference or a count by a length yet.",
				at.At);

			return repetition;
		}

		if (repetition is not Node.Repeat)
		{
			Report(
				UnbuiltRecovery,
				"'recover' belongs on a repetition: it says what to do about one bad element " +
				"among many (docs/syntax.md §8.2).",
				at.At);

			return repetition;
		}

		// Without a `=>` the broken element is dropped and reported out of band (§8.3) —
		// to a `partial void` the generated class declares and the consumer may implement.
		_recoveries[repetition] = new Recovery(
			Lower(sync, ns),
			factory is null ? null : Valued(factory, $"in the value of a '=>', which is {HostLanguage}"))
		{
			At       = at.At,
			Language = _language,
		};

		return repetition;
	}

	/// <summary>
	/// <c>Number with (Point = Comma)</c> — lowered to exactly what the operand alone
	/// would be, no wrapper node, so a capture, a sequence or another <c>with</c> stays
	/// literally embedded in the enclosing rule's own body (§5.1). What is recorded is
	/// where to come back once every rule is lowered and the whole call graph is known —
	/// the same ordering <see cref="SpecializeWithSitesAndNamespaces"/> already relies on for
	/// <c>namespace (...)</c>.
	/// </summary>
	Node LowerWith(Expr expression, Expr operand, GrammarNamespace ns)
	{
		var lowered = Lower(operand, ns);

		if (_model.WithBindings.TryGetValue(expression, out var targets) && targets.Count > 0)
		{
			_pendingWith.Add(new WithSite(_currentRule!, lowered, targets, "With" + (++_withCounter), expression.At) { Made = _making });
			_withRoots.Add(lowered);
		}

		return lowered;
	}

	/// <summary>Something the notation says and the compiler cannot do yet.</summary>
	Node Unbuilt(Expr body, GrammarNamespace ns, Expr at, string id, string message)
	{
		Report(id, message, at.At);

		return Lower(body, ns);
	}

	/// <summary>
	/// A call — and, the first time a built-in is called, the body it is a call to.
	/// </summary>
	/// <remarks>
	/// §3.1 says <c>any</c>, <c>none</c>, <c>eol</c>, <c>eof</c> and <c>trivia</c> are
	/// ordinary standard-library rules rather than keywords. This is where that stops
	/// being a claim: they are lowered into the same nodes a grammar could have written
	/// itself, so every stage downstream — nullability, the checks, emission — treats
	/// them as what they are and needs to know nothing about them.
	/// <para>
	/// Registered on demand, so a grammar that never says <c>eol</c> carries no
	/// <c>eol</c>.
	/// </para>
	/// </remarks>
	Node CallTo(RuleSymbol rule, IReadOnlyList<Node> arguments)
	{
		if (rule.IsBuiltIn && !_bodies.ContainsKey(rule))
		{
			_rules.Add(rule);

			// `word` is the one built-in whose body depends on the grammar: §4.6 says what
			// continues a word, and a word is a run of that. Over kinds the split reads it
			// as the kinds that are words instead, which is the same sentence about a wider
			// alphabet — see `TerminalInventory.WordKinds`.
			_bodies[rule] = rule.Name == "word"
				? BoundaryFor(rule.Namespace) is { } boundary
					? new Node.Sequence([Boundaries(boundary), new Node.Lookahead(false, boundary)])
					: Node.Empty.Instance
				: BuiltInBody(rule.Name, _segmented);
		}

		return new Node.Call(rule, arguments);
	}

	/// <summary>The run of a word's boundary that <c>word</c> is, told where the boundary was declared.</summary>
	/// <remarks>
	/// The repetition is the grammar's, not the library's: a boundary that can match nothing makes it
	/// a repetition that does not end, and the mistake is in the declaration of the boundary, which
	/// is where it is said.
	/// </remarks>
	Node Boundaries(Node boundary)
	{
		var run = new Node.Repeat(boundary, 1, null);

		if (boundary is Node.Call(var declared, _) && declared.Declaration is { } declaration)
			_repetitionsAt[run] = declaration.At;

		return run;
	}

	/// <summary>
	/// A call, which for a parameterized rule is a rule of its own (§4.2).
	/// </summary>
	/// <remarks>
	/// The arguments arrive unlowered, because whether one is a piece of grammar or a
	/// value is decided here: a number is neither a recognizer nor lowerable into one, and
	/// stands where a count goes rather than where an operand does.
	/// </remarks>
	Node LowerCall(RuleSymbol rule, IReadOnlyList<Expr> arguments, GrammarNamespace ns, Location at)
	{
		if (rule.Declaration is not { Params.Count: > 0 })
		{
			// A rule declared without parameters called with arguments: `Path ('?' & q: Rest)?`
			// with the `&` lost is a call, and its arguments went on into the call, where nothing
			// reads them but the walks over the graph — a capture in one of them had no slot, and
			// the machine threw on it. Refused as a parameterized rule refuses the wrong count.
			if (arguments.Count > 0)
			{
				Report(
					UnbuiltCall,
					$"'{rule.Name}' takes no parameters and is given " +
					$"{arguments.Count} {(arguments.Count == 1 ? "argument" : "arguments")}.",
					at);

				return Refused();
			}

			return CallTo(rule, []);
		}

		var call = Specialize(rule, arguments, ns, at);

		// Std.Nested is read with a counter wherever a scanner or a lexer reads it, and a
		// counter needs to know which delimiter stands where it stops (NestedPair). Said where
		// the call is, because the arguments are the caller's: a parameterized rule passing
		// its own on is told at its own call, once the arguments are known. Not the rule's call
		// to itself, whose body is still being lowered.
		if (NestedPair.Is(rule) && call is Node.Call(var made, _) && _currentRule != made)
			RefuseNestedPair(made, at);

		return call;
	}

	/// <summary>The specializations of Std.Nested refused, which no other check speaks about.</summary>
	readonly HashSet<RuleSymbol> _refusedPairs = [];

	/// <summary>Why a specialization of Std.Nested is refused, or null where it is not.</summary>
	string? PairRefusal(RuleSymbol made)
	{
		if (!_bodies.TryGetValue(made, out var body) || NestedPair.Refusal(body) is not { } why)
			return null;

		_refusedPairs.Add(made);

		return why;
	}

	/// <summary>GRAM4037 at <paramref name="at"/>, for the reasons given.</summary>
	void RefuseNestedPair(IEnumerable<string> why, Location at)
	{
		Report(
			NestedNeedsLiterals,
			$"Std.Nested(open, close) needs two literals that cannot begin at one place, and here {string.Join("; ", why)}. " +
			"Write them in quotes, and give `open` and `close` different first characters (docs/syntax.md §5.2).",
			at);
	}

	/// <summary>The reasons told at a call, which a copy of what the call made does not tell again.</summary>
	readonly HashSet<string> _pairReasons = new(StringComparer.Ordinal);

	/// <summary>GRAM4037 at a call that makes a specialization of Std.Nested, where it is refused.</summary>
	void RefuseNestedPair(RuleSymbol made, Location at)
	{
		if (PairRefusal(made) is not { } why)
			return;

		_pairReasons.Add(why);
		RefuseNestedPair([why], at);
	}

	/// <summary>
	/// The specializations of Std.Nested no call made: a parameterized rebinding instantiates its
	/// replacement for the arguments the call it rebinds carried (§5.1). Said once, at the start of
	/// the grammar, with every reason, there being no call of their own to say it at; and not for
	/// a reason a call already gave, which a copy of what it made — a <c>with</c> applied to it —
	/// only repeats.
	/// </summary>
	void RefuseNestedPairs()
	{
		var reasons = new List<string>();

		foreach (var rule in _rules.ToList())
			if (NestedPair.Is(rule) && !_refusedPairs.Contains(rule) && PairRefusal(rule) is { } why &&
				!_pairReasons.Contains(why) && !reasons.Contains(why))
			{
				reasons.Add(why);
			}

		if (reasons.Count > 0)
			RefuseNestedPair(reasons, default);
	}

	/// <summary>Every specialization made so far, by the rule and what it was given.</summary>
	readonly Dictionary<string, RuleSymbol> _specialized = new(StringComparer.Ordinal);

	/// <summary>
	/// One rule per set of arguments (§4.2).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Substitution rather than dispatch: <c>List(Word, Comma)</c> becomes a rule whose
	/// body is <c>List</c>'s with <c>item</c> and <c>sep</c> replaced by what was passed.
	/// A parameter is therefore a compile-time thing entirely, which is what lets it be a
	/// recognizer at all — nothing here can call one at run time, and passing a rule as a
	/// value would need a delegate the emitted code deliberately does not have.
	/// </para>
	/// <para>
	/// Two calls with the same arguments share a specialization, keyed by what the
	/// arguments lower to. So <c>List(Word, Comma)</c> written twice is one rule and one
	/// recognizer, and the machine's own recursion check sees a cycle where there is one.
	/// </para>
	/// </remarks>
	Node Specialize(RuleSymbol rule, IReadOnlyList<Expr> arguments, GrammarNamespace ns, Location at)
	{
		var declaration = rule.Declaration!;

		// §4.2: a recursive call that wraps its own argument specializes for ever, and
		// "for ever" in a source generator is a stack overflow — which is not an exception
		// and takes the process with it, so the author's IDE loses the compiler rather than
		// showing a message about their grammar. Checked on the way in, before the
		// arguments are lowered, because lowering an argument is where the recursion is.
		if (_specializing.Count >= SpecializationDepth)
		{
			Report(
				UnbuiltCall,
				$"'{rule.Name}' is called with an argument built from its own, so every call needs " +
				"another rule and there is no end to them — "                                        +
				$"{_specializing[0]} … {_specializing[^1]}, and growing. "                           +
				"§4.2 rejects this when the grammar is built rather than letting it run.",
				declaration.At);

			return Node.Empty.Instance;
		}

		if (declaration.Params.Count != arguments.Count)
		{
			Report(
				UnbuiltCall,
				$"'{rule.Name}' takes {declaration.Params.Count} " +
				$"{(declaration.Params.Count == 1 ? "parameter" : "parameters")} and is given " +
				$"{arguments.Count}.",
				at);

			return Refused();
		}

		// Lowered in the caller's own substitution, because an argument may name one of
		// the caller's parameters: `Pair(item) = List(item, Comma)` passes on what it was
		// given rather than a parameter of its own.
		var passed = new List<Node?>(arguments.Count);
		var counts = new List<int?>(arguments.Count);
		var values = new List<string?>(arguments.Count);

		// §4.2 gives a parameter's kind by what its own declaration says — a C# type makes
		// it a value, anything else a recognizer — and the argument is read as that kind.
		// The same `' '` is a piece of grammar where the parameter is a recognizer and a
		// `char` where it is a value, which is why this pairs the two rather than reading
		// the argument alone.
		for (var i = 0; i < arguments.Count; i++)
		{
			var parameter = declaration.Params[i];
			var argument  = arguments[i];

			if (parameter.Type is { } kind && (kind.IsHost || IsTypeKeyword(kind.Name)))
			{
				// A value is a literal, or a value this rule was handed itself. §4.2's
				// other spelling — a value captured earlier in the parse — is not one: a
				// specialization is made before anything runs, and a captured value
				// exists only while it does (docs/internal/next.md).
				var value = argument switch
				{
					Expr.Number(var number) => Text(number),
					Expr.Literal            => Text(argument),
					Expr.Reference(false, var named, _) when _values.TryGetValue(named, out var carried)
						=> carried,
					_ => null,
				};

				if (value is null)
				{
					Report(
						UnbuiltCall,
						$"'{parameter.Name}' is declared as the {HostLanguage} type '{TypeName(kind)}', which " +
						"docs/syntax.md §4.2 makes a value, and a value is a literal or a value this " +
						"rule was handed itself. Pass one, or drop the type to make it a recognizer.",
						parameter.At);

					return Node.Empty.Instance;
				}

				// What C# will make of the literal, against what the parameter says it is.
				// The resolver is the seam that knows; one that admits everything leaves
				// the answer to the consumer's own compiler, which is where §7.4 puts
				// every other question about the C# a grammar wrote.
				if (LiteralType(argument) is { } actual &&
					!_language.Fits(actual, TypeName(kind)))
				{
					Report(
						UnbuiltCall,
						$"'{parameter.Name}' is declared as '{TypeName(kind)}' and is passed a {actual}.",
						parameter.At);

					return Node.Empty.Instance;
				}

				passed.Add(null);
				values.Add(value);

				// A number is the one value a quantifier count can also be.
				counts.Add(argument switch
				{
					Expr.Number(var number) => number,
					Expr.Reference(false, var named, _) when _counts.TryGetValue(named, out var forwarded)
						=> forwarded,
					_ => null,
				});

				continue;
			}

			// A number is a value whatever the parameter's declaration says, because a
			// quantifier count is where one goes and `Digits(n) = ['0'..'9']{n}` is how
			// §4.2's own example writes it — the type is what a rule needs only when the
			// value reaches C#.
			if (argument is Expr.Number(var count))
			{
				passed.Add(null);
				counts.Add(count);
				values.Add(Text(count));

				continue;
			}

			if (argument is Expr.Reference(false, var handed, _) &&
				(_counts.ContainsKey(handed) || _values.ContainsKey(handed)))
			{
				passed.Add(null);
				counts.Add(_counts.TryGetValue(handed, out var number) ? number : null);
				values.Add(_values.TryGetValue(handed, out var held) ? held : null);

				continue;
			}

			// Lowered here and read inside the rule it is passed to, which is another rule: a
			// binding is read only in the rule that bound it.
			var known = _pendingWith.Count;

			passed.Add(RefuseBoundText(argument, $"in an argument of '{rule.Name}', which is read inside that rule")
				? Node.Empty.Instance
				: Lower(argument, ns));
			counts.Add(null);
			values.Add(null);

			// Where it was written, for a check once it is read inside the rule — kept where a
			// parameter passed it on, since those are the same nodes, written further out.
			if (passed[^1] is { } lowered)
				foreach (var node in NodeWalk.Descendants(lowered))
					if (!ReferenceEquals(node, Node.Empty.Instance) && !ReferenceEquals(node, Node.Glue.Instance) && !_argumentOrigins.ContainsKey(node))
						_argumentOrigins[node] = ns;

			RefuseWithInArgument(rule, known);
		}

		RefuseHeaderBoundArguments(rule, arguments, passed, ns);

		var rules = _rules.Count;
		var call  = Instantiate(rule, passed, counts, values);

		_callArguments[call] = passed;

		RefuseForwardedArguments(rule, ((Node.Call)call).Rule, arguments, passed, ns, reused: _rules.Count == rules);

		return call;
	}

	/// <summary>
	/// Refuses a <c>with</c> expression written inside an argument of a parameterized rule, at
	/// any depth (GRAM4041): every site recorded while the argument was lowered, in the rule
	/// the call is written in.
	/// </summary>
	/// <remarks>
	/// An instance is one rule for every call that passes the same arguments, keyed by what they
	/// lower to — and a <c>with</c> lowers to its operand alone, so <c>L(D with (D = Y))</c> and
	/// <c>L(D)</c> are one instance. The site is recorded against the rule the call is written
	/// in, whose body the operand is not in, and the splice found nothing to rewrite: the parser
	/// read the argument as though the <c>with</c> had not been written. A site recorded in an
	/// instance's own body while the argument was lowered — a rule the argument calls, whose
	/// declaration holds a <c>with</c> — is that instance's, not the argument's, and is left to
	/// the order.
	/// </remarks>
	void RefuseWithInArgument(RuleSymbol rule, int known)
	{
		for (var at = known; at < _pendingWith.Count; at++)
		{
			var site = _pendingWith[at];

			if (site.Rule != _currentRule || !_withInArguments.Add(site))
				continue;

			Report(
				WithInArgument,
				$"A 'with' inside an argument of '{rule.Name}' is not supported yet: an instance of a " +
				"parameterized rule is one rule for every call that passes the same argument, " +
				"whatever each call rebinds in it, and this rebinding would be dropped. Declare a " +
				"rule with the rebinding and pass that rule.",
				site.At);
		}
	}

	/// <summary>
	/// The sites <see cref="RefuseWithInArgument"/> has refused: once each, however deep the
	/// call that holds them.
	/// </summary>
	readonly HashSet<WithSite> _withInArguments = [];

	/// <summary>The C# type a literal argument is, or null where the argument is not one.</summary>
	string? LiteralType(Expr argument)
	{
		return argument switch
		{
			Expr.Number            => _language.Spelling(KnownType.Int32),
			Expr.Literal(true, _)  => _language.Spelling(KnownType.Char),
			Expr.Literal(false, _) => _language.Spelling(KnownType.Text),
			_                      => null,
		};
	}

	/// <summary>The namespaces of every call in <paramref name="node"/>, in the order its text names them.</summary>
	static string CallSites(Node node)
	{
		var sites = new StringBuilder();

		void Visit(Node one)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Visit(one);

					return true;
				});

				return;
			}

			if (one is Node.Call(var called, _))
				sites.Append('|').Append(NamespacePath(called.Namespace));

			foreach (var child in one.Children)
				Visit(child);
		}

		Visit(node);

		return sites.ToString();
	}

	static string NamespacePath(GrammarNamespace ns)
	{
		var path = ns.Name;

		for (var parent = ns.Parent; parent is not null; parent = parent.Parent)
			path = parent.Name + "." + path;

		return path;
	}

	/// <summary>
	/// The specialization itself, from arguments already lowered — split from
	/// <see cref="Specialize"/> so a parameterized rebinding can build the replacement's
	/// specialization for the same arguments a call already carried (§5.1), long after
	/// <c>LowerAll</c> has run.
	/// </summary>
	Node Instantiate(
		RuleSymbol rule, IReadOnlyList<Node?> passed, IReadOnlyList<int?> counts,
		IReadOnlyList<string?> values)
	{
		var declaration = rule.Declaration!;

		// Keyed by what the arguments are, so two calls that pass the same things share
		// one specialization — and a value is part of that: `Padded(Word, ' ')` and
		// `Padded(Word, '\t')` are two rules, not one.
		//
		// A rule is told by where it is as well as by its name: `Word` in two namespaces is two
		// rules, and so are two templates of one name. A node prints only the names of the rules
		// it calls, so the namespaces of those calls are appended in the order they print.
		var key = NamespacePath(rule.Namespace) + "." + rule.Name + "(" + string.Join(", ", passed.Select((node, i) =>
			node?.ToString() ?? values[i] ?? "?")) + ")" +
			string.Concat(passed.Select(static node => node is null ? "" : CallSites(node)));

		if (_specialized.TryGetValue(key, out var made))
			return new Node.Call(made, []);

		var specialized = new RuleSymbol(NameFor(rule, passed, counts, values), rule.Namespace, declaration);

		_specialized[key] = specialized;
		_rules.Add(specialized);

		// What this specialization is an instance of, and of what arguments — the one
		// fact a parameterized rebinding needs later: a call to it is a call to the rule
		// with these arguments, and the binding replaces the rule, not the instance.
		_origins[specialized] = (rule, passed, counts, values);

		// Before lowering, for the same reason an ordinary rule is: a specialization that
		// reaches itself would otherwise recurse here rather than be reported.
		_bodies[specialized] = Node.Empty.Instance;

		var outerArguments = _arguments;
		var outerCounts    = _counts;
		var outerValues    = _values;

		_arguments = new Dictionary<string, Node>(StringComparer.Ordinal);
		_counts    = new Dictionary<string, int>(StringComparer.Ordinal);
		_values    = new Dictionary<string, string>(StringComparer.Ordinal);

		for (var i = 0; i < passed.Count; i++)
		{
			if (passed[i] is { } node)
				_arguments[declaration.Params[i].Name] = node;

			if (counts[i] is { } count)
				_counts[declaration.Params[i].Name] = count;

			if (values[i] is { } value)
				_values[declaration.Params[i].Name] = value;
		}

		_specializing.Add(specialized.Name);

		var outerRule = _currentRule;
		_currentRule  = specialized;

		_bodies[specialized] = LowerBody(specialized, declaration.Body, rule.Namespace);
		_currentRule         = outerRule;
		_arguments           = outerArguments;
		_counts              = outerCounts;
		_values             = outerValues;

		_specializing.RemoveAt(_specializing.Count - 1);

		if (declaration.Type is { } declared)
		{
			if (declared.IsHost || IsTypeKeyword(declared.Name))
			{
				_types[specialized] = TypeName(declared);
			}

			// §4.2: `: item` is the result being whatever the argument produces, and that
			// is knowable here and only here — this specialization has one concrete
			// argument. What it produces is not known yet, though: rule types are worked
			// out after every body is lowered, so the pairing is recorded and resolved
			// there. §4.1 case 3 — a type naming a rule rather than a parameter — stays
			// refused where it is declared.
			// §4.2: the result is whatever the argument produces, and which argument that is
			// is knowable here and only here — this specialization has one concrete one.
			// What it produces is not known yet, since rule types are worked out after every
			// body is lowered, so the pairing is recorded and resolved there.
			else if (declaration.Params.Any(one => one.Name == declared.Name))
			{
				for (var i = 0; i < declaration.Params.Count; i++)
					if (declaration.Params[i].Name == declared.Name && passed[i] is Node.Call(var produced, _))
						_produces[specialized] = (produced, declared.IsSequence);
			}
		}

		return new Node.Call(specialized, []);
	}

	/// <summary>
	/// A specialization whose result type is its argument's, and whether it collects them
	/// (§4.2). Resolved once every rule's own type is known.
	/// </summary>
	readonly Dictionary<RuleSymbol, (RuleSymbol Produces, bool IsSequence)> _produces = [];

	/// <summary>
	/// What each specialization is an instance of, and of what arguments — read by a
	/// parameterized rebinding (§5.1), which replaces the rule a call named and keeps
	/// the call's arguments, so it must be able to say "the same arguments, of the
	/// replacement" long after the call itself was lowered away.
	/// </summary>
	readonly Dictionary<RuleSymbol, (
		RuleSymbol Origin, IReadOnlyList<Node?> Passed, IReadOnlyList<int?> Counts,
		IReadOnlyList<string?> Values)> _origins = [];

	/// <summary>A repetition count: written, or the name of a parameter that carries one.</summary>
	int? Counted(int? written, string? name, Expr at)
	{
		if (written is not null || name is null)
			return written;

		if (_counts.TryGetValue(name, out var passed))
			return passed;

		Report(
			UnbuiltCall,
			$"'{name}' is a repetition count and no number was passed for it. A count may name " +
			"a parameter of the rule it is in, and that parameter has to be given a number at " +
			"every call (docs/syntax.md §4.2).",
			at.At);

		return null;
	}

	/// <summary>What each numeric parameter stands for while a specialization is lowered.</summary>
	Dictionary<string, int> _counts = new(StringComparer.Ordinal);

	/// <summary>How deep specializations may nest before the grammar is called runaway.</summary>
	/// <remarks>
	/// Generous, because a grammar built out of <c>Lex(List(Padded(…)))</c> is doing
	/// nothing wrong and nesting is how it says so. What this stops is unbounded growth,
	/// which passes this depth almost at once.
	/// </remarks>
	const int SpecializationDepth = 24;

	/// <summary>The specializations being lowered, outermost first.</summary>
	readonly List<string> _specializing = [];

	/// <summary>What each parameter stands for while a specialization is being lowered.</summary>
	Dictionary<string, Node> _arguments = new(StringComparer.Ordinal);

	/// <summary>
	/// What a specialization is called: the rule, and what it was given.
	/// </summary>
	/// <remarks>
	/// <c>List(Word, Comma)</c> is <c>List_Word_Comma</c>, so a diagnostic and a generated
	/// method both name something the author can find in the grammar. An argument that is
	/// not a call has no name of its own and is numbered instead — the alternative is a
	/// method named after a character class.
	/// </remarks>
	string NameFor(
		RuleSymbol rule, IReadOnlyList<Node?> passed, IReadOnlyList<int?> counts,
		IReadOnlyList<string?> values)
	{
		var name = rule.Name;

		for (var i = 0; i < passed.Count; i++)
			name += "_" + (passed[i] switch
			{
				// A number reads as itself; any other value is a piece of C# and its
				// characters are not all ones an identifier may hold, so it is named by
				// where it stands instead. The name only has to be distinct and legible —
				// and by position rather than by a running count, so that two values in
				// one call do not come out under the same word.
				null when counts[i] is { } count => Text(count),
				null                             => "value" + Text(i),
				Node.Call(var called, _)         => called.Name.Replace(".", "_"),
				_                                => Text(_specialized.Count),
			});

		var taken = name;

		for (var i = 2; Named(taken); i++)
			taken = name + "_" + Text(i);

		return taken;
	}

	static string Text(int value)
	{
		return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
	}

	bool Named(string name)
	{
		foreach (var rule in _rules)
			if (string.Equals(rule.Name, name, StringComparison.Ordinal))
				return true;

		return false;
	}

	static Node BuiltInBody(string name, bool segmented)
	{
		return name switch
		{
			// In a grammar that names `eos` the boundary is the joiner, which `eos` reads and `any`
			// does not (GrammarNormalizer.Segments.cs). `eof` stays the end of everything.
			"any" when segmented => new Node.Element(IsNegated: true, [new CharRange(Joiner, Joiner)], [], []),
			"eos"                => new Node.Literal(Joiner.ToString()),
			"any"                => AnyItem,
			"eol" => new Node.Choice([new Node.Literal("\r\n"), new Node.Literal("\n"), new Node.Literal("\r")]),
			"eof" => new Node.Lookahead(IsPositive: false, AnyItem),

			// `none`, and `trivia` until a grammar shadows it with one of its own (§4.5).
			_ => Node.Empty.Instance,
		};
	}

	/// <summary>The complement of nothing: one item, whatever it is.</summary>
	static Node.Element AnyItem => new(IsNegated: true, [], [], []);

	static (int Min, int? Max) Bounds(QuantifierKind kind, int? count)
	{
		return kind switch
		{
			QuantifierKind.Optional => (0, 1),
			QuantifierKind.ZeroOrMore => (0, null),
			QuantifierKind.OneOrMore => (1, null),
			_ => (count ?? 0, count),
		};
	}

	RuleSymbol RuleOf(Expr expression, string name)
	{
		return _model.Bindings.TryGetValue(expression, out var symbol) && symbol is RuleSymbol rule
			? rule
			: Unresolved(name);
	}

	/// <summary>
	/// Where each repetition was written, for a diagnostic about it: one rule may hold two, and
	/// each is told where it is rather than both at the rule.
	/// </summary>
	readonly Dictionary<Node, Location> _repetitionsAt = new(NodeIdentity.Instance);

	/// <summary>Records where the repetition <paramref name="lowered"/> holds was written.</summary>
	Node Placed(Node lowered, Location at)
	{
		var repetition = lowered is Node.Bind(_, var bound, _) ? bound : lowered;

		if (repetition is Node.Repeat or Node.Counted)
			_repetitionsAt[repetition] = at;

		return lowered;
	}

	/// <summary>
	/// <paramref name="copy"/>, a repetition rebuilt or copied from <paramref name="original"/>,
	/// told where the original was written.
	/// </summary>
	Node Placed(Node original, Node copy)
	{
		if (_repetitionsAt.TryGetValue(original, out var at))
			_repetitionsAt[copy] = at;

		return copy;
	}

	/// <summary>
	/// What a refused call stands as: an empty node of its own, so that the checks after it can
	/// tell it from one the grammar wrote. A repetition over it was told that its body can match
	/// without consuming input, above the refusal that was the reason; the call is the one
	/// mistake to tell.
	/// </summary>
	Node Refused()
	{
		var stand = new Node.Empty();

		_refused.Add(stand);

		return stand;
	}

	/// <summary>Every node a refused call stands as (<see cref="Refused"/>).</summary>
	readonly HashSet<Node> _refused = new(NodeIdentity.Instance);

	/// <summary>Binding already reported it; a placeholder keeps lowering going.</summary>
	static RuleSymbol Unresolved(string name)
	{
		return new(name, new GrammarNamespace("<unresolved>", null), Declaration: null);
	}

	/// <summary>
	/// Values in `=&gt;` and `when` are host code by the time they get here — rendered by the target
	/// language, node by node, not described.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What comes out is pasted into the generated file and compiled there, so a name that resolves
	/// to nothing is the host compiler's error to report, on the grammar's line (§7.6). The `@` is
	/// not part of it: it marks the crossing into the host's code and does not survive it.
	/// </para>
	/// <para>
	/// The grammar's own expression is the neutral description already: a fragment, a reference
	/// with its type arguments, a construction of a generated type, a call, a literal. So it is not
	/// translated into a second one; each node is handed to the language to write, and every later
	/// stage goes on reading the text, as it always has.
	/// </para>
	/// </remarks>
	string Text(Expr value)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Text(value));

		return value switch
		{
			Expr.HostFragment(var text) => _language.RenderFragment(text),
			Expr.Reference(_, var name, var types) => Referenced(name, types, _language),

			// §3.7: a rule's name without `@` builds the type the grammar generates for that rule.
			// It used to go across as written, a call of a type, which C# does not compile (CS1955).
			Expr.Call(Expr.Reference(false, _, _), var arguments) when _model.Bindings.TryGetValue(value, out var bound) &&
				bound is RuleSymbol rule =>
				_language.RenderConstruction(Built(rule, value), [.. arguments.Select(Text)]),

			Expr.Call(var target, var arguments) =>
				_language.RenderCall(Text(target), [.. arguments.Select(Text)]),

			// A character literal with no character in it is not something an author can
			// mean, but it is something a broken file can hold — and this runs on a grammar
			// the lexer has already reported, because normalization does not stop at the
			// first diagnostic. Answered rather than thrown on (found by the fuzzer).
			Expr.Literal(true, var text) => _language.RenderCharacter(text),
			Expr.Literal(false, var text) => _language.RenderText(text),
			_ => value.ToString(),
		};
	}

	/// <summary>
	/// The type a construction <c>Pair(a, b)</c> builds, by the name the class it is written into reads
	/// it by; what it builds it from is held to the rule's captures once they are known
	/// (<see cref="CheckNamedTypes"/>).
	/// </summary>
	string Built(RuleSymbol rule, Expr call)
	{
		var name = _language.GeneratedTypeName(rule);

		_namedTypes[name] = rule;

		if (_currentRule is { } within)
			_built.Add((within, rule, (Expr.Call)call));

		return name;
	}

	/// <summary>Every construction of a grammar's type: the rule it is written in, the rule it builds, the call.</summary>
	readonly List<(RuleSymbol Within, RuleSymbol Rule, Expr.Call Call)> _built = [];

	/// <summary>A reference to a host member or type, with the type arguments written after it.</summary>
	static string Referenced(string name, IReadOnlyList<TypeRef> types, ITargetLanguage language)
	{
		return language.RenderReference(name, [.. types.Select(type => TypeName(type, language))]);
	}

	/// <summary>A type as it is written in the target language, which is as the grammar wrote it.</summary>
	internal static string TypeName(TypeRef type, ITargetLanguage language)
	{
		var element = type.IsOptional ? language.OptionalOf(type.Name) : type.Name;

		return type.IsSequence ? language.SequenceOf(element) : element;
	}

	/// <summary>The same, in the language this grammar is normalized for.</summary>
	string TypeName(TypeRef type)
	{
		return TypeName(type, _language);
	}

	/// <summary>
	/// A set of one-item tests, with references to elementary rules merged into it.
	/// </summary>
	/// <remarks>
	/// §3.1 allows only ranges, characters and references to other elementary rules
	/// inside brackets, and merging is what makes that restriction mean something: a set
	/// stays one test against one item however it was written, and nothing downstream
	/// has to know a reference was ever there.
	/// </remarks>
	Node.Element LowerElementSet(bool negated, IReadOnlyList<Elem> items, Expr set)
	{
		var ranges     = new List<CharRange>();
		var categories = new List<string>();
		var references = new List<Symbol>();

		foreach (var item in items)
		{
			switch (item)
			{
				// Both ends, not just the first. An empty upper bound reaches here from a
				// malformed range the parser has already reported — `['a'..'']` — and the
				// guard let it through to be indexed, which is a generator crash rather than
				// a grammar error. What it lowers to is nothing: the set goes on without it,
				// and the diagnostic that is already there is what the author reads.
				case Elem.Chars({ Length: > 0 } from, var to) when (to is null || to.Length > 0):
					ranges.Add(new CharRange(from[0], (to ?? from)[0]));
					break;

				case Elem.Category(var name):
					categories.Add(name);
					break;

				case Elem.Ref(var reference):
					Merge(reference, ranges, categories, references);
					break;
			}
		}

		return Segmented(new Node.Element(negated, Coalesce(ranges), categories, references), items, set);

		void Merge(Expr.Reference reference, List<CharRange> into, List<string> alsoInto, List<Symbol> unresolved)
		{
			if (!_model.Bindings.TryGetValue(reference, out var symbol))
			{
				Report(
					UnsupportedElement,
					$"'{reference.Name}' is not a rule.",
					set.At);

				unresolved.Add(Unresolved(reference.Name));

				return;
			}

			// The brackets are the contract: this C# method tests exactly one input item.
			// Emission writes Name(c), and the C# compiler resolves that overload — once the
			// host has said there is one it could resolve (GRAM4025), which is said here about
			// the brackets rather than by C# about a generated file.
			if (symbol is HostSymbol predicate)
			{
				switch (_language.ExternalMethod(predicate.Name, ExternalMethodRole.Predicate))
				{
					case ExternalMethodResolution.NoMethod:
						Report(
							UnresolvedExternal,
							$"'@{predicate.Name}' names no method the parser can call. A predicate in an element " +
							$"set is 'static bool {predicate.Name}(char c)', declared in the class the grammar is " +
							"attached to, a class around it, or one it derives from (docs/syntax.md §7.1).",
							reference.At);

						break;

					case ExternalMethodResolution.NoOverload:
						Report(
							UnresolvedExternal,
							$"'{predicate.Name}' has no overload the parser can call as a predicate in an element " +
							$"set: 'static bool {predicate.Name}(char c)', that the class the grammar is attached " +
							"to can reach (docs/syntax.md §7.1).",
							reference.At);

						break;

					case ExternalMethodResolution.Hidden:
						Report(UnresolvedExternal, HiddenByPublication(predicate.Name), reference.At);

						break;
				}

				unresolved.Add(symbol);
				return;
			}

			if (symbol is not RuleSymbol rule)
			{
				Report(UnsupportedElement, $"'{reference.Name}' is not a rule.", set.At);
				unresolved.Add(symbol);
				return;
			}

			// Not a set but a call: what it refers to must be one item drawn from a set,
			// or the brackets would be testing something that is not an item.
			// In a grammar that names `eos` a class that calls a predicate is read where the joiner
			// is not (SegmentedPredicates), and is still one class to merge. Only that look: one the
			// author wrote is not a class.
			var theirs = BodyOf(rule) is Node.Sequence([Node.Lookahead { BeforeSegmentEnd: true }, Node.Element { IsNegated: false } guarded])
				? guarded
				: BodyOf(rule);

			if (theirs is not Node.Element(false, var theirRanges, var theirCategories, var theirReferences))
			{
				Report(
					UnsupportedElement,
					$"'{rule.Name}' is not an elementary rule, so it cannot appear inside an element set. " +
					"Only ranges, characters and rules that are themselves a single element set are allowed.",
					set.At);

				return;
			}

			// The rule is gone from here the moment its ranges are: `[Digit | '_']` is one
			// set afterwards and names nothing. Written down, because naming a rule inside a
			// set is using it, and nothing after this could tell (GRAM4018).
			_mergedElements.Add(rule);

			into.AddRange(theirRanges);
			alsoInto.AddRange(theirCategories);
			unresolved.AddRange(theirReferences);
		}
	}

	/// <summary>Rules an element set drew its own items from, which dissolves them.</summary>
	readonly HashSet<RuleSymbol> _mergedElements = [];

	/// <summary>
	/// Sorts and merges ranges: `'a' | 'b'` becomes `'a'..'b'`, a range swallows what it
	/// contains, duplicates fall away. Order among them is not observable, since a set
	/// matches exactly one item — which is what makes this fold legal.
	/// </summary>
	static IReadOnlyList<CharRange> Coalesce(List<CharRange> ranges)
	{
		if (ranges.Count < 2)
			return ranges;

		ranges.Sort((x, y) => x.From != y.From ? x.From.CompareTo(y.From) : x.To.CompareTo(y.To));

		var merged = new List<CharRange> { ranges[0] };

		for (var i = 1; i < ranges.Count; i++)
		{
			var last = merged[^1];
			var next = ranges[i];

			if (next.From <= last.To || next.From == last.To + 1)
				merged[^1] = new CharRange(last.From, (char)Math.Max(last.To, next.To));
			else
				merged.Add(next);
		}

		return merged;
	}

	/// <summary>
	/// A repetition, spaced between its turns where what it repeats has seams of its own.
	/// </summary>
	/// <remarks>
	/// <para>
	/// §4.5 inserts trivia at every seam between the operands of a sequence. The turns of a
	/// repetition are such a seam wherever the thing repeated is itself a sequence:
	/// <c>A &amp; (S &amp; A)*</c> is how one writes <c>A S A S A</c>, and in that reading
	/// every join is between operands — the one that wraps around included. An author who
	/// wrote <c>S &amp; A</c> has already said that a space may stand between <c>S</c> and
	/// <c>A</c>; refusing one between <c>A</c> and the next <c>S</c> is the same seam
	/// answered two ways.
	/// </para>
	/// <para>
	/// What that keeps is the reason the insertion was ever held back. A lexeme is a
	/// repetition of a *single* operand — <c>['0'..'9']+</c>, <c>Letter+</c>, <c>Word*</c> —
	/// and a single operand has no seam inside a turn, so it gets none between them either.
	/// <c>1 2</c> is still two numbers and <c>a b</c> still two names.
	/// </para>
	/// <para>
	/// An optional is left alone: it has no second turn, so it has no seam to space.
	/// A repetition of a choice is left alone too, which is what keeps <c>trivia</c>'s own
	/// usual shape — <c>(Space | Comment)*</c> — from being asked to space itself. Spacing a
	/// repetition of one thing is the case that cannot be inferred, and stays what §4.5 says
	/// it is: <c>Attribute &amp; (trivia &amp; Attribute)*</c>, written out.
	/// </para>
	/// </remarks>
	Node Repeated(Node body, int min, int? max, GrammarNamespace ns)
	{
		if (max is 0 or 1 || body is not Node.Sequence(var operands) || TriviaFor(ns) is not { } trivia)
			return new Node.Repeat(body, min, max);

		// The same restraint as the sequence seam: a turn that already leads with the
		// author's own trivia needs none prepended. A repetition whose turn is a valued
		// rule is a list too, and is spaced by SpaceLists — after the types exist,
		// because valuedness is what tells a collected thing from a lexeme's inside.
		if (IsSeam(operands[0], trivia))
			return new Node.Repeat(body, min, max);

		var spaced = new List<Node>(operands.Count + 1) { trivia };

		spaced.AddRange(operands);

		return new Node.Repeat(new Node.Sequence(LooksPlaced(spaced, trivia)), min, max);
	}

	Node LowerSequence(IReadOnlyList<Expr> operands, GrammarNamespace ns)
	{
		var nodes  = new List<Node>();
		var trivia = TriviaFor(ns);

		// Whether an operand that reads stands earlier in this sequence, and where the run of
		// looks right before the next one begins.
		var read  = false;
		var looks = -1;

		foreach (var operand in operands)
		{
			var lowered = Lower(operand, ns);

			if (trivia is null)
			{
				nodes.Add(lowered);

				continue;
			}

			// Not before a `when`. §4.5 separates operands, and a guard is not one:
			// it reads nothing, so there is no token on its other side for a seam to
			// separate. Weaving one anyway cost a trivia scan per guard and did
			// something worse than cost — it made the extent of an alternative depend
			// on whether its guard stood last, so a rule read more input when a guard
			// passed than when its unguarded twin matched the same text. The guard
			// evaluates where the operand before it ended, which is also what its
			// `parserSpan` now says.
			if (lowered is Node.Guard)
			{
				nodes.Add(lowered);
				looks = -1;

				continue;
			}

			// Nor between a look and the operand after it. A look reads nothing either, and
			// woven on both sides of one, the two seams split the trivia between them in every
			// way they can: the look then tested a place inside the whitespace where nothing
			// begins, and `?!Keyword & Name` let a keyword through as a name. The seam goes
			// before the run of looks, which stand where the operand after them begins.
			if (IsLook(lowered))
			{
				if (looks < 0)
					looks = nodes.Count;

				nodes.Add(lowered);

				continue;
			}

			// Not next to trivia the author already wrote. §4.5's own argument for
			// unconditional insertion is that a second application consumes nothing;
			// withholding ours where theirs already stands is the same statement made
			// without multiplying readings — `trivia & trivia` is one seam, and every
			// spelling of it the search would otherwise walk is the same span split two
			// ways.
			if (read && !IsSeam(lowered, trivia))
			{
				var at = looks >= 0 ? looks : nodes.Count;

				if (!IsSeam(nodes[at - 1], trivia))
					nodes.Insert(at, trivia);
			}

			nodes.Add(lowered);

			read  = true;
			looks = -1;
		}

		// Looks with nothing after them that reads keep the seam before them: they look at
		// what follows the sequence, past its trivia.
		if (trivia is not null && looks >= 0 && read && !IsSeam(nodes[looks - 1], trivia))
			nodes.Insert(looks, trivia);

		return LooksPlaced(Flatten(MergeLiterals(nodes, _withRoots), _withRoots), trivia);
	}

	/// <summary>
	/// <c>?=X</c> or <c>?!X</c>: in a spaced namespace, a test of the next token (§3.4, §4.5).
	/// </summary>
	/// <remarks>
	/// Over tokens a look sees the next token, because the lexer skipped the trivia before it.
	/// Over characters it stands at a seam, and a seam that may give back what it read leaves the
	/// place it tests undecided: anywhere inside the whitespace. So the look reads the trivia
	/// itself, kept, and tests what comes after it — the same place on every reading of the seam,
	/// and the place a token would begin. Where it provably stands there already — right after a
	/// seam that keeps what it read — it is put back as written (<see cref="LooksPlaced(Node, Node?)"/>);
	/// right after <c>~</c> it tests right here, which is what <c>~</c> says.
	/// </remarks>
	Node Looked(bool positive, Node tested, GrammarNamespace ns)
	{
		return TriviaFor(ns) is { } trivia
			? Node.Lookahead.Past(positive, tested, trivia)
			: new Node.Lookahead(positive, tested);
	}

	/// <summary>Whether a node is a look, captured or not: an operand that reads nothing.</summary>
	static bool IsLook(Node node)
	{
		return node is Node.Lookahead or Node.Capture(_, Node.Lookahead);
	}

	/// <summary>
	/// A sequence with every look that stands right after a seam that keeps what it read, or right
	/// after <c>~</c>, put back to test where it stands.
	/// </summary>
	Node LooksPlaced(Node node, Node? trivia)
	{
		return node is Node.Sequence(var parts) && LooksPlaced(parts, trivia) is var placed && !ReferenceEquals(placed, parts)
			? new Node.Sequence(placed)
			: node;
	}

	IReadOnlyList<Node> LooksPlaced(IReadOnlyList<Node> parts, Node? trivia)
	{
		var        keeps  = trivia is not null && Keeps(trivia);
		List<Node>? placed = null;

		for (var i = 0; i < parts.Count; i++)
		{
			if (!IsPast(parts[i]))
				continue;

			// Looks and guards read nothing, so the ones before this one stand where it does.
			var before = i - 1;

			while (before >= 0 && (IsLook(parts[before]) || parts[before] is Node.Guard))
				before--;

			if (before < 0 || !(parts[before] is Node.Glue || keeps && IsSeam(parts[before], trivia!)))
				continue;

			placed ??= [.. parts];

			placed[i] = parts[i] switch
			{
				Node.Lookahead look                             => look.Here(),
				Node.Capture(_, Node.Lookahead look) captured => captured with { Body = look.Here() },
				var other                                       => other,
			};
		}

		return placed ?? parts;
	}

	static bool IsPast(Node node)
	{
		return node is Node.Lookahead { PastTrivia: true } or Node.Capture(_, Node.Lookahead { PastTrivia: true });
	}

	/// <summary>Whether the trivia keeps what it read: braced, or forwarding to a rule that is.</summary>
	bool Keeps(Node trivia)
	{
		var seen = new HashSet<RuleSymbol>();
		var node = trivia;

		while (node is Node.Call(var rule, _) && seen.Add(rule))
			node = BodyOf(rule);

		return node is Node.Atomic;
	}

	/// <summary>
	/// <c>a ~ b</c> — the operands in order with no seam between them, and a node that
	/// says so where a seam would otherwise be invisible (§4.5).
	/// </summary>
	/// <remarks>
	/// The whole of what <c>~</c> withholds is <see cref="LowerSequence"/>'s insertion.
	/// Over characters that is enough by itself: with nothing woven between them the
	/// operands are adjacent because there is nowhere for anything to stand. Over kinds
	/// the scanner skipped the trivia before the tokens were made, so the two operands
	/// are two tokens whether or not anything stood between them, and the gap has to be
	/// asked about — which is what <see cref="Node.Glue"/> is, and why it is written here
	/// rather than left to the split: the notation means one thing, and a grammar that is
	/// lexically split reads the same language as one that is not.
	/// </remarks>
	Node LowerGlued(IReadOnlyList<Expr> operands, GrammarNamespace ns)
	{
		var nodes = new List<Node>();

		foreach (var operand in operands)
		{
			if (nodes.Count > 0)
				nodes.Add(Node.Glue.Instance);

			nodes.Add(Lower(operand, ns));
		}

		return LooksPlaced(Flatten(nodes, _withRoots), TriviaFor(ns));
	}

	/// <summary>Whether a node is a bare application of the namespace's own trivia.</summary>
	static bool IsSeam(Node node, Node trivia)
	{
		return node is Node.Call(var called, _) &&
		trivia is Node.Call(var seam, _) &&
		ReferenceEquals(called, seam);
	}

	/// <summary>
	/// §4.6: a literal that is all word characters may not be the start of a longer word.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The same shape as trivia and for the same reason: an ordinary rule, shadowed to turn
	/// it on, and the insertion dropped entirely while it is empty — so a regex or a feed
	/// grammar pays nothing and a language grammar pays one line.
	/// </para>
	/// <para>
	/// Which literals qualify is decided here, when the grammar is built: every character
	/// of <c>"select"</c> continues a word, so it gets the check; <c>"("</c> does not, and
	/// asking whether a word character follows a bracket would refuse <c>(a)</c>.
	/// </para>
	/// <para>
	/// Before the trivia insertion, which is what §4.6 says and what makes it mean
	/// anything: `"select" &amp; ?!wordboundary` asks whether a letter follows the
	/// keyword, while the other order would ask whether one follows the whitespace after
	/// it.
	/// </para>
	/// </remarks>
	Node Bounded(string value, GrammarNamespace ns, bool ignoreCase)
	{
		var literal = new Node.Literal(value) { IgnoreCase = ignoreCase };

		if (value.Length == 0 || BoundaryFor(ns) is not { } boundary)
			return literal;

		var element = BoundaryElement(boundary);
		if (element is null || BoundaryCharacters(element) is not { Anything: false } characters)
			return literal;

		foreach (var character in value)
			if (!Continues(characters.Ranges, character))
				return literal;

		// Both edges, not one. The lookahead alone kept `"as"` from starting a longer
		// word but not from ending one: backtracking could hand an identifier's tail
		// back and match the keyword mid-word, reading `Xas` as `X as` — which no
		// author means and no lexer would do. The lookbehind completes the symmetry:
		// a word lexeme is delimited by the boundary on both sides.
		return new Node.Sequence([new Node.Behind(element), literal, new Node.Lookahead(false, boundary)]);
	}

	// Analysis of element values, not a node annotation to transfer on rebuild.
	Dictionary<Node.Element, FirstSets.First>? _boundaryCharacters;

	FirstSets.First BoundaryCharacters(Node.Element element)
	{
		// Lowering replaces elements instead of mutating their ranges. Key the resolved
		// element, not its rule: a rebound or replaced body must get a fresh answer.
		var cache = _boundaryCharacters ??= new(NodeIdentity.Instance);
		if (!cache.TryGetValue(element, out var characters))
			cache[element] = characters = FirstSets.OfElement(element);
		return characters;
	}

	/// <summary>
	/// The boundary's own element, where the rule is one — which is the same shape
	/// <see cref="Continues"/> already requires to decide anything at all.
	/// </summary>
	Node.Element? BoundaryElement(Node boundary)
	{
		return ElementOf(boundary);
	}

	/// <summary>Whether this character is one the boundary rule says continues a word.</summary>
	/// <remarks>
	/// Read out of the lowered rule rather than asked of it at run time: the class is an
	/// element set, which is exactly a set of characters, so membership is a question this
	/// side can answer while it still has the grammar in hand.
	/// </remarks>
	static bool Continues(IReadOnlyList<CharRange> ranges, char character)
	{
		// FIRST ranges are sorted and disjoint. Membership needs neither a singleton
		// FIRST set nor another normalization of the boundary's Unicode ranges.
		var low = 0;
		var high = ranges.Count - 1;
		while (low <= high)
		{
			var middle = low + (high - low) / 2;
			var range = ranges[middle];
			if (character < range.From) high = middle - 1;
			else if (character > range.To) low = middle + 1;
			else return true;
		}
		return false;
	}

	/// <summary>
	/// The element a node comes down to, through any chain of plain references.
	/// </summary>
	/// <remarks>
	/// `wordboundary = WordOrDigit` with `WordOrDigit = [\p{L} | '_']` names the element
	/// through a rule, and requiring the element to stand directly in the boundary's own
	/// body made §4.6 silently inert for exactly the grammar shape §4.6's own example
	/// recommends. Found when the symmetric weave did not fire; the asymmetric one had
	/// not been firing either, and nothing said so.
	/// </remarks>
	Node.Element? ElementOf(Node node, HashSet<RuleSymbol>? seen = null)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => ElementOf(node, seen));

		return node switch
		{
			Node.Element element => element,
			Node.Call(var rule, _) when (seen ??= []).Add(rule)
				=> ElementOf(BodyOf(rule), seen),
			_ => null,
		};
	}

	/// <summary>The `wordboundary` this namespace sees, or null while it matches nothing.</summary>
	/// <summary>Every namespace's own <c>word</c>, made the first time one is called.</summary>
	readonly Dictionary<GrammarNamespace, RuleSymbol> _words = [];

	/// <summary>
	/// The <c>word</c> this namespace means (§4.6).
	/// </summary>
	/// <remarks>
	/// The one built-in whose body is a property of where it was written. The others say
	/// the same thing everywhere — <c>eof</c> is the end of the input wherever it is asked
	/// — but a word is a run of whatever <c>wordboundary</c> says continues one, and that
	/// is declared per namespace. The built-in rule's own symbol stands outside every
	/// namespace that could declare a boundary, so a call to it would find none; this
	/// gives each namespace a rule of its own instead, made once and reused.
	/// </remarks>
	RuleSymbol WordFor(GrammarNamespace ns, Expr at)
	{
		// A grammar that never said what continues a word has no words in it, and the rule
		// would lower to nothing and match everywhere. Said at each call site rather than
		// once at the rule, because the fix is at the call site: either the boundary is
		// missing or `word` is not what was meant.
		if (BoundaryFor(ns) is null)
			Report(
				WordWithoutBoundary,
				"'word' is a run of whatever 'wordboundary' says continues a word " +
				"(docs/syntax.md §4.6), and this grammar declares none.",
				at.At);

		if (!_words.TryGetValue(ns, out var word))
			_words[ns] = word = new RuleSymbol("word", ns, Declaration: null);

		return word;
	}

	Node? BoundaryFor(GrammarNamespace ns)
	{
		// Outward and not up: a spliced grammar's boundary is its own, declared or not,
		// and never the one the grammar around it declared for its own words.
		for (var at = ns; at is not null; at = at.Outward)
		{
			if (at.Rules.TryGetValue("wordboundary", out var rule) && !rule.IsBuiltIn)
				return MatchesNothing(rule, []) ? null : CallTo(rule, []);

			// A lexical namespace shields what stands outside it. Its literals are the
			// parts of one lexeme, not lexemes standing next to each other, and a word
			// boundary inherited across `trivia = none` guarded the 'u' of '￿'
			// against the hex digit that always follows it. A namespace that declares
			// its own boundary beside its empty trivia keeps it — that is the scannerless
			// keyword grammar, and the check above has already answered for it.
			if (_model.Trivia.TryGetValue(at, out var declared) && MatchesNothing(declared, []))
				return null;
		}

		return null;
	}

	/// <summary>
	/// The `trivia` this namespace sees, or null when it matches nothing — in which case the
	/// insertions are not emitted at all rather than emitted and skipped (§4.5).
	/// </summary>
	Node? TriviaFor(GrammarNamespace ns)
	{
		return _model.Trivia.TryGetValue(ns, out var trivia) && !MatchesNothing(trivia, [])
			? CallTo(trivia, [])
			: null;
	}

	/// <summary>
	/// Whether a rule can only ever match the empty sequence. Stronger than nullable,
	/// which merely allows it — and it is the stronger property that lets an insertion
	/// be dropped rather than kept and skipped at run time.
	/// </summary>
	/// <remarks>
	/// Through <see cref="BodyOf"/>, not <see cref="_bodies"/>: the question is asked while
	/// lowering, in whatever order the rules come, and a rule not lowered yet is not a rule
	/// that matches something. A specialization made from a global rule's call into a
	/// lexical namespace used to get that namespace's empty <c>trivia</c> woven through it,
	/// because the namespace's own rules were still to come — seams that read nothing and
	/// broke the shape of everything the lexer recognizes by shape.
	/// </remarks>
	bool MatchesNothing(RuleSymbol rule, HashSet<RuleSymbol> seen)
	{
		return rule.IsBuiltIn
			? rule.Name is "none" or "trivia" or "eof" or "wordboundary"
			: seen.Add(rule) && MatchesNothing(BodyOf(rule), seen);
	}

	bool MatchesNothing(Node node, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => MatchesNothing(node, seen));

		return node switch
		{
			Node.Empty => true,
			Node.Literal(var t) => t.Length == 0,
			Node.Atomic(var body) => MatchesNothing(body, seen),
			Node.Repeat(var body, _, var max) => max == 0 || MatchesNothing(body, seen),
			Node.Sequence(var nodes) => nodes.All(child => MatchesNothing(child, seen)),
			Node.Choice(var nodes) { Selection: null } => nodes.All(child => MatchesNothing(child, seen)),
			Node.Capture(_, var body) => MatchesNothing(body, seen),
			Node.Construct(var body, _) => MatchesNothing(body, seen),
			Node.Call(var rule, _) => MatchesNothing(rule, seen),
			_ => false,
		};
	}

	/// <summary>`'a' &amp; 'b'` is `"ab"`: a sequence of literals already means their
	/// concatenation.</summary>
	/// <summary>
	/// Adjacent literals as one, but for a literal a `with` is written on, which has to stay the
	/// node its site was recorded as: `('x' with (B = D)) & '!'` keeps its two.
	/// </summary>
	static List<Node> MergeLiterals(List<Node> nodes, HashSet<Node> withRoots)
	{
		var merged = new List<Node>();

		foreach (var node in nodes)
		{
			if (node is Node.Literal(var text) { IgnoreCase: var ignoreCase } &&
				merged.Count > 0 &&
				merged[^1] is Node.Literal(var previous) { IgnoreCase: var previousIgnoreCase } &&
				ignoreCase == previousIgnoreCase &&
				!withRoots.Contains(node) && !withRoots.Contains(merged[^1]))
			{
				merged[^1] = new Node.Literal(previous + text) { IgnoreCase = ignoreCase };
				continue;
			}

			merged.Add(node);
		}

		return merged;
	}

	/// <remarks>
	/// A sequence that is the operand of a <c>with</c> is kept whole: the <c>with</c> finds its
	/// operand by that node, and spread into the sequence around it there was nothing left to
	/// find, so <c>(A &amp; B) with (A = C) &amp; D</c> read <c>A</c>. The splice flattens it once
	/// the <c>with</c> is applied.
	/// </remarks>
	static Node Flatten(List<Node> nodes, HashSet<Node> kept)
	{
		var flat = new List<Node>();

		foreach (var node in nodes)
		{
			if (node is Node.Sequence(var nested) && !kept.Contains(node))
				flat.AddRange(nested);
			else
				flat.Add(node);
		}

		return flat.Count == 1 ? flat[0] : new Node.Sequence(flat);
	}

	/// <summary>Every <c>with</c> operand's lowered root (<see cref="Flatten"/>).</summary>
	readonly HashSet<Node> _withRoots = new(NodeIdentity.Instance);

	Node LowerChoice(IReadOnlyList<Expr> alternatives, GrammarNamespace ns)
	{
		var nodes = alternatives.Select(a => Lower(a, ns)).ToList();

		var merged = MergeAdjacentElements(nodes);

		// A choice of one is that one: merging alternatives into a set routinely leaves
		// a single node behind, and keeping a wrapper around it would show up in every
		// dump and in every generated switch.
		return merged.Count == 1 ? merged[0] : new Node.Choice(merged);
	}

	/// <summary>
	/// Merges a run of adjacent single-item alternatives into one set. Only a run:
	/// merging across a multi-item alternative would move something past it, and that
	/// is the mistake Roc's macro made.
	/// </summary>
	static IReadOnlyList<Node> MergeAdjacentElements(List<Node> nodes)
	{
		var merged = new List<Node>();
		var run    = new List<Node>();

		void FlushRun()
		{
			if (run.Count == 0)
				return;

			merged.Add(run.Count == 1 ? run[0] : Combine(run));
			run.Clear();
		}

		foreach (var node in nodes)
		{
			if (IsSingleItem(node))
				run.Add(node);
			else
			{
				FlushRun();
				merged.Add(node);
			}
		}

		FlushRun();

		return merged;
	}

	static bool IsSingleItem(Node node)
	{
		return node switch
		{
			Node.Literal(var text) { IgnoreCase: false } => text.Length == 1,
			Node.Element(var negated, _, _, _) => !negated,
			_ => false,
		};
	}

	static Node.Element Combine(List<Node> run)
	{
		var ranges     = new List<CharRange>();
		var categories = new List<string>();
		var references = new List<Symbol>();

		foreach (var node in run)
		{
			switch (node)
			{
				case Node.Literal(var text):
					ranges.Add(new CharRange(text[0], text[0]));
					break;

				case Node.Element(_, var elementRanges, var elementCategories, var elementReferences):
					ranges.AddRange(elementRanges);
					categories.AddRange(elementCategories);
					references.AddRange(elementReferences);
					break;
			}
		}

		return new Node.Element(false, Coalesce(ranges), categories, references);
	}
}
