using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

sealed partial class Machine
{
	/// <summary>Each rule asked of, and whether it reads one lexeme (<see cref="ReadsOneLexeme"/>).</summary>
	readonly Dictionary<RuleSymbol, bool> _lexemes = [];

	/// <summary>
	/// Whether a refusal says a call of this rule, where it read nothing, as one thing — by the rule's name, or as
	/// <see cref="LexemeSaid"/> says — and not by what its parts wanted: a rule that reads one lexeme
	/// (docs/syntax.md §7.5, "What a refusal names").
	/// </summary>
	/// <remarks>
	/// <para>
	/// A lexeme is read with no seam inside it, so a rule reads one only where no seam is woven into
	/// anything it reads — neither its own body nor any rule it reaches. It reaches no rule that
	/// reaches itself, itself included; it cannot match nothing; it is called with no arguments (a
	/// specialization, called once its arguments are written into a copy of it, is named as the rule
	/// it was made from); and it is not a rule <c>trivia</c> is made of, nor reaches one, nor
	/// <c>wordboundary</c>: the seam says nothing of its own, and the boundary is a look. Whether it builds a value does not matter: <c>Name</c>,
	/// <c>Identifier</c> and <c>Digits</c> read one lexeme whether or not they are typed.
	/// </para>
	/// <para>
	/// And it is one of two things. A rule a rule with a seam woven into its body calls: what stands
	/// between two seams. Or a rule spelled out of characters alone (<see cref="Spelled"/>) — literals,
	/// classes, <c>any</c> and rules that read one character, however repeated, grouped or chosen
	/// between — which is how a grammar that weaves no seam anywhere still writes its tokens:
	/// <c>Atext</c>, <c>Digit</c>, <c>Eol</c>. A rule made of other rules, such a grammar's
	/// <c>Header</c> or <c>Section</c>, is said by what can begin it; so is a rule made of lexemes
	/// inside a lexeme, which is a part of it and not one of its own.
	/// </para>
	/// <para>
	/// The question is the grammar's and not the reading's: every way of reading a grammar asks it of
	/// the same rules, so that a refusal says the same thing however the parser was written. A settled
	/// copy is asked as the rule it was made from, where that rule is still read: the calls of a rule are
	/// shared out between the rule and its copy by what follows each, so that a rule called between two
	/// seams may have all those calls go to the copy and keep only calls from inside other lexemes, and
	/// asked apart, the copy read one lexeme and the rule did not. A choice that calls the one in the
	/// rule's body and the other in its copy's then said two things at one place.
	/// </para>
	/// </remarks>
	internal bool ReadsOneLexeme(RuleSymbol rule)
	{
		if (_graph.Counted(rule) is var original && _graph.Bodies.ContainsKey(original))
			rule = original;

		if (_lexemes.TryGetValue(rule, out var known))
			return known;

		var reads = !rule.IsBuiltIn &&
			!SeamReached.Contains(rule) &&
			rule.Name != "wordboundary" &&
			_graph.Bodies.TryGetValue(rule, out var body) &&
			!FirstSets.Nullable(body, _graph) &&
			Unseamed(rule) &&
			(CalledAcrossSeams.Contains(rule) || Spelled(body));

		_lexemes[rule] = reads;

		return reads;
	}

	/// <summary>
	/// What a call of a rule that <see cref="ReadsOneLexeme"/> says where it read nothing (docs/syntax.md §7.5): the
	/// rule's name; its literals, where it is a few of them (<see cref="SaysItsLiterals"/>); and under a label that
	/// is the rule's own name (<c>price: Price</c>), what the rule begins with (<see cref="Leading"/>).
	/// </summary>
	internal IReadOnlyList<string> LexemeSaid(Node call, RuleSymbol rule)
	{
		// Under the record's own label what the rule begins with, as few as a rule of literals is said by; a rule
		// of more literals than that is named there too.
		if (IsLabelled(call) && !ManyLiterals(rule) && Leading(rule) is { Count: <= LiteralsSaid } leading)
			return leading;

		if (SaysItsLiterals(rule))
		{
			var literals = new List<string>();

			foreach (var alternative in WrittenAlternatives(rule.Declaration!.Body))
				if (Unwrapped(alternative) is Parsing.Expr.Literal(_, var text) { IgnoreCase: var ignoring })
					Lead(new Node.Literal(text) { IgnoreCase = ignoring }, literals, []);

			return literals;
		}

		return [Named(rule)];
	}

	/// <summary>
	/// What a rule's body begins with, said as a call not begun says it (<see cref="Lead"/>); null where it is being
	/// said already, or where the parser reads tokens, whose bodies are of kinds and not of what was written.
	/// </summary>
	IReadOnlyList<string>? Leading(RuleSymbol rule)
	{
		if (OverKinds || !_graph.Bodies.TryGetValue(rule, out var body) || !_leading.Add(rule))
			return null;

		try
		{
			return Displays(body, leading: true);
		}
		finally
		{
			_leading.Remove(rule);
		}
	}

	/// <summary>
	/// Whether a call is a field of a record under a label that is its rule's own name, but for case
	/// (<c>price: Price</c>): a message about the field says the field's name already, and
	/// <c>Price: Expected Price</c> tells nobody what to write there. The call is said by what its rule begins with
	/// instead, <c>Price: Expected Digit</c>.
	/// </summary>
	/// <remarks>
	/// A record is what a recovering repetition reads as its element, where the failure it hands the host carries
	/// the message (<c>parserMessage</c>): there the host knows the line and the place, and puts the field's name
	/// before what was expected. A rule read only there or inside another record is one too (a wrapper,
	/// <c>Line = l: Inner</c>); a rule a publication reads from the top, or another rule calls elsewhere, is not.
	/// Past <see cref="LiteralsSaid"/> items the rule is named, as a rule of literals is. Anywhere else a message stands alone, no field is named beside it, and the rule is
	/// said by its name as any lexeme is (<c>digits: Digits</c> in an expression is <c>Expected Digits</c>).
	/// </remarks>
	bool IsLabelled(Node call)
	{
		_labelled ??= LabelledCalls();

		return _labelled.Contains(_graph.Original(call));
	}

	HashSet<Node>? _labelled;

	/// <summary>The calls of <see cref="IsLabelled"/>, by identity, as the records' bodies hold them.</summary>
	HashSet<Node> LabelledCalls()
	{
		var labelled = NodeWalk.ByIdentity([]);
		var elements = NodeWalk.ByIdentity([]);

		// The calls a recovering repetition reads as its element, where its failure hands the host the message.
		foreach (var recovered in _graph.Recoveries)
			if (recovered.Value.Factory is { } factory && CSharpEmitter.Uses(_graph, factory, "parserMessage"))
				foreach (var node in NodeWalk.Descendants(recovered.Key is Node.Repeat(var element, _, _) ? element : recovered.Key))
					if (node is Node.Call)
						elements.Add(node);

		// Where each rule is called from: the call, and the rule whose body holds it.
		var sites = new Dictionary<RuleSymbol, List<(Node Call, RuleSymbol In)>>();

		foreach (var body in _graph.Bodies)
			foreach (var node in NodeWalk.Reading(body.Value, _graph))
				if (node is Node.Call(var called, _))
				{
					if (!sites.TryGetValue(called, out var list))
						sites[called] = list = [];

					list.Add((node, body.Key));
				}

		// A record is a rule read only as a record's part: every call of it an element of such a repetition, or made
		// inside another record — a wrapper (`Line = l: Inner`) passes it on — and none a publication reads from the
		// top, where no host names a field. Worked out until nothing more is one.
		var records = new HashSet<RuleSymbol>();

		for (var grown = true; grown;)
		{
			grown = false;

			foreach (var site in sites)
				if (!records.Contains(site.Key) &&
					!ReadFromTheTop(site.Key) &&
					site.Value.All(one => elements.Contains(one.Call) || records.Contains(one.In)))
				{
					records.Add(site.Key);
					grown = true;
				}
		}

		foreach (var record in records)
			if (_graph.Bodies.TryGetValue(record, out var body))
				foreach (var node in NodeWalk.Descendants(body))
					if (node is Node.Capture(var label, Node.Call(var rule, { Count: 0 }) call) &&
						string.Equals(label, Named(rule), StringComparison.OrdinalIgnoreCase))
						labelled.Add(call);

		return labelled;
	}

	/// <summary>The most literals a rule made of nothing else is said by; one with more is named.</summary>
	const int LiteralsSaid = 5;

	/// <summary>
	/// Whether a rule is said by its literals rather than by its name: every alternative it is written with is one
	/// literal, a string or a character, and they are at most <see cref="LiteralsSaid"/> (docs/syntax.md §7.5).
	/// </summary>
	/// <remarks>
	/// <c>Scheme = "https" | "http" | "ftp"</c> is said <c>"https", "http" or "ftp"</c>: the words are what was
	/// wanted, and no shorter. A longer list (a grammar's reserved words) is named, as a message that lists them
	/// all is no longer read; so is a rule with a class or a call among its alternatives, which is a lexeme like
	/// any other. Read off the declaration, as the author wrote it: a clone or a specialization is said as the
	/// rule it was made from, and what normalization makes of a choice of characters is not what was written.
	/// </remarks>
	bool SaysItsLiterals(RuleSymbol rule)
	{
		if (rule.Declaration is not { } declared)
			return false;

		var alternatives = WrittenAlternatives(declared.Body);

		return alternatives.Count <= LiteralsSaid && alternatives.All(static alternative => Unwrapped(alternative) is Parsing.Expr.Literal);
	}

	/// <summary>Whether every alternative a rule is written with is one literal, and there are more than <see cref="LiteralsSaid"/>.</summary>
	static bool ManyLiterals(RuleSymbol rule)
	{
		return rule.Declaration is { } declared && WrittenAlternatives(declared.Body) is { Count: > LiteralsSaid } alternatives &&
			alternatives.All(static alternative => Unwrapped(alternative) is Parsing.Expr.Literal);
	}

	/// <summary>The alternatives a rule's body is written with: the body alone where it is no choice.</summary>
	static IReadOnlyList<Parsing.Expr> WrittenAlternatives(Parsing.Expr body)
	{
		return Unwrapped(body) is Parsing.Expr.Choice(var written) ? written : [body];
	}

	/// <summary>An expression as written past a group, a construction after it and a sequence of one, which are the expression.</summary>
	static Parsing.Expr Unwrapped(Parsing.Expr expression)
	{
		while (true)
			switch (expression)
			{
				case Parsing.Expr.Group(var body):
					expression = body;
					break;

				case Parsing.Expr.Construct(var pattern, _):
					expression = pattern;
					break;

				case Parsing.Expr.Sequence { Operands: [var only] }:
					expression = only;
					break;

				default:
					return expression;
			}
	}

	/// <summary>
	/// Whether a scan of a rule can be refused only where the rule began, and reads nothing past where it ends: one
	/// character, a choice of them, or a repetition of one (or of a turn of one character a look keeps out) that needs
	/// at most one turn, or a look, which reads nothing. Such a scan's refusal is a call of the rule refused having read
	/// nothing, said as any is. Any other rule is read by the machine: once it has read something, a refusal of it says
	/// what it wanted further in (docs/syntax.md §7.5), which a scan, telling only how far it read, cannot.
	/// </summary>
	bool ScanSaysAll(RuleSymbol rule)
	{
		return _graph.Bodies.TryGetValue(rule, out var body) && Says(Unheld(body));

		bool Says(Node node)
		{
			return node switch
			{
				Node.Choice(var alternatives) { Selection: null } => alternatives.All(one => One(Unheld(one))),
				Node.Repeat(var turn, var min, _) when min <= 1 => One(Unheld(turn)) || AnythingBut(Unheld(turn)) is not null,
				// A look reads nothing: whatever refuses it refuses where the rule began.
				Node.Lookahead                  => true,
				_ => One(node),
			};
		}

		bool One(Node node)
		{
			// Follows calls (OneCharacterRule), so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => One(node));

			return node switch
			{
				Node.Element                    => true,
				Node.Literal({ Length: 1 })     => true,
				Node.Call(var called, { Count: 0 }) => IsAny(node) || called.IsBuiltIn && called.Name == "any" || OneCharacterRule(called, []),
				Node.Choice(var alternatives) { Selection: null } => alternatives.All(one => One(Unheld(one))),
				_                               => false,
			};
		}
	}

	/// <summary>
	/// A node past what holds it and reads nothing of its own — braces, a capture, a mark, a construction, a sequence
	/// of one — as a scan's refusal sees it (<see cref="ScanSaysAll"/>).
	/// </summary>
	static Node Unheld(Node node)
	{
		while (true)
			switch (node)
			{
				case Node.Atomic(var inside):     node = inside; break;
				case Node.Capture(_, var inside): node = inside; break;
				case Node.Marked(var inside, _):  node = inside; break;
				case Node.Construct(var inside, _): node = inside; break;
				case Node.Sequence([var only]):   node = only; break;
				default:                          return node;
			}
	}

	/// <summary>
	/// The rules a rule with a seam woven into its body calls with no arguments; a call of a settled copy counts
	/// for the rule it was made from as well (<see cref="ReadsOneLexeme"/>).
	/// </summary>
	HashSet<RuleSymbol> CalledAcrossSeams => _calledAcrossSeams ??= AcrossSeams();

	HashSet<RuleSymbol>? _calledAcrossSeams;

	HashSet<RuleSymbol> AcrossSeams()
	{
		var called = new HashSet<RuleSymbol>();

		foreach (var body in _graph.Bodies.Values)
		{
			var seamed = false;
			var calls  = new List<RuleSymbol>();

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (Seam(node))
					seamed = true;
				else if (node is Node.Call(var rule, { Count: 0 }))
				{
					calls.Add(rule);
					calls.Add(_graph.Counted(rule));
				}
			}

			if (seamed)
				called.UnionWith(calls);
		}

		return called;
	}

	/// <summary>
	/// Whether a body is spelled out of characters alone: literals, classes, the built-ins (<c>any</c>,
	/// <c>eol</c>) and calls of rules that read one character, under sequences, choices, repetitions, groups, braces, captures
	/// and looks — no other rule, condition, recognizer of the host or text read again. A guard reads nothing, and a body
	/// with one is spelled as the body without it is, so that the code a turn asks does not change what the rule is
	/// called; but not one that says its own words, which are the whole answer where it said no.
	/// </summary>
	bool Spelled(Node body)
	{
		foreach (var node in NodeWalk.Descendants(body))
			switch (node)
			{
				case Node.Literal or Node.Element or Node.Empty or Node.Glue or Node.Behind:
				case Node.Sequence or Node.Choice { Selection: null } or Node.Repeat or Node.Atomic:
				case Node.Capture or Node.Construct or Node.Marked or Node.Lookahead:
					break;

				case Node.Call(var called, { Count: 0 }) when called.IsBuiltIn || OneCharacterRule(called, []):
					break;

				case Node.Guard { OnFail: null }:
					break;

				default:
					return false;
			}

		return true;
	}

	/// <summary>Each rule asked of, and whether it reads one character (<see cref="OneCharacterRule"/>).</summary>
	readonly Dictionary<RuleSymbol, bool> _oneCharacter = [];

	/// <summary>Whether a rule reads exactly one character: a class, a literal of one, <c>any</c>, or a choice of such.</summary>
	/// <remarks>
	/// Each rule is asked once and the answer kept, so that a chain of calls is followed once and not again from every
	/// rule in it. A rule that reaches itself reads no one character, and neither does any rule of the cycle, whichever
	/// of them was asked first.
	/// </remarks>
	bool OneCharacterRule(RuleSymbol rule, HashSet<RuleSymbol> seen)
	{
		if (_oneCharacter.TryGetValue(rule, out var known))
			return known;

		var reads = seen.Add(rule) && _graph.Bodies.TryGetValue(rule, out var body) && One(body);

		_oneCharacter[rule] = reads;

		return reads;

		bool One(Node node)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => One(node));

			return node switch
			{
				Node.Element                                    => true,
				Node.Literal({ Length: 1 })                     => true,
				Node.Sequence([var only])                       => One(only),
				Node.Atomic(var inside)                         => One(inside),
				Node.Choice(var alternatives) { Selection: null } => alternatives.All(One),
				Node.Call(var called, { Count: 0 })             => IsAny(node) || OneCharacterRule(called, seen),
				_                                               => false,
			};
		}
	}

	/// <summary>Each rule asked of, and whether it <see cref="SpeaksWithin"/>.</summary>
	readonly Dictionary<RuleSymbol, bool> _speaksWithin = [];

	/// <summary>
	/// Whether a rule, or a rule it reaches, says its own refusal (§4's <c>on fail</c>): whether a call of it can
	/// record a rule's own words, which a name said over what it recorded must not take the place of.
	/// </summary>
	/// <remarks>
	/// Asked of a rule that reads one lexeme, at each call of it the reader names: where it cannot, the reader does
	/// not look through what the call recorded for words at all. That was the length of the sets the call recorded,
	/// once for each refusal named, and a call of an identifier over tokens records every word it may be.
	/// A rule that reaches itself is taken to speak. Walked as <see cref="Unseamed"/> is, callees first and each
	/// rule once.
	/// </remarks>
	internal bool SpeaksWithin(RuleSymbol rule)
	{
		if (_speaksWithin.TryGetValue(rule, out var known))
			return known;

		var pending = new Stack<(RuleSymbol Rule, bool Asked)>();

		pending.Push((rule, false));

		while (pending.Count > 0)
		{
			var (one, asked) = pending.Pop();

			if (_speaksWithin.ContainsKey(one))
				continue;

			if (SaysOf(one) is not null || _graph.Recursive.Contains(one))
			{
				_speaksWithin[one] = true;

				continue;
			}

			if (!_graph.Bodies.TryGetValue(one, out var body))
			{
				_speaksWithin[one] = false;

				continue;
			}

			if (!asked)
			{
				pending.Push((one, true));

				foreach (var node in NodeWalk.Reading(body, _graph))
					if (node is Node.Call(var called, _) && !called.IsBuiltIn && !called.Equals(one) && !_speaksWithin.ContainsKey(called))
						pending.Push((called, false));

				continue;
			}

			var speaks = false;

			foreach (var node in NodeWalk.Reading(body, _graph))
				if (node is Node.Call(var called, _) && !called.IsBuiltIn && (called.Equals(one) || _speaksWithin[called]))
				{
					speaks = true;

					break;
				}

			_speaksWithin[one] = speaks;
		}

		return _speaksWithin[rule];
	}

	/// <summary>Each rule asked of, and whether it is <see cref="Unseamed"/>.</summary>
	readonly Dictionary<RuleSymbol, bool> _unseamed = [];

	/// <summary>Whether no seam is woven into what a rule reads, and no rule it reaches reaches itself.</summary>
	/// <remarks>
	/// Asked of a rule once its callees have been asked, each rule once: a rule that reaches itself, itself included and
	/// through what a recovery synchronizes on too, is the graph's (<see cref="RecognitionGraph.Recursive"/>, worked
	/// out once for the grammar, as <see cref="NodeWalk.Reading(Node, RecognitionGraph)"/> reads), so what is left below a rule is
	/// a graph without cycles, walked here without recursion. Walking from every rule to all it reaches, and from
	/// each of those to ask whether it reaches itself, was the cube of a chain of calls: a chain of ten thousand
	/// rules did not compile in hours.
	/// </remarks>
	bool Unseamed(RuleSymbol rule)
	{
		if (_unseamed.TryGetValue(rule, out var known))
			return known;

		// A rule that reaches itself, through a synchronization too, is none.
		if (_graph.Recursive.Contains(rule))
			return _unseamed[rule] = false;

		var pending = new Stack<(RuleSymbol Rule, bool Asked)>();

		pending.Push((rule, false));

		while (pending.Count > 0)
		{
			var (one, asked) = pending.Pop();

			if (_unseamed.ContainsKey(one))
				continue;

			if (!_graph.Bodies.TryGetValue(one, out var body))
			{
				_unseamed[one] = true;

				continue;
			}

			// Its callees first, where they can be asked at all; then the rule, from its own body and their answers.
			if (!asked)
			{
				pending.Push((one, true));

				foreach (var node in NodeWalk.Reading(body, _graph))
					if (node is Node.Call(var called, { Count: 0 }) && !called.IsBuiltIn && !called.Equals(one) &&
						!_graph.Recursive.Contains(called) && !_unseamed.ContainsKey(called))
						pending.Push((called, false));

				continue;
			}

			_unseamed[one] = Own(one, body);
		}

		return _unseamed[rule];

		bool Own(RuleSymbol one, Node body)
		{
			foreach (var node in NodeWalk.Reading(body, _graph))
			{
				if (Seam(node))
					return false;

				// What the trivia reads is read where it is, and refuses only where the input ran out.
				if (node is Node.Call(var reached, _) && SeamReached.Contains(reached))
					return false;

				if (node is not Node.Call(var called, var arguments) || called.IsBuiltIn)
					continue;

				// Arguments are read where the rule is called, and what they read is not known here.
				if (arguments.Count > 0 || called.Equals(one) || _graph.Recursive.Contains(called) || !_unseamed[called])
					return false;
			}

			return true;
		}
	}
}
