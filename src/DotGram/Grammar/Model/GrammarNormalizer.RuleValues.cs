using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>Where the value of a rule comes from (§4.1).</summary>
enum ValueSource
{
	/// <summary>The rule says it with <c>=&gt;</c>; one that says it on some alternatives only is told by <c>CheckConstruction</c>.</summary>
	Explicit,

	/// <summary>A string some of whose pieces are not their own text: the pieces the route read, joined.</summary>
	Joined,

	/// <summary>A string whose every piece is its own text, the text it matched; or a span, the bounds of what it matched.</summary>
	Extent,

	/// <summary>An array: the values of the calls of its element type, in order.</summary>
	Collected,

	/// <summary>Another type: on every route of every alternative, the one call of that type.</summary>
	Operand,

	/// <summary>The same, where an alternative without such a call is built from the names the rule writes (§7.3).</summary>
	Constructed,

	/// <summary>What the host recognizer the whole rule is hands back (§7.1).</summary>
	External,

	/// <summary>Nothing says the value, and the rule is told why.</summary>
	Refused,
}

/// <summary>
/// The value of one rule, decided once from what the rule writes and the types of what it calls, and acted on by the passes
/// that realise it.
/// </summary>
/// <param name="Source">Where the value comes from.</param>
/// <param name="Type">The type the rule has, declared or taken from the rule it names.</param>
/// <param name="Refusal">What the rule is told, for <see cref="ValueSource.Refused"/>.</param>
/// <param name="Fill">The construction the names fill, for <see cref="ValueSource.Constructed"/>.</param>
/// <param name="Ways">
/// For <see cref="ValueSource.Operand"/> and <see cref="ValueSource.Constructed"/>, per alternative as the rule offers them
/// (a left-recursive rule's seeds, then its steps): whether it hands on the one call of its type, and for a step, the value so far.
/// </param>
/// <param name="Absent">
/// For the same two, per alternative, whether it yields no value: in a rule whose type may be absent (<c>: @T?</c>), an
/// alternative that reads no call of the type and names nothing is null. Null where no alternative is.
/// </param>
sealed record RuleValue(
	ValueSource Source, string Type, string? Refusal = null, Construction? Fill = null, IReadOnlyList<bool>? Ways = null,
	IReadOnlyList<bool>? Absent = null);

/// <summary>
/// One value function for every rule (§4.1): a string is its pieces joined, a span the bounds of what it matched, an array the
/// values of the calls of its element type, any other type the one call of its type on each route or the construction its
/// names fill.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DecideValues"/> only decides: it rewrites nothing and reports nothing, so that what a rule's value is cannot depend
/// on the order rules are rewritten in. What it decides is then realised in the grammar the machine already reads: a string that
/// is its own text is left the extent it is (the slice, as fast as ever), every other value becomes a construction on each
/// alternative, and the refusals are told.
/// </para>
/// <para>
/// One walk (<see cref="Walk"/>) goes through what a rule reads for every question asked of it here, for the decision and the
/// rewrite alike, so that the two cannot disagree about where a piece is.
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	/// <summary>
	/// Whether a published rule with no type and no names is a string, its pieces joined (§4.1), or, as before, the text
	/// it matched. One with a piece that has no text to join, or that binds a text, is the text it matched either way, and
	/// so is one whose every piece is its own text: the join of those is the text they matched. The gate reads the same
	/// setting.
	/// </summary>
	static readonly bool PublishedPlumbingJoins = true;

	/// <summary>The decision for every rule that has a type.</summary>
	readonly Dictionary<RuleSymbol, RuleValue> _ruleValues = [];

	/// <summary>What the walk does at a node: stop there, with what stands in its place and whether it is one of what is counted.</summary>
	readonly record struct WalkStep(Node Node, bool Counts);

	/// <summary>
	/// The one walk over what a rule reads: through sequences, choices, repetitions, groups, marks, bindings and names; not into
	/// a lookahead, a guard, a construction or what never runs (<c>X{0}</c>).
	/// </summary>
	/// <remarks>
	/// <paramref name="visit"/> is asked of each node first: null goes into it, a step stops there. Gives the fewest and the most
	/// counted nodes one route through the node reads, two standing for more than one, and the node with each step's replacement
	/// in place (the same node where nothing changed). <paramref name="written"/> goes into what never runs too, which reads
	/// nothing and is visited for what it writes: a name, or a call.
	/// </remarks>
	(int Least, int Most) Walk(Node node, Func<Node, WalkStep?> visit, out Node result, bool written = false)
	{
		if (DeepStack.Low)
		{
			Node deep = node;
			var  ways = DeepStack.Run(() => Walk(node, visit, out deep, written));

			result = deep;

			return ways;
		}

		result = node;

		if (visit(node) is { } step)
		{
			result = step.Node;

			return step.Counts ? (1, 1) : (0, 0);
		}

		switch (node)
		{
			case Node.Sequence(var parts):
			{
				var least = 0;
				var most  = 0;
				var built = new List<Node>(parts.Count);

				foreach (var part in parts)
				{
					var (one, many) = Walk(part, visit, out var inner, written);

					least += one;
					most  += many;

					built.Add(inner);
				}

				result = Same(built, parts) ? node : new Node.Sequence(built);

				return (Math.Min(least, 2), Math.Min(most, 2));
			}

			case Node.Choice(var alternatives):
			{
				var least = 2;
				var most  = 0;
				var built = new List<Node>(alternatives.Count);

				foreach (var alternative in alternatives)
				{
					var (one, many) = Walk(alternative, visit, out var inner, written);

					least = Math.Min(least, one);
					most  = Math.Max(most, many);

					built.Add(inner);
				}

				result = Same(built, alternatives) ? node : ((Node.Choice)node).Rebuild(built);

				return (alternatives.Count == 0 ? 0 : least, most);
			}

			// What never runs is written all the same: it is counted as if it ran once, so that a name in it fills a
			// construction as it is written.
			case Node.Repeat(var body, _, 0) when written:
				return Walk(body, visit, out _, written);

			case Node.Counted(var body, _, CountBound.Items(0)) when written:
				return Walk(body, visit, out _, written);

			case Node.Repeat(_, _, 0):
			case Node.Counted(_, _, CountBound.Items(0)):
				return (0, 0);

			case Node.Repeat(var body, var min, var max):
			{
				var ways = Passes(Walk(body, visit, out var inner, written), min > 0, max);

				result = ReferenceEquals(inner, body) ? node : Repeated(node, new Node.Repeat(inner, min, max));

				return ways;
			}

			case Node.Counted(var body, var min, var max):
			{
				var ways = Passes(Walk(body, visit, out var inner, written), min is CountBound.Items(> 0), max is CountBound.Items(var most) ? most : null);

				result = ReferenceEquals(inner, body) ? node : Placed(node, new Node.Counted(inner, min, max));

				return ways;
			}

			case Node.Atomic(var body):
			{
				var ways = Walk(body, visit, out var inner, written);

				result = ReferenceEquals(inner, body) ? node : new Node.Atomic(inner);

				return ways;
			}

			// Read as its opener and then its body, once on every route through it; the role pattern is read at
			// later line breaks and gives the rule nothing.
			case Node.Block block:
			{
				var (openerLeast, openerMost) = Walk(block.Opener, visit, out var opener, written);
				var (bodyLeast, bodyMost)     = Walk(block.Body, visit, out var body, written);

				result = ReferenceEquals(opener, block.Opener) && ReferenceEquals(body, block.Body)
					? node
					: block with { Opener = opener, Body = body };

				return (Math.Min(openerLeast + bodyLeast, 2), Math.Min(openerMost + bodyMost, 2));
			}

			case Node.Marked(var body, var text):
			{
				var ways = Walk(body, visit, out var inner, written);

				result = ReferenceEquals(inner, body) ? node : new Node.Marked(inner, text);

				return ways;
			}

			case Node.Bind bind:
			{
				var ways = Walk(bind.Body, visit, out var inner, written);

				result = ReferenceEquals(inner, bind.Body) ? node : bind with { Body = inner };

				return ways;
			}

			case Node.Capture(var name, var body):
			{
				var ways = Walk(body, visit, out var inner, written);

				result = ReferenceEquals(inner, body) ? node : new Node.Capture(name, inner);

				return ways;
			}

			default:
				return (0, 0);
		}

		static bool Same(List<Node> built, IReadOnlyList<Node> parts)
		{
			for (var i = 0; i < parts.Count; i++)
				if (!ReferenceEquals(built[i], parts[i]))
					return false;

			return true;
		}

		// What a repetition makes of what its body reads: once when it runs at most once, and otherwise more than one however
		// few turns it takes.
		static (int Least, int Most) Passes((int Least, int Most) body, bool atLeastOnce, int? atMost)
		{
			return (atLeastOnce ? body.Least : 0, body.Most == 0 ? 0 : atMost == 1 ? body.Most : 2);
		}
	}

	/// <summary>The calls a node reads, as the walk finds them, in order; <paramref name="written"/>, those inside what never runs too.</summary>
	List<Node.Call> CallsIn(Node node, bool written = false)
	{
		var calls = new List<Node.Call>();

		Walk(node, part =>
		{
			if (part is Node.Call call)
			{
				calls.Add(call);

				return new WalkStep(part, false);
			}

			return part is Node.Lookahead or Node.Guard or Node.Condition or Node.Construct ? new WalkStep(part, false) : null;
		}, out _, written);

		return calls;
	}

	/// <summary>The type a rule has, declared, taken from another or generated for it; null for a rule that has none.</summary>
	string? ValueTypeOf(RuleSymbol rule)
	{
		return _types.TryGetValue(rule, out var type) ? type
			: _extents.TryGetValue(rule, out type) ? type
			: GeneratedNameOf(rule);
	}

	/// <summary>A rule with no type and no names: plumbing, which a string or an array reads as if it were written in place.</summary>
	bool ReadThrough(RuleSymbol rule)
	{
		return rule.Declaration is not null && ValueTypeOf(rule) is null;
	}

	/// <summary>
	/// Whether a type is certainly the string: by its keyword, or rooted in <c>global::</c>. <c>String</c> alone may be a type
	/// of the host's, which is built as any other type is.
	/// </summary>
	/// <remarks>A string that may be absent, <c>@string?</c>, is a string as well: the <c>?</c> adds only that it may be null.</remarks>
	bool IsText(string type)
	{
		return IsText(_language, AbsentOf(type) ?? type);
	}

	/// <summary>The same, of a type as a language spells it, wherever a type is asked whether it is the string.</summary>
	internal static bool IsText(ITargetLanguage language, string type)
	{
		return language.Classify(type, out var form) == KnownType.Text && form is TypeSpellingForm.Syntax or TypeSpellingForm.Global;
	}

	bool IsSpan(string type)
	{
		return _language.Classify(AbsentOf(type) ?? type, out _) == KnownType.SourceSpan;
	}

	/// <summary>What a call is to a string rule that reads it: nothing, its text, a value to join, or a piece that has none.</summary>
	enum Piece
	{
		/// <summary>Trivia: its text where it stands between two pieces, and nothing at either edge of the string.</summary>
		Nothing,

		/// <summary>Its own text: a rule that builds nothing, or a string rule that is its own text.</summary>
		Text,

		/// <summary>A string that need not be its text: one built with <c>=&gt;</c>, by a host, or joined.</summary>
		Built,

		/// <summary>A character.</summary>
		Char,

		/// <summary>An untyped rule, read through.</summary>
		Through,

		/// <summary>A value that is no text: a number, a span, a host or generated type.</summary>
		Other,
	}

	/// <summary>What a call is to a string rule that reads it, given which string rules are not their own text.</summary>
	Piece PieceOf(RuleSymbol owner, Node.Call call, HashSet<RuleSymbol> joined)
	{
		if (_trivia.TryGetValue(owner, out var seam) && IsSeam(call, seam))
			return Piece.Nothing;

		var called = call.Rule;

		// A pair is a string, read with the trivia after its last piece (JoinedPair).
		if (_paired.Contains(called))
			return Piece.Built;

		if (ValueTypeOf(called) is not { } type)
			return called.Declaration is null ? Piece.Text : Piece.Through;

		if (IsText(type))
			return called.Declaration is null || joined.Contains(called) ||
				_ruleValues.TryGetValue(called, out var value) && value.Source is ValueSource.Explicit or ValueSource.External or ValueSource.Joined
				? Piece.Built
				: Piece.Text;

		return _language.Classify(type, out _) == KnownType.Char ? Piece.Char : Piece.Other;
	}

	/// <summary>
	/// The string rules, and the untyped rules a string reads through, that are not their own text: a least fixpoint over their
	/// calls. A rule is its text unless it reads a built string, a character, or a rule that is not its text. A seam keeps it
	/// its text: trivia between two pieces gives the text it matched, which is the text between them.
	/// </summary>
	HashSet<RuleSymbol> NotOwnText(IReadOnlyList<RuleSymbol> candidates)
	{
		var joined = new HashSet<RuleSymbol>();

		for (var changed = true; changed;)
		{
			changed = false;

			foreach (var rule in candidates)
			{
				if (joined.Contains(rule))
					continue;

				foreach (var call in CallsIn(_bodies[rule]))
				{
					var piece = PieceOf(rule, call, joined);

					if (piece is Piece.Built or Piece.Char || piece == Piece.Through && joined.Contains(call.Rule))
					{
						joined.Add(rule);
						changed = true;

						break;
					}
				}
			}
		}

		return joined;
	}

	/// <summary>The first piece of a string rule, read through its untyped calls, that has no text to join; null where there is none.</summary>
	Node.Call? NonText(RuleSymbol rule, HashSet<RuleSymbol> joined, HashSet<RuleSymbol> seen)
	{
		// Follows the untyped rules a string reads through, a chain as long as the grammar makes it.
		if (DeepStack.Low)
			return DeepStack.Run(() => NonText(rule, joined, seen));

		if (!seen.Add(rule))
			return null;

		foreach (var call in CallsIn(_bodies[rule]))
			switch (PieceOf(rule, call, joined))
			{
				case Piece.Other:
					return call;

				case Piece.Through when NonText(call.Rule, joined, seen) is { } inner:
					return inner;
			}

		return null;
	}

	/// <summary>
	/// The value of every rule that has a type (§4.1), once every type is known and before any is realised.
	/// </summary>
	void DecideValues()
	{
		var strings = new List<RuleSymbol>();

		foreach (var rule in _rules)
		{
			if (rule.Declaration is null || !_types.TryGetValue(rule, out var type) || !_bodies.ContainsKey(rule))
				continue;

			// A '=>' anywhere is the author's: on every alternative, behind a switch, or on some only, which CheckConstruction
			// tells.
			if (Constructs(_bodies[rule]).Any())
				_ruleValues[rule] = new RuleValue(ValueSource.Explicit, type);
			else if (_bodies[rule] is Node.Call(var called, _) && _bodies.TryGetValue(called, out var external) &&
				external is Node.External { HasValue: true })
				_ruleValues[rule] = new RuleValue(ValueSource.External, type);
			else if (IsText(type))
				strings.Add(rule);
		}

		// What a string reads through is asked the same question, so that a rule written in place of its call says the same.
		var candidates = strings.Concat(_rules.Where(ReadThrough).Where(_bodies.ContainsKey)).ToList();
		var joined     = NotOwnText(candidates);

		_joinedThrough = joined;

		// A published rule with no type and no names is a string: its value is its pieces joined, where they are all text.
		if (PublishedPlumbingJoins)
			foreach (var publication in _publications)
				if (ReadThrough(publication.Rule) && joined.Contains(publication.Rule) && !strings.Contains(publication.Rule) &&
					NonText(publication.Rule, joined, []) is null && !Bound(_bodies[publication.Rule]))
				{
					_types[publication.Rule] = _language.Spelling(KnownType.Text);
					strings.Add(publication.Rule);
				}

		foreach (var rule in strings)
			_ruleValues[rule] = NonText(rule, joined, []) is { } piece
				? new RuleValue(ValueSource.Refused, _types[rule], NonTextMessage(rule, piece))
				: new RuleValue(joined.Contains(rule) ? ValueSource.Joined : ValueSource.Extent, _types[rule]);

		foreach (var rule in _rules)
			if (rule.Declaration is not null && !_ruleValues.ContainsKey(rule) && _types.TryGetValue(rule, out var type) &&
				_bodies.ContainsKey(rule))
				_ruleValues[rule] = Decide(rule, type);
	}

	/// <summary>The value of a rule of a type other than a string (§4.1): a span, an array or any other.</summary>
	RuleValue Decide(RuleSymbol rule, string type)
	{
		var alternatives = ValueAlternatives(_bodies[rule]);
		var recursive    = alternatives.Any(alternative => Tail(alternative, rule) is not null);

		if (IsSpan(type))
			return new RuleValue(ValueSource.Extent, type);

		// A left-recursive array is its seed and its steps, and the value so far is the elements so far: a call of the array
		// type, which gives its elements in place, as any other does.
		if (_language.ElementOf(type) is { } element)
		{
			// A call of the array's type whose element can hold that array too: one element, or its elements in place.
			if (CallsIn(_bodies[rule]).FirstOrDefault(call => Fits(call, element) && Spreads(call.Rule, type)) is { } both)
				return new RuleValue(ValueSource.Refused, type,
					$"'{rule.Name}' declares its result as '{type}', and '{both.Rule.Name}' is '{type}' too, which a '{element}' can " +
					"hold: it is one element, or its elements in place, and nothing says which (§4.1). Build the array with '=>', " +
					$"as in 'x: {both.Rule.Name} & … => @(new {element}[] {{ x, … }})'.");

			// What is written decides, so that one inside what never runs, `X{0}`, or inside a lookahead gives an array of none.
			return NodeWalk.Descendants(_bodies[rule]).OfType<Node.Call>().Any(call => call.Rule != rule && Collects(call, element, type, []))
				? new RuleValue(ValueSource.Collected, type)
				: new RuleValue(ValueSource.Refused, type, SequenceMessage(rule, element));
		}

		// Rule O is the rule's: the call of the type that every route of it reads, or else the construction its names fill,
		// on every alternative. A left-recursive rule is its seeds, decided so, and its steps: a step reads the value so far
		// first, its one call of the type, unless the author named it or the step reads another. In a rule whose value may be
		// absent, a seed that names nothing and may read no call of the type is that call where it reads one, and null where
		// it does not.
		var optional = AbsentOf(type) is not null;
		var seeds    = alternatives.Where(alternative => Tail(alternative, rule) is null).ToList();
		var handed   = seeds.All(seed => Operands(seed, type) == (1, 1) || optional && MayBeAbsent(seed));
		var absent   = new List<bool>();
		var ways     = new List<bool>();
		var unsaid   = new List<string>();
		var names    = new HashSet<string>(StringComparer.Ordinal);
		var building = new List<(Node Alternative, string Which)>();

		for (var i = 0; i < alternatives.Count; i++)
		{
			var alternative = alternatives[i];
			var tail        = Tail(alternative, rule);
			var which       = alternatives.Count == 1 ? "its only alternative" : $"alternative {i + 1} of its {alternatives.Count}";

			var (least, most) = tail is var (step, accumulator)
				? accumulator.Length == 0 ? Shift(Operands(step, type)) : (2, 2)
				: Operands(alternative, type);

			// What yields no value in a rule whose value may be absent yields null (§4.1 case 3).
			var none = tail is null && optional && most == 0 && NamesIn(alternative).Count == 0;

			absent.Add(none);

			if (tail is null ? handed && !none : (least, most) == (1, 1))
			{
				ways.Add(true);

				continue;
			}

			ways.Add(false);

			if (none)
				continue;

			var named = NamesIn(alternative);

			names.UnionWith(named);

			if (named.Count > 0)
			{
				building.Add((alternative, which));

				continue;
			}

			unsaid.Add(
				tail is not null ? $"step {i + 1} of it adds a call of '{type}' to the value so far, or names it, and names nothing to build from"
				: most == 0 && AbsentCall(alternative, type) is { } taken
					? $"{which} reads '{taken.Rule.Name}', which is '{_types[taken.Rule]}' and may be null where '{type}' may not; " +
						$"declare '{rule.Name}' '@{type}?' to hand it on, null and all"
				: most == 0 ? $"{which} reads no call of '{type}'"
				: least == 0 && most == 1 ? $"{which} may read none"
				: (least, most) == (1, 1) ? $"{which} reads one, and another alternative does not"
				: $"{which} may read more than one");
		}

		var absence = absent.Contains(true) ? absent : null;

		if (ways.Select((way, at) => way || absent[at]).All(static one => one))
			return new RuleValue(ValueSource.Operand, type, Ways: ways, Absent: absence);

		var fill = names.Count > 0 ? Fill(AbsentOf(type) ?? type, [.. names]) : null;

		if (fill is not null && unsaid.Count == 0)
			return new RuleValue(ValueSource.Constructed, type, Fill: fill, Ways: ways, Absent: absence);

		return new RuleValue(ValueSource.Refused, type, ValueMessage(rule, type, recursive, unsaid, names.Count > 0, names));

		// The value so far is the step's one call.
		static (int Least, int Most) Shift((int Least, int Most) step)
		{
			return (Math.Min(step.Least + 1, 2), Math.Min(step.Most + 1, 2));
		}

		// A seed that names nothing and reads at most one call of the type: that call, or null.
		bool MayBeAbsent(Node seed)
		{
			return Operands(seed, type).Most <= 1 && NamesIn(seed).Count == 0;
		}
	}

	/// <summary>A call in an alternative of a rule whose value may be absent where the type may not be, of that type otherwise.</summary>
	Node.Call? AbsentCall(Node alternative, string type)
	{
		return AbsentOf(type) is not null ? null : CallsIn(alternative).FirstOrDefault(call =>
			_types.TryGetValue(call.Rule, out var held) && AbsentOf(held) is { } present && _language.ElementOf(present) is null &&
			_language.Fits(present, type));
	}

	/// <summary>The fewest and the most unnamed calls of a type one route through a node reads (§4.1 rule O).</summary>
	(int Least, int Most) Operands(Node node, string type)
	{
		return Walk(node, part => OperandStep(part, type, null), out _);
	}

	/// <summary>
	/// What the walk does at a node of a rule of another type: a call of the type is the operand (made a capture of
	/// <paramref name="capture"/> where one is given), and a name written on a call makes it the author's.
	/// </summary>
	WalkStep? OperandStep(Node node, string type, string? capture)
	{
		return node switch
		{
			Node.Call when IsOperand(node, type) => new WalkStep(capture is null ? node : new Node.Capture(capture, node), true),
			Node.Capture(_, var inner) when NamesACall(inner) => new WalkStep(node, false),
			Node.Lookahead or Node.Guard or Node.Condition or Node.Construct => new WalkStep(node, false),
			_ => null,
		};
	}

	/// <summary>Whether a node is a call of a rule of the type, which an array rule is not.</summary>
	bool IsOperand(Node node, string type)
	{
		return node is Node.Call(var called, _) && ValueTypeOf(called) is { } held && _language.ElementOf(held) is null &&
			(_namedTypes.ContainsKey(type) ? held == type : Holds(type, held));
	}

	/// <summary>A name written directly on a call: <c>x: R</c>, <c>x: R?</c>, <c>x: R+</c>.</summary>
	static bool NamesACall(Node inner)
	{
		return inner switch
		{
			Node.Call                       => true,
			Node.Repeat(var body, _, _)     => NamesACall(body),
			Node.Counted(var body, _, _)    => NamesACall(body),
			Node.Atomic(var body)           => NamesACall(body),
			Node.Sequence { Nodes.Count: 1 } one => NamesACall(one.Nodes[0]),
			_                               => false,
		};
	}

	/// <summary>The names an alternative writes, outside lookaheads, in order: one inside what never runs is written all the same.</summary>
	List<string> NamesIn(Node alternative)
	{
		var names = new List<string>();

		Walk(alternative, part =>
		{
			if (part is Node.Capture(var name, _) && !names.Contains(name))
				names.Add(name);

			return part is Node.Lookahead or Node.Construct ? new WalkStep(part, false) : null;
		}, out _, written: true);

		return names;
	}

	/// <summary>
	/// Whether a call gives elements of an array of <paramref name="element"/>: its value is one, it is an array of the same
	/// type (whose elements it gives in place), or it reads through to one.
	/// </summary>
	bool Collects(Node.Call call, string element, string array, HashSet<RuleSymbol> seen)
	{
		// Follows the untyped rules an array reads through, a chain as long as the grammar makes it.
		if (DeepStack.Low)
			return DeepStack.Run(() => Collects(call, element, array, seen));

		return Fits(call, element) || Spreads(call.Rule, array) ||
			ReadThrough(call.Rule) && seen.Add(call.Rule) && CallsIn(_bodies[call.Rule]).Any(inner => Collects(inner, element, array, seen));
	}

	/// <summary>Whether a rule is an array of the type, whose elements a call of it gives in place (§4.1 rule A).</summary>
	/// <remarks>
	/// An array of values that may be absent, <c>@T?[]</c>, gives in place to an array of <c>T</c> each of its values that is
	/// not null (<see cref="SpreadsAbsent"/>).
	/// </remarks>
	bool Spreads(RuleSymbol called, string array)
	{
		return _types.TryGetValue(called, out var type) && type == array || SpreadsAbsent(called, array);
	}

	/// <summary>Whether a rule is an array of values that may be absent whose values an array of the values takes, each not null.</summary>
	bool SpreadsAbsent(RuleSymbol called, string array)
	{
		return _types.TryGetValue(called, out var type) && _language.ElementOf(array) is { } element && AbsentOf(element) is null &&
			_language.OptionalOf(element) is var absent && _absent.Contains(absent) && type == _language.SequenceOf(absent);
	}

	/// <summary>
	/// §7.3: what the names fill of a type, the construction <see cref="ValueSource.Constructed"/> is built by; null where they
	/// fill nothing, or two constructors equally.
	/// </summary>
	/// <remarks>
	/// The longest constructor every parameter of which is named; else the settable properties the names set, every required
	/// one named. Names match parameters and properties without regard to case. Where the resolver cannot see the host, a
	/// constructor of all the names is taken, which the build then asks the host about; not for a type of C#'s own.
	/// </remarks>
	Construction? Fill(string type, IReadOnlyList<string> names)
	{
		if (names.Count == 0)
			return null;

		if (TryConstructors(type, out var constructors) && Largest(constructors, names, out var tied) is var chosen && (chosen is not null || tied))
			return chosen;

		if (Settable(type, names, out var spans) is { } written)
			return new Construction.Initializer(written) { Spans = spans };

		return _language.HostUnseen && !BuiltIn(type) ? new Construction.Constructor([.. names]) : null;
	}

	/// <summary>
	/// §7.3 for one alternative of a rule the names build: the rule's construction where the alternative makes every name it
	/// takes; else the largest constructor the alternative's own names cover, as the author may have written one for it; else
	/// the rule's constructor, handed nothing for what the alternative does not make (CheckConstructorArguments holds that to
	/// what each parameter admits). Two constructors of one size the alternative's names cover tie, as for the rule.
	/// </summary>
	Construction Fill(string type, Construction whole, IReadOnlyCollection<string> own, out bool tied)
	{
		tied = false;

		if (whole is not Construction.Constructor(var chosen, var parameters) constructor || chosen.All(name => name is null || own.Contains(name)))
			return whole;

		if (parameters is not null && TryConstructors(type, out var constructors) && Largest(constructors, [.. own], out tied) is { } largest)
			return largest;

		return constructor with { Arguments = [.. chosen.Select(name => name is not null && own.Contains(name) ? name : null)] };
	}

	/// <summary>
	/// The longest constructor every parameter of which is named, with the parameters it takes and those of them that take the
	/// characters as a span; null where none is, or where two of the longest tie.
	/// </summary>
	Construction.Constructor? Largest(IReadOnlyList<IReadOnlyList<MethodParameter>> constructors, IReadOnlyList<string> names, out bool tied)
	{
		var chosen    = (IReadOnlyList<string>?)null;
		var chosenFor = (IReadOnlyList<MethodParameter>?)null;

		tied = false;

		foreach (var constructor in constructors)
		{
			if (Covered(constructor, names) is not { } order)
				continue;

			if (chosen is null || order.Count > chosen.Count)
				(chosen, chosenFor, tied) = (order, constructor, false);
			else if (order.Count == chosen.Count)
				tied = true;
		}

		if (tied || chosen is null)
			return null;

		return new Construction.Constructor(chosen, chosenFor)
		{
			Spans = [.. chosen.Where((_, at) => _language.TakesCharacterView(chosenFor![at].Type))],
		};
	}

	/// <summary>The names a construction from names takes: the arguments of its constructor, or the captures it sets.</summary>
	static IEnumerable<string> Taken(Construction? fill)
	{
		return fill switch
		{
			Construction.Constructor(var order, _) => order.OfType<string>(),
			Construction.Initializer(var bindings) => bindings.Select(static one => one.Capture),
			_                                      => [],
		};
	}

	/// <summary>
	/// Beside the author's <c>=&gt;</c>, each alternative of a rule whose value may be absent (<c>: @T?</c>) given what it yields
	/// without one (§4.1): null where it reads nothing, or, of a type other than a string or a span, where it reads no call of
	/// the type and names nothing; the one call of the type that it reads and names nothing else; the text it matched, of a
	/// string, where it calls no rule.
	/// </summary>
	/// <remarks>
	/// Before the guarded left recursion is split, which asks whether every alternative builds a value: an alternative that is
	/// null builds one. An alternative left without one is refused as before (CheckConstruction).
	/// </remarks>
	void RealiseAbsentAlternatives()
	{
		foreach (var rule in _rules)
		{
			if (rule.Declaration is null || !_types.TryGetValue(rule, out var type) || AbsentOf(type) is null ||
				_language.ElementOf(type) is not null || !_bodies.TryGetValue(rule, out var body) || !Constructs(body).Any())
				continue;

			var text = IsText(type) || IsSpan(type);

			_bodies[rule] = Rebuilt(body, [.. ValueAlternatives(body).Select(alternative => Yielded(rule, alternative, type, text))]);
		}
	}

	/// <summary>What one alternative without a <c>=&gt;</c> yields in a rule whose value may be absent (<see cref="RealiseAbsentAlternatives"/>).</summary>
	Node Yielded(RuleSymbol rule, Node alternative, string type, bool text)
	{
		if (alternative is Node.Construct || Tail(alternative, rule) is not null || NamesIn(alternative).Count > 0)
			return alternative;

		if (YieldsNothing(alternative) || !text && Operands(alternative, type).Most == 0)
			return new Node.Construct(alternative, new Construction.Expression("null"));

		if (Operands(alternative, type) == (1, 1))
		{
			var name = Unreserved("item0", ReservedNames(rule));

			Walk(alternative, part => OperandStep(part, type, name), out var taken);

			return new Node.Construct(taken, new Construction.Operand(name));
		}

		if (IsText(type) && !NodeWalk.Descendants(alternative).Any(static one => one is Node.Call or Node.External))
			return new Node.Construct(alternative, new Construction.Expression("parserText.ToString()"));

		return alternative;
	}

	/// <summary>Whether any alternative of a body reads nothing whatever the input is (<see cref="YieldsNothing"/>).</summary>
	bool AnyYieldsNothing(Node body)
	{
		return ValueAlternatives(body).Any(YieldsNothing);
	}

	/// <summary>
	/// Whether a node reads nothing whatever the input is: <c>none</c>, a lookahead, a guard or a condition, what never runs
	/// (<c>X{0}</c>), and what is made of those only. A repetition that may take turns is not: no turns is an empty run.
	/// </summary>
	bool YieldsNothing(Node node)
	{
		return YieldsNothing(node, []);
	}

	bool YieldsNothing(Node node, HashSet<RuleSymbol> seen)
	{
		if (DeepStack.Low)
			return DeepStack.Run(() => YieldsNothing(node, seen));

		return node switch
		{
			Node.Empty or Node.Lookahead or Node.Guard or Node.Condition or Node.Behind => true,
			Node.Literal(var literal)                => literal.Length == 0,
			Node.Sequence(var parts)                 => parts.All(part => YieldsNothing(part, seen)),
			Node.Choice(var alternatives)            => alternatives.All(alternative => YieldsNothing(alternative, seen)),
			Node.Repeat(var body, _, var max)        => max == 0 || YieldsNothing(body, seen),
			Node.Counted(var body, _, _)             => YieldsNothing(body, seen),
			Node.Atomic(var body)                    => YieldsNothing(body, seen),
			Node.Block block                         => YieldsNothing(block.Opener, seen) && YieldsNothing(block.Body, seen),
			Node.Marked(var body, _)                 => YieldsNothing(body, seen),
			Node.Capture(_, var body)                => YieldsNothing(body, seen),
			Node.Bind(_, var body, _)                => YieldsNothing(body, seen),
			Node.Construct(var body, _)              => YieldsNothing(body, seen),
			Node.Call(var called, _)                 => called is { IsBuiltIn: true, Name: "none" } ||
				!called.IsBuiltIn && seen.Add(called) && _bodies.TryGetValue(called, out var read) && YieldsNothing(read, seen),
			_                                        => false,
		};
	}

	/// <summary>
	/// What is decided before the left-recursive rules are rewritten: a string that is its own text and a span are left the
	/// extent they matched, and a rule of another type is given its operand or its construction on each alternative, a step its
	/// value so far, so that the rewrite folds constructions as it does for any rule that writes them.
	/// </summary>
	void RealiseBeforeRecursion()
	{
		foreach (var rule in _rules.ToList())
		{
			if (!_ruleValues.TryGetValue(rule, out var value))
				continue;

			// A name inside a lookahead is refused in every rule (GRAM4006): what a lookahead records is dropped.
			var body = _bodies[rule];

			switch (value.Source)
			{
				// Names change nothing in a string or a span: where nothing reads them they are dropped, and where a guard or a
				// switch does they stay, and the extent is built from the text the rule matched.
				// A string that may be absent and has an alternative that reads nothing is that alternative's null and the
				// others' text: a value of its own, which a capture of it holds as it is.
				case ValueSource.Extent when IsText(value.Type) && AbsentOf(value.Type) is not null && AnyYieldsNothing(body):
					_bodies[rule] = Extended(ReadsValues(body) ? UnnamedUnread(body) : Unnamed(body), "parserText.ToString()", true);
					break;

				case ValueSource.Extent when IsText(value.Type):
					_types.Remove(rule);
					_extents[rule] = value.Type;

					// A name a guard reads inside a lookahead is a capture of the rule's too.
					if (!NodeWalk.Descendants(body).Any(static one => one is Node.Capture))
						break;

					if (ReadsValues(body))
					{
						_extents.Remove(rule);
						_types[rule]  = value.Type;
						_bodies[rule] = Extended(UnnamedUnread(body), "parserText.ToString()");

						// Typed only so that the names its guard reads are kept: it is still the text it matched.
						_ownText.Add(rule);
					}
					else
					{
						_bodies[rule] = Unnamed(body);
					}

					break;

				// A span is the bounds of what it matched: a name nothing reads is dropped, and a name a guard reads stays.
				case ValueSource.Extent:
					_bodies[rule] = Extended(ReadsValues(body) ? UnnamedUnread(body) : Unnamed(body), "parserSpan", AbsentOf(value.Type) is not null);
					break;

				// Names change nothing in a string or an array either: the ones nothing reads are dropped.
				case ValueSource.Joined:
				case ValueSource.Collected:
					_bodies[rule] = ReadsValues(body) ? UnnamedUnread(body) : Unnamed(body);
					break;

				case ValueSource.Operand:
				case ValueSource.Constructed:
					_bodies[rule] = Operated(rule, value);
					break;

				// A name inside a lookahead has been told already, where the rule is (CheckLookaheadCaptures): one error is said at
				// one place, and that one comes first.
				case ValueSource.Refused:
					_unsaid.Add(rule);
					Report(UnbuiltConstruction, value.Refusal!, rule.Declaration!.At);
					break;
			}
		}
	}

	/// <summary>
	/// Every capture of braces around a call of a rule that builds a value, or around a positive lookahead, taken inside
	/// them: <c>q: { X }</c> is <c>{ q: X }</c>, <c>q: { ?=Y }</c> is <c>{ q: ?=Y }</c>, and <c>q: ?={ X }</c> is
	/// <c>q: ?=X</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>{ X }</c> has the same matches and value as <c>X</c> (§3.2), and so a capture of it holds what a capture of
	/// <c>X</c> would. A capture holds a rule's value where it stands right at the call (<see cref="CaptureLayout.ValuedCall"/>),
	/// and outside the braces it held the text the call matched: a <c>=&gt;</c> that handed it on as the rule's type did not
	/// compile. Inside, it stands on the same span and is written when the call succeeds, as it was, and the braces still
	/// commit to that reading. A binding between them is passed through the same way, as lowering passes a capture into one.
	/// </para>
	/// <para>
	/// A positive lookahead is committed to the first reading it finds (what it leaves behind is dropped when it succeeds),
	/// so braces right inside one add nothing, and a captured lookahead at braces is the captured lookahead at the call that
	/// holds the call's value (§3.4, §3.5). Braces around a positive lookahead, whatever it looks at, are taken inside for
	/// the same reason as at a call: a captured lookahead holds what it saw, while the braces around it match no text, so a
	/// capture of them held empty text. A negative lookahead sees nothing it can hand on, and its capture is empty text
	/// either way: it is left as written.
	/// </para>
	/// <para>
	/// Here, once each rule's value is decided and before anything reads the captures, because what is entered is decided
	/// by whether the call builds a value: a capture of braces around any other text is text either way and is left as
	/// written.
	/// </para>
	/// </remarks>
	void CaptureInsideBraces()
	{
		foreach (var rule in _rules.ToList())
		{
			if (!_bodies.TryGetValue(rule, out var body))
				continue;

			var braced  = new List<Node.Capture>();
			var pending = new Stack<Node>([body]);

			// Through what Replaced rebuilds, a block's opener and body included, and not into a lookahead: a capture inside
			// one is refused in every rule (GRAM4006), and is left to be.
			while (pending.Count > 0)
			{
				var node = pending.Pop();

				if (node is Node.Capture capture && Valued(capture.Body, braced: false))
					braced.Add(capture);

				if (node is Node.Sequence or Node.Choice or Node.Repeat or Node.Counted or Node.Capture or Node.Atomic or
					Node.Marked or Node.Construct or Node.Bind or Node.Block)
					foreach (var child in node.Children)
						pending.Push(child);
			}

			if (braced.Count == 0)
				continue;

			foreach (var capture in braced)
				body = Replaced(body, capture, Inside(capture, capture.Body));

			_bodies[rule] = body;
		}

		// Whether the node is a call of a rule that builds a value, or any positive lookahead, under braces and bindings with
		// braces somewhere on the way; or a positive lookahead at braces around such a call.
		bool Valued(Node node, bool braced)
		{
			if (DeepStack.Low)
				return DeepStack.Run(() => Valued(node, braced));

			return node switch
			{
				Node.Call(var called, _)       => braced && BuildsValue(called),
				Node.Atomic(var body)          => Valued(body, braced: true),
				Node.Bind(_, var body, _)      => Valued(body, braced),
				Node.Lookahead(true, var seen) => braced ||
					seen is Node.Atomic && Unbraced(seen) is Node.Call(var called, _) && BuildsValue(called),
				_                              => false,
			};
		}

		// The capture taken inside every wrapper that keeps the value, each node rebuilt carrying its facts: the wrappers'
		// to their copies, the capture's to the capture inside.
		Node Inside(Node.Capture capture, Node node)
		{
			if (DeepStack.Low)
				return DeepStack.Run(() => Inside(capture, node));

			Node rebuilt;

			switch (node)
			{
				case Node.Atomic atomic:
					rebuilt = atomic with { Body = Inside(capture, atomic.Body) };
					break;

				case Node.Bind bind:
					rebuilt = bind with { Body = Inside(capture, bind.Body) };
					break;

				case Node.Lookahead(true, Node.Atomic(var seen)) lookahead:
					rebuilt = Captured(lookahead with { Body = Unbraced(seen) });
					Carry(node, ((Node.Capture)rebuilt).Body);

					return rebuilt;

				default:
					return Captured(node);
			}

			Carry(node, rebuilt);

			return rebuilt;

			Node Captured(Node held)
			{
				var inside = capture with { Body = held };

				Carry(capture, inside);

				return inside;
			}
		}

		static Node Unbraced(Node node)
		{
			return node is Node.Atomic(var body) ? Unbraced(body) : node;
		}
	}

	/// <summary>
	/// A rule of another type with each alternative given its value: the one call of the type, made a capture and handed back;
	/// for a step, the value so far; else the construction the names fill.
	/// </summary>
	Node Operated(RuleSymbol rule, RuleValue value)
	{
		var alternatives = ValueAlternatives(_bodies[rule]);
		var reserved     = ReservedNames(rule);
		var rewritten    = new List<Node>(alternatives.Count);

		// A name is read by a guard, a condition, a mark or a switch, or by the construction it fills; one nothing reads is
		// dropped, so that it is held to no type (GRAM4007 asks only of a name that is read).
		var guarded = NamesReadIn(_bodies[rule], _bodies[rule]);
		var names   = value.Fill is null ? [] : Taken(value.Fill).ToList();

		for (var i = 0; i < alternatives.Count; i++)
		{
			var alternative = alternatives[i];

			// An alternative that yields no value in a rule whose value may be absent: null.
			if (value.Absent is { } absent && absent[i])
			{
				rewritten.Add(new Node.Construct(Unread(alternative, guarded), new Construction.Expression("null")));

				continue;
			}

			// Each alternative the names build is built by what its own names fill (§7.3): the rule's construction, the
			// largest constructor of its own, or the rule's handed nothing for what it does not make.
			if (!value.Ways![i])
			{
				var own    = new HashSet<string>(names.Where(name => Captures(alternative, name)), StringComparer.Ordinal);
				var fill   = Fill(AbsentOf(value.Type) ?? value.Type, value.Fill!, own, out var tied);
				var filled = new HashSet<string>(guarded, StringComparer.Ordinal);

				// Two constructors of one size that this alternative's names cover are as ambiguous here as they are for the
				// rule: said, as the rule's tie is, rather than passed over for the rule's constructor handed nothing.
				if (tied && rule.Declaration is { } declaration)
					Report(
						UnbuiltConstruction,
						$"Two constructors of '{value.Type}' of as many parameters are covered by the captures of an " +
						$"alternative of '{declaration.Name}', and §7.3 cannot choose between them: build the value " +
						"with '=>' on every alternative.",
						WithoutCapture(declaration, names.First(name => !own.Contains(name))));

				filled.UnionWith(Taken(fill));

				rewritten.Add(new Node.Construct(Tail(alternative, rule) is null ? Unread(alternative, filled) : alternative, fill));

				continue;
			}

			var name = Unreserved("item" + i, reserved);

			// The step's leading call of the rule itself, which the rewrite turns into the value so far under this name.
			if (Tail(alternative, rule) is not null && alternative is Node.Sequence(var parts))
			{
				rewritten.Add(new Node.Construct(
					new Node.Sequence([new Node.Capture(name, parts[0]), .. parts.Skip(1)]),
					new Construction.Expression(name)));

				continue;
			}

			// One capture per type the operand has on some route: a member holds one type.
			var held = new Dictionary<string, string>(StringComparer.Ordinal);

			Walk(alternative, part => OperandStep(part, value.Type, part is Node.Call(var called, _) && Held(called) is { } kind
				? held.TryGetValue(kind, out var known) ? known : held[kind] = held.Count == 0 ? name : Unreserved(name + "_" + held.Count, reserved)
				: name), out var taken);

			// A name the author wrote on a call is not the operand, whether or not it is read: dropped only once the operand
			// is found.
			rewritten.Add(new Node.Construct(Unread(taken, [.. guarded, .. held.Values]), new Construction.Operand([.. held.Values.DefaultIfEmpty(name)])));
		}

		return Rebuilt(_bodies[rule], rewritten);

		// What a member holds the operand by: a declared type, shared by every rule that declares it, or the rule itself.
		string? Held(RuleSymbol called)
		{
			return _types.TryGetValue(called, out var type) ? type : ValueTypeOf(called) is null ? null : "rule " + called.Name;
		}
	}

	/// <summary>
	/// However the grammar wrote it, the span the emitter names is the one nested in the host class: said once every rule has
	/// been decided, so that what a rule takes the type of is compared with it as written.
	/// </summary>
	void SpellSpans()
	{
		var span   = _language.Spelling(KnownType.SourceSpan);
		var absent = _language.OptionalOf(span);

		foreach (var rule in _rules)
		{
			if (!_types.TryGetValue(rule, out var type) || !IsSpan(type))
				continue;

			// A span that may be absent stays one: `@SourceSpan?` is the span or null.
			if (AbsentOf(type) is not null)
			{
				_types[rule] = absent;
				_absent.Add(absent);
			}
			else
				_types[rule] = span;
		}
	}

	/// <summary>The node with every name taken off but the ones given.</summary>
	Node Unread(Node node, HashSet<string> kept)
	{
		_namesRead = kept;

		try
		{
			return Unnamed(node);
		}
		finally
		{
			_namesRead = null;
		}
	}

	/// <summary>The node with the names nothing in it reads taken off: a guard's, a condition's, a mark's or a switch's text reads one.</summary>
	/// <param name="scope">What the names are read in: the whole rule, where only a part of it is unnamed.</param>
	Node UnnamedUnread(Node node, Node? scope = null)
	{
		_namesRead = NamesReadIn(scope ?? node, node);

		try
		{
			return Unnamed(node);
		}
		finally
		{
			_namesRead = null;
		}
	}

	/// <summary>The names of captures in <paramref name="node"/> that a guard, a condition, a mark or a switch in <paramref name="scope"/> reads.</summary>
	HashSet<string> NamesReadIn(Node scope, Node node)
	{
		var read  = new HashSet<string>(StringComparer.Ordinal);
		var texts = NodeWalk.Descendants(scope).SelectMany(static one => one switch
		{
			Node.Guard(var text, _)                       => [text],
			Node.Marked(_, var text)                      => [text],
			Node.Choice { Selection: { } selection }      => [selection.Selector.Text],
			Node.Condition(var test, _)                   => Runs(test),
			_                                             => (IEnumerable<string>)[],
		}).ToList();

		foreach (var capture in NodeWalk.Descendants(node).OfType<Node.Capture>())
			if (texts.Any(text => CodeReads(text, capture.Name)))
				read.Add(capture.Name);

		return read;
	}

	/// <summary>
	/// Whether C# the author wrote reads a name, as the emitter asks it: a word in a literal, a comment or after a dot is none.
	/// Where the code cannot be read, the spelling answers.
	/// </summary>
	bool CodeReads(string text, string name)
	{
		return _language.NamesUsed(text) is { } used ? used.Contains(name) : Regex.IsMatch(text, @"\b" + Regex.Escape(name) + @"\b");
	}

	/// <summary>The C# a condition runs.</summary>
	static IEnumerable<string> Runs(Test test)
	{
		return test switch
		{
			Test.Runs(var text, _) => [text],
			Test.All(var items)    => items.SelectMany(Runs),
			Test.Any(var items)    => items.SelectMany(Runs),
			_                      => [],
		};
	}

	/// <summary>A body with its alternatives replaced, a switch kept a switch.</summary>
	static Node Rebuilt(Node body, List<Node> alternatives)
	{
		return body is Node.Choice { Selection: not null } selected
			? selected.Rebuild(alternatives)
			: alternatives.Count == 1 ? alternatives[0] : new Node.Choice(alternatives);
	}

	/// <summary>
	/// Every string that is not its own text, given a <c>=&gt;</c> on each alternative that joins what it read
	/// (<see cref="Construction.Join"/>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// A piece that is its own text is captured as text, or written as the literal it is; a string or a character is captured
	/// as its value; trivia, lookaheads and guards are left out of every capture. What can read pieces of both kinds in more
	/// than one way — a choice, a repetition, a group read more than once — is given a rule of its own, which joins its own
	/// pieces; a repetition of it gives each turn's value. So is an untyped rule a string reads through, as if it were written
	/// in place, under a name of its own.
	/// </para>
	/// <para>
	/// After the left-recursive rules are rewritten: a string that calls itself leftmost is its seed and its steps
	/// (<c>Seed (Step)*</c>), and is joined like any other repetition, in one string for the whole match.
	/// </para>
	/// </remarks>
	void RealiseJoins()
	{
		Pair();

		for (var i = 0; i < _rules.Count; i++)
		{
			var rule = _rules[i];

			if (!_ruleValues.TryGetValue(rule, out var value) || value.Source != ValueSource.Joined)
				continue;

			// One set of names for the whole rule: a capture of one alternative is a member of the rule, and two of one name
			// in two alternatives would be one member holding two kinds of thing.
			var reserved = ReservedNames(rule);

			// In a string that may be absent, an alternative that reads nothing is null (§4.1).
			var absent = AbsentOf(value.Type) is not null;

			_bodies[rule] = Rebuilt(_bodies[rule], [.. ValueAlternatives(_bodies[rule]).Select(one => absent && YieldsNothing(one)
				? new Node.Construct(one, new Construction.Expression("null"))
				: Joined(rule, one, reserved))]);
		}
	}

	/// <summary>The string rules made to read through an untyped rule, by the rule they read.</summary>
	readonly Dictionary<RuleSymbol, RuleSymbol> _readThrough = [];

	/// <summary>How many rules were made to join a part of another that can be read in more than one way, for their names.</summary>
	int _parts;

	/// <summary>One alternative of a string that is not its own text, given the construction that joins it.</summary>
	Node Joined(RuleSymbol rule, Node alternative, HashSet<string> reserved)
	{
		var parts    = new List<JoinPart>();
		var empty    = new HashSet<RuleSymbol>();
		var trails   = new Dictionary<string, string>(StringComparer.Ordinal);
		var renamed  = new List<(string Name, string Pair, bool Optional, bool Many)>();
		var afterPairs = new HashSet<string>(StringComparer.Ordinal);

		var moved       = false;
		var conditional = 0;
		var read        = NamesReadIn(_bodies[rule], alternative);

		// A name a guard reads that is a joined string read as a part anywhere in the alternative is a pair wherever it is
		// written, so that the guard reads one name of one kind.
		// One written on a piece of another kind as well is left as written, for GRAM4007 to say.
		var guarded   = NodeWalk.Descendants(alternative).OfType<Node.Capture>().Where(capture => read.Contains(capture.Name)).ToList();
		var pairNames = new HashSet<string>(
			guarded.Where(capture => capture.Body is Node.Call call && HasPair(call))
				.Select(static capture => capture.Name)
				.Where(name => guarded.Where(capture => capture.Name == name)
					.All(capture => capture.Body is Node.Call call && PieceOf(rule, call, empty) == Piece.Built)),
			StringComparer.Ordinal);
		var unreachable = (string?)null;

		Walk(alternative, Visit, out var rewritten);

		rewritten = Trailed(rewritten);

		if (renamed.Count > 0)
			rewritten = ReadingPairs(rewritten, renamed);

		// A pair hands on what stands after its last piece. Over characters that is the trivia it read there, which its seams
		// already hold; over tokens it is the input after its last token, which a capture of its last reading says (as for a
		// seam after a piece that can read nothing), and nothing where that reading read none.
		var end = (string?)null;

		if (_paired.Contains(rule))
		{
			// From the last piece that reads to the end: a guard or a lookahead after it reads nothing, and stands before the
			// input after that piece.
			end = Unreserved("item" + reserved.Count, reserved);

			if (rewritten is Node.Sequence(var items) && items.Count > 0)
			{
				var last = items.Count - 1;

				while (last > 0 && items[last] is Node.Guard or Node.Condition or Node.Lookahead or Node.Behind or Node.Glue or Node.Empty)
					last--;

				var tail = items.Skip(last).ToList();

				rewritten = new Node.Sequence([.. items.Take(last), new Node.Capture(end, tail.Count == 1 ? tail[0] : new Node.Sequence(tail))]);
			}
			else
			{
				rewritten = new Node.Capture(end, rewritten);
			}

			_trailCaptures.Add((rule, end));
			_listed.Add((rule, end));
		}

		// A name a guard reads where it stands cannot go with a part to a rule of its own: told, and the alternative is left
		// its text, so that nothing after this reads a rule half rewritten.
		if (unreachable is { } name)
		{
			if (_unsaid.Add(rule))
				Report(
					UnbuiltConstruction,
					$"'{rule.Name}' is a string joined from its pieces, and the name '{name}' a guard reads stands in a repetition " +
					"whose turns are read in more than one way, which is joined apart from the guard. Build the value with '=>'.",
					rule.Declaration!.At);

			return new Node.Construct(alternative, new Construction.Expression("parserText.ToString()"));
		}

		// A binding is its rule's, so a part that is given a rule of its own cannot hold one: told, and the alternative is
		// left its text, so that nothing after this reads a rule half rewritten.
		if (moved && Bound(alternative))
		{
			if (_unsaid.Add(rule))
				Report(
					UnbuiltConstruction,
					$"'{rule.Name}' is a string joined from its pieces, and a part of it read more than once or in more than one " +
					"way holds a back-reference or the text it binds: the part cannot be joined apart from the binding. Build " +
					"the value with '=>'.",
					rule.Declaration!.At);

			return new Node.Construct(alternative, new Construction.Expression("parserText.ToString()"));
		}

		var joined = parts.Select(Trailing).ToList();

		if (end is not null)
			joined.Add(JoinPart.Between(end) with { Trail = end });

		return new Node.Construct(rewritten, new Construction.Join(joined));

		// Over tokens a seam stands where the next token begins: after a piece that read no token it stands where the seam
		// before the piece did, and the input there is given once. So a piece that can read nothing and give a text is
		// captured for the seam after it, which gives the input after the piece's last token over tokens, and nothing where
		// the piece read none (ResultMember.Trails).
		Node Trailed(Node node)
		{
			// Follows the nesting of the body, as deep as the grammar writes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Trailed(node));

			switch (node)
			{
				case Node.Sequence(var items):
				{
					var built = new List<Node>(items.Count);

					foreach (var item in items)
					{
						var inner = Trailed(item);

						if (inner is Node.Capture(var after, Node.Call) && _seamCaptures.Contains((rule, after)) && built.Count > 0 &&
							built[^1] is Node.Capture(_, Node.Call { Rule: var part }) && _paired.Contains(part) && !_plainPairs.Contains(part))
						{
							afterPairs.Add(after);
						}
						else if (inner is Node.Capture(var seam, Node.Call) && _seamCaptures.Contains((rule, seam)) && built.Count > 0 && Empty(built[^1]))
						{
							var name = Unreserved("item" + reserved.Count, reserved);

							built[^1] = new Node.Capture(name, built[^1]);
							trails[seam] = name;
							_trailCaptures.Add((rule, name));
							_listed.Add((rule, name));
						}

						built.Add(inner);
					}

					return built.Zip(items, ReferenceEquals).All(static same => same) ? node : new Node.Sequence(built);
				}

				case Node.Choice(var ways) choice:
				{
					var built = ways.Select(Trailed).ToList();

					return built.Zip(ways, ReferenceEquals).All(static same => same) ? node : choice.Rebuild(built);
				}

				case Node.Repeat(var body, var min, var max):
					return Trailed(body) is var repeated && ReferenceEquals(repeated, body) ? node : Repeated(node, new Node.Repeat(repeated, min, max));

				case Node.Atomic(var body):
					return Trailed(body) is var atomic && ReferenceEquals(atomic, body) ? node : new Node.Atomic(atomic);

				case Node.Marked(var body, var text):
					return Trailed(body) is var marked && ReferenceEquals(marked, body) ? node : new Node.Marked(marked, text);

				case Node.Capture(var name, var held):
					return Trailed(held) is var captured && ReferenceEquals(captured, held) ? node : new Node.Capture(name, captured);

				default:
					return node;
			}
		}

		// A piece that can read nothing and still give a text: a call of a string or a character that matches the empty input.
		bool Empty(Node piece)
		{
			if (piece is Node.Capture(_, var held))
				piece = held;

			return piece is Node.Call call && _nullable.TryGetValue(call.Rule, out var nullable) && nullable &&
				PieceOf(rule, call, empty) is Piece.Built or Piece.Char;
		}

		// Whether a call of a joined string is read as a pair, made or not yet.
		bool HasPair(Node.Call call)
		{
			return _pairs.ContainsKey(call.Rule) || ReadThrough(call.Rule) && _trivia.ContainsKey(call.Rule);
		}

		// The pair a call of a joined string is read as, where it has one.
		Node.Call? Paired(Node.Call call)
		{
			return PairOf(call) is { } pair && _paired.Contains(pair.Rule) ? pair : null;
		}

		JoinPart Trailing(JoinPart part)
		{
			if (part.Seam && part.Capture is { } seam && trails.TryGetValue(seam, out var trail))
				return part with { Trail = trail };

			if (part.Seam && part.Capture is { } after && afterPairs.Contains(after))
				return part with { AfterPair = true };

			return part.Turn is { } turn ? part with { Turn = [.. turn.Select(Trailing)] } : part;
		}

		WalkStep? Visit(Node node)
		{
			switch (node)
			{
				// A name a guard reads, on a joined string read as a part: the part is its pair, which the join reads, and the
				// guard reads the name as the pair's text, the trivia after its last piece left out.
				case Node.Capture(var named, Node.Call call) when pairNames.Contains(named):
				{
					var name = Unreserved("item" + reserved.Count, reserved);

					parts.Add(JoinPart.Held(name));
					renamed.Add((named, name, conditional > 0, false));

					return new WalkStep(new Node.Capture(name, Paired(call) ?? new Node.Call(TextPair(rule, call), [])), false);
				}

				// A name a guard reads on a built string holds that string, as in a repetition, and is the piece the join reads.
				case Node.Capture(var named, Node.Call call) when read.Contains(named) && PieceOf(rule, call, empty) == Piece.Built:
					parts.Add(JoinPart.Held(named));

					return new WalkStep(node, false);

				// A group is gone into: what it holds is joined in place, and a brace keeps its commit around the captures,
				// as a block keeps its frame around them.
				case Node.Sequence or Node.Capture or Node.Marked or Node.Atomic or Node.Block:
					return null;

				// A binding is a call like any other, and the back-reference a piece that matches text: it gives its text.
				case Node.Bind:
					return null;

				// Trivia gives its text where it stands between two pieces that gave any, and nothing at either edge of the
				// string. A rule made for a part of another, or for an untyped rule read in place, is not a string of its own:
				// its trivia stands between pieces of its owner's, and gives its text.
				case Node.Call call when PieceOf(rule, call, empty) == Piece.Nothing:
				{
					var name = Unreserved("item" + reserved.Count, reserved);

					parts.Add(JoinPart.Between(name));
					_listed.Add((rule, name));
					_seamCaptures.Add((rule, name));

					return new WalkStep(new Node.Capture(name, node), false);
				}

				// What reads nothing, a call of `eof` as a lookahead, gives nothing.
				case Node.Call(var called, _) when _bodies.TryGetValue(called, out var read) && ReadsNothing(read):
				case Node.Lookahead or Node.Guard or Node.Condition or Node.Behind or Node.Glue or Node.Empty or Node.Reading:
				case Node.Repeat(_, _, 0):
				case Node.Counted(_, _, CountBound.Items(0)):
					return new WalkStep(node, false);

				// Fixed text where every route reads it; inside a choice or an option it is captured like any piece, so that
				// it is joined only on the route that read it.
				case Node.Literal { IgnoreCase: false } literal when !Joins(node) && conditional == 0:
					parts.Add(JoinPart.Fixed(literal.Text));

					return new WalkStep(node, false);

				case var _ when !Joins(node):
					return Held(node);

				// A choice and an option are read one way on each route: what each branch holds is captured where it stands,
				// and what the route did not read is empty. Nothing moves to a rule of its own, so a name a guard reads stays
				// where the guard can read it.
				case Node.Choice choice:
				{
					conditional++;

					var alternatives = new List<Node>(choice.Nodes.Count);

					foreach (var one in choice.Nodes)
					{
						Walk(one, Visit, out var inner);

						alternatives.Add(inner);
					}

					conditional--;

					return new WalkStep(choice.Rebuild(alternatives), false);
				}

				case Node.Repeat(var body, var min, 1):
				{
					conditional++;

					Walk(body, Visit, out var inner);

					conditional--;

					return new WalkStep(ReferenceEquals(inner, body) ? node : Repeated(node, new Node.Repeat(inner, min, 1)), false);
				}

				// A call of a string or a char is its value; one of an untyped rule is that rule read in place.
				case Node.Call call:
					return Held(PairOf(call) ?? node);

				// A repetition whose turn holds a name a guard reads is joined turn by turn where it stands, so that the name
				// stays where the guard reads it: each piece of the turn is captured once per turn.
				case Node.Repeat(Node.Sequence(var pieces), var min, var max) when Kept(pieces) && pieces.All(InTurn):
				{
					var turn    = new List<JoinPart>();
					var rebuilt = new List<Node>(pieces.Count);

					foreach (var piece in pieces)
						switch (piece)
						{
							case Node.Literal { IgnoreCase: false } literal:
								turn.Add(JoinPart.Fixed(literal.Text));
								rebuilt.Add(piece);
								break;

							// A name on a call that hands its text on keeps that text, and the turn joins the string the call
							// is read as, under a capture of its own.
							case Node.Capture(var named, Node.Call call) when HandsText(call):
							{
								var name = Unreserved("item" + reserved.Count, reserved);

								turn.Add(JoinPart.Held(name));
								rebuilt.Add(new Node.Capture(named, new Node.Capture(name, Valued(call))));
								_listed.Add((rule, name));
								break;
							}

							// A name on a joined string read as a part holds its pair, one per turn; the guard reads the texts.
							case Node.Capture(var named, Node.Call call) when pairNames.Contains(named) || HasPair(call):
							{
								var name = Unreserved("item" + reserved.Count, reserved);

								turn.Add(JoinPart.Held(name));
								rebuilt.Add(new Node.Capture(name, Paired(call) ?? new Node.Call(TextPair(rule, call), [])));
								renamed.Add((named, name, false, true));
								break;
							}

							case Node.Capture(var named, Node.Call call):
								turn.Add(JoinPart.Held(named));
								rebuilt.Add(new Node.Capture(named, Valued(call)));
								break;

							// Trivia between the pieces of a turn, and between one turn and the next, gives its text: a value per
							// turn, as every other piece of the turn.
							case Node.Call call when PieceOf(rule, call, empty) == Piece.Nothing:
							{
								var name = Unreserved("item" + reserved.Count, reserved);

								turn.Add(JoinPart.Between(name));
								rebuilt.Add(new Node.Capture(name, new Node.Call(SeamRule(call.Rule, rule), [])));
								break;
							}

							case Node.Call call when !Silent(call):
							{
								var name = Unreserved("item" + reserved.Count, reserved);

								turn.Add(JoinPart.Held(name));
								rebuilt.Add(new Node.Capture(name, PairOf(call) ?? Valued(call)));
								break;
							}

							default:
								rebuilt.Add(piece);
								break;
						}

					parts.Add(JoinPart.Turns(turn));

					return new WalkStep(Repeated(node, new Node.Repeat(new Node.Sequence(rebuilt), min, max)), false);
				}

				// A repetition whose turns hold a name a guard reads and are not read one way each is joined where it stands,
				// its pieces gathered in the order they were read.
				case Node.Repeat(var repeated, _, _) when repeated is not Node.Call && HoldsRead(repeated):
					return Gathered(node);

				case Node.Counted(var counted, _, _) when counted is not Node.Call && HoldsRead(counted):
					return Gathered(node);

				// A repetition of one call gives the value of each turn; of more, each turn is joined by a rule of its own.
				case Node.Repeat(var body, var min, var max):
					return Turned(Seamed(body, max is not 1), turn => Repeated(node, new Node.Repeat(turn, min, max)));

				case Node.Counted(var body, var min, var max):
					return Turned(Seamed(body, max is not CountBound.Items { Count: 0 or 1 }), turn => Placed(node, new Node.Counted(turn, min, max)));

				default:
					moved = true;

					return Held(Part(rule, node));
			}

			// The node as a capture of the alternative's own, which is the next part.
			WalkStep Held(Node held, bool inside = false)
			{
				var name = Unreserved("item" + reserved.Count, reserved);

				parts.Add(JoinPart.Held(name));

				if (!inside)
					return new WalkStep(new Node.Capture(name, held), false);

				// A capture binds tighter than a quantifier: inside the repetition, it holds each turn.
				return new WalkStep(held switch
				{
					Node.Repeat repeat   => Repeated(held, repeat with { Body = new Node.Capture(name, repeat.Body) }),
					Node.Counted counted => Placed(held, counted with { Body = new Node.Capture(name, counted.Body) }),
					_                    => new Node.Capture(name, held),
				}, false);
			}

			// Whether a node holds a name a guard of the rule reads.
			bool HoldsRead(Node body)
			{
				return NodeWalk.Descendants(body).OfType<Node.Capture>().Any(capture => read.Contains(capture.Name));
			}

			// A repetition joined where it stands: every piece it reads is made a string captured in its place, and the pieces
			// are gathered into one sequence in the order they were read, which is one part of the join. Nothing moves to a
			// rule of its own, and a name the author wrote holds what it held, where the guard reads it: one on what hands its
			// text on is the text of the string it is made a name of, one on a built string is that string.
			WalkStep Gathered(Node repeated)
			{
				var group = new List<string>();
				var made  = new List<string>();
				var first = (string?)null;

				// Where a piece is a joined string read as a part, every piece is gathered as a pair, so that the part's trivia
				// after its last piece is the join's: a piece of text is its text and nothing after it, trivia nothing and itself.
				// So is every piece where the string reads trivia: over tokens a piece hands on the input after its last token,
				// which is the text between two turns read in more than one way, as between the turns of a rule of their own.
				var pairs = _trivia.ContainsKey(rule) || NodeWalk.Descendants(repeated).OfType<Node.Call>().Any(call => Paired(call) is not null);

				Walk(repeated, Gather, out var rewritten);

				if (group.Count > 0)
				{
					// The seam a turn begins with is gathered with the turn's pieces: the first turn's stands before every piece
					// the repetition gathers, and is trivia between them and what the string read before.
					var turn  = repeated switch { Node.Repeat(var body, _, _) => body, Node.Counted(var body, _, _) => body, _ => null };
					var leads = turn is Node.Sequence(var pieces) && pieces.Count > 0 && pieces[0] is Node.Call seam && PieceOf(rule, seam, empty) == Piece.Nothing;

					parts.Add(JoinPart.Held(first ?? group[0]) with { Leads = leads });

					if (first is not null)
						(_gatheredJoins.TryGetValue(rule, out var groups) ? groups : _gatheredJoins[rule] = []).Add((first, group, made));
				}

				return new WalkStep(rewritten, false);

				WalkStep? Gather(Node node)
				{
					switch (node)
					{
						// Trivia read in the repetition is the text between the pieces gathered around it.
						case Node.Call call when PieceOf(rule, call, empty) == Piece.Nothing:
							return new WalkStep(Taken(new Node.Call(SeamRule(call.Rule, rule, pairs), [])), false);

						case Node.Call(var called, _) when _bodies.TryGetValue(called, out var reads) && ReadsNothing(reads):
						case Node.Call call when Silent(call):
						case Node.Lookahead or Node.Guard or Node.Condition or Node.Behind or Node.Glue or Node.Empty or Node.Reading:
						case Node.Repeat(_, _, 0):
						case Node.Counted(_, _, CountBound.Items(0)):
							return new WalkStep(node, false);

						case Node.Sequence or Node.Choice or Node.Repeat or Node.Counted or Node.Marked or Node.Atomic or Node.Bind or Node.Block:
							return null;

						// A terminal is the text it matched.
						case var _ when node is not (Node.Call or Node.Same or Node.Capture) && !node.Children.Any():
							return new WalkStep(Taken(new Node.Call(MatchedRule(rule, node), [])), false);

						case Node.Call call when PieceOf(rule, call, empty) is Piece.Text or Piece.Built or Piece.Char or Piece.Through:
							return new WalkStep(Taken(Stringed(call)), false);

						// A name on a call that hands its text on holds that text: it is made a name of the string the call is
						// read as. A name on a built string is that string, one of the gathered pieces as it stands.
						case Node.Capture(var named, Node.Call call) when HandsText(call):
							return new WalkStep(new Node.Capture(named, Taken(Stringed(call))), false);

						// In pairs, the name holds the pair under a name of the compiler's, and a guard reads its text.
						case Node.Capture(var named, Node.Call call) when PieceOf(rule, call, empty) == Piece.Built && pairs:
						{
							var name = Unreserved("item" + reserved.Count, reserved);

							group.Add(name);
							renamed.Add((named, name, false, true));

							return new WalkStep(new Node.Capture(name, Pairing(call)), false);
						}

						case Node.Capture(var named, Node.Call call) when PieceOf(rule, call, empty) == Piece.Built:
							group.Add(named);

							return new WalkStep(node, false);

						// A name on a group holds its text; what the group reads is gathered inside it.
						case Node.Capture(_, var held) when held is not Node.Call:
							return null;

						default:
							unreachable ??= read.First(HoldsReadName);

							return new WalkStep(node, false);
					}
				}

				// A piece of the join, as a capture of its own gathered with the others.
				Node Taken(Node.Call call)
				{
					var name = Unreserved("item" + reserved.Count, reserved);

					first ??= name;
					group.Add(name);
					made.Add(name);
					_listed.Add((rule, name));

					return new Node.Capture(name, pairs && !_paired.Contains(call.Rule) ? Pairing(call) : call);
				}

				// A piece as a pair: the pair of a joined string, or a string and nothing after it.
				Node.Call Pairing(Node.Call call)
				{
					return Paired(call) ?? new Node.Call(TextPair(rule, call), []);
				}

				bool HoldsReadName(string name)
				{
					return NodeWalk.Descendants(repeated).OfType<Node.Capture>().Any(capture => capture.Name == name);
				}
			}

			// Whether a name on a call holds its text rather than a value of it.
			bool HandsText(Node.Call call)
			{
				return PieceOf(rule, call, empty) switch
				{
					Piece.Text    => true,
					Piece.Through => !BuildsValue(call.Rule),
					_             => false,
				};
			}

			// A call as a string: what it is where it is one, the string a character makes, the text or the string read
			// through otherwise.
			Node.Call Stringed(Node.Call call)
			{
				return PieceOf(rule, call, empty) switch
				{
					Piece.Built => call,
					Piece.Char  => new Node.Call(CharRule(call.Rule), call.Arguments),
					_           => (Node.Call)Valued(call),
				};
			}

			// Whether a turn holds a name a guard of the rule reads, one turn at a time.
			bool Kept(IReadOnlyList<Node> pieces)
			{
				return pieces.Any(piece => piece is Node.Capture(var named, _) && read.Contains(named)) &&
					pieces.Any(piece => piece is Node.Capture or Node.Call && !(piece is Node.Call call && Silent(call)));
			}

			// What a turn joined where it stands may hold: fixed text, a call, a name on a call, and what gives nothing.
			bool InTurn(Node piece)
			{
				return piece is Node.Literal { IgnoreCase: false } or Node.Call or Node.Capture(_, Node.Call) or Node.Lookahead or Node.Guard or
					Node.Condition or Node.Behind or Node.Glue or Node.Empty or Node.Reading;
			}

			// A call that gives nothing: trivia, or what reads nothing.
			bool Silent(Node.Call call)
			{
				return PieceOf(rule, call, empty) == Piece.Nothing || _bodies.TryGetValue(call.Rule, out var called) && ReadsNothing(called);
			}

			// A call as a value of its own: a string that is its own text through the rule that hands its text on, an
			// untyped rule read in place.
			Node Valued(Node.Call call)
			{
				return ReadThrough(call.Rule) ? new Node.Call(ThroughRule(call.Rule), call.Arguments)
					: _extents.ContainsKey(call.Rule) || ValueTypeOf(call.Rule) is null ? new Node.Call(TextRule(call.Rule, rule), call.Arguments)
					: call;
			}

			// The turns of a repetition. The seam a turn begins with, woven between turns or spacing a list (SpaceLists), is
			// the rule's own, a capture of it per turn beside the turn's value: it gives its text between two pieces as every
			// other seam of the rule does, whichever turns they stand in, and the rule a turn is given holds no seam at its edge.
			WalkStep Turned(Node body, Func<Node, Node> repeated)
			{
				if (body is Node.Sequence(var pieces) && pieces.Count > 1 && pieces[0] is Node.Call call &&
					PieceOf(rule, call, empty) == Piece.Nothing)
				{
					var seam = Unreserved("item" + reserved.Count, reserved);
					var item = Unreserved("item" + reserved.Count, reserved);
					var rest = pieces.Count == 2 ? pieces[1] : new Node.Sequence([.. pieces.Skip(1)]);

					parts.Add(JoinPart.Turns([JoinPart.Between(seam), JoinPart.Held(item)]));
					_listed.Add((rule, item));

					// What a turn reads is a value of its own, one per turn: a string, a character, or a rule that joins it.
					var turn = rest is Node.Call one ? PairOf(one) ?? Valued(one) : Turn(rest);

					return new WalkStep(repeated(new Node.Sequence([new Node.Capture(seam, new Node.Call(SeamRule(call.Rule, rule), [])), new Node.Capture(item, turn)])), false);
				}

				return Held(repeated(Turn(body)), inside: true);
			}

			// The turn of a list, with the seam it is spaced by read first in it. A choice is not spaced between its turns, here as
			// in any other rule: what a rule reads does not depend on what reads its value.
			Node Seamed(Node body, bool many)
			{
				return many && _trivia.TryGetValue(rule, out var seam) && Listed(body) ? new Node.Sequence([seam, body]) : body;
			}

			// What one turn reads: the call it is, or a rule of its own that joins it.
			Node Turn(Node body)
			{
				if (body is Node.Call call)
					return PairOf(call) ?? body;

				moved = true;

				unreachable ??= NodeWalk.Descendants(body).OfType<Node.Capture>().FirstOrDefault(capture => read.Contains(capture.Name))?.Name;

				return Part(rule, body);
			}
		}

		// Whether a node holds a piece that is not its own text, read through what it calls.
		bool Joins(Node node)
		{
			return CallsIn(node).Any(call => PieceOf(rule, call, empty) switch
			{
				Piece.Built or Piece.Char => true,
				Piece.Through => _ruleValues.TryGetValue(call.Rule, out var through) ? through.Source == ValueSource.Joined : JoinedThrough(call.Rule),
				_ => false,
			});
		}
	}

	/// <summary>
	/// The guards, conditions and switches of a node with the names that became pairs read as the pairs' texts
	/// (<see cref="ITargetLanguage.ReadingFirstParts"/>).
	/// </summary>
	Node ReadingPairs(Node node, IReadOnlyList<(string Name, string Pair, bool Optional, bool Many)> renamed)
	{
		return Visit(node);

		string Rewritten(string text)
		{
			var names = renamed.Where(one => CodeReads(text, one.Name)).ToList();

			return names.Count > 0 ? _language.ReadingFirstParts(text, names) : text;
		}

		Test Tested(Test test)
		{
			return test switch
			{
				Test.Runs runs when Rewritten(runs.Text) is var text && text != runs.Text => runs with { Text = text, Written = runs.Written ?? runs.Text },
				Test.All(var items)         => new Test.All([.. items.Select(Tested)]),
				Test.Any(var items)         => new Test.Any([.. items.Select(Tested)]),
				_                           => test,
			};
		}

		Node Visit(Node one)
		{
			// Follows the nesting of the body, as deep as the grammar writes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Visit(one));

			switch (one)
			{
				case Node.Guard guard when Rewritten(guard.Text) is var text && text != guard.Text:
					return guard with { Text = text, Written = guard.Written ?? guard.Text };

				case Node.Condition condition:
					return condition with { Test = Tested(condition.Test) };

				case Node.Sequence(var items):
					return new Node.Sequence([.. items.Select(Visit)]);

				case Node.Choice choice:
				{
					var selected = choice.Selection is { } selection
						? choice with { Selection = selection with { Selector = (Node.Guard)Visit(selection.Selector) } }
						: choice;

					return selected.Rebuild([.. choice.Nodes.Select(Visit)]);
				}

				case Node.Repeat repeat:
					return Repeated(one, repeat with { Body = Visit(repeat.Body) });

				case Node.Counted counted:
					return Placed(one, counted with { Body = Visit(counted.Body) });

				case Node.Atomic(var body):
					return new Node.Atomic(Visit(body));

				case Node.Marked(var body, var text):
					return new Node.Marked(Visit(body), text);

				case Node.Capture(var name, var held):
					return new Node.Capture(name, Visit(held));

				case Node.Construct construct:
					return construct with { Body = Visit(construct.Body) };

				case Node.Lookahead lookahead:
					return lookahead with { Body = Visit(lookahead.Body) };

				// A role pattern holds no guard (it reads no value), so only the opener and the body are rewritten.
				case Node.Block block:
					return block with { Opener = Visit(block.Opener), Body = Visit(block.Body) };

				default:
					return one;
			}
		}
	}

	/// <summary>Whether an untyped rule a string reads through holds a piece that is not its text, as the decision found.</summary>
	bool JoinedThrough(RuleSymbol rule)
	{
		return _joinedThrough.Contains(rule);
	}

	/// <summary>The strings and the untyped rules they read through that are not their own text, as the decision found them.</summary>
	HashSet<RuleSymbol> _joinedThrough = [];

	/// <summary>
	/// The string rule that reads an untyped rule in place, made once per rule it reads: as a string where a name or a gathering
	/// holds it, and as a <see cref="JoinedPair"/> where it is a part of the string that reads it.
	/// </summary>
	RuleSymbol ThroughRule(RuleSymbol read, bool paired = false)
	{
		var those = paired ? _pairedThrough : _readThrough;

		if (those.TryGetValue(read, out var made))
			return made;

		made = Synthetic(
			read, read.Name + (paired ? "_Joined" : "_Text"), _bodies[read], paired ? JoinedPair : _language.Spelling(KnownType.Text),
			ValueSource.Joined);

		those[read] = made;

		if (paired)
			_paired.Add(made);

		return made;
	}

	/// <summary>The rules made to read an untyped rule in place as a part of a string, by the rule they read.</summary>
	readonly Dictionary<RuleSymbol, RuleSymbol> _pairedThrough = [];

	/// <summary>
	/// A rule of its own for a part of a string that is joined from more than one reading: a <see cref="JoinedPair"/> where the
	/// string reads trivia, which the part may read after its last piece.
	/// </summary>
	RuleSymbol PartRule(RuleSymbol owner, Node node)
	{
		var paired = _trivia.ContainsKey(owner);
		var made   = Synthetic(owner, owner.Name + "_Part" + ++_parts, node, paired ? JoinedPair : _language.Spelling(KnownType.Text), ValueSource.Joined);

		_joinParts.Add(made);

		if (paired)
			_paired.Add(made);

		return made;
	}

	/// <summary>
	/// The value of a joined string read as a part of another: its text, and the trivia it read after its last piece, which
	/// it gives nothing for at its own edge and which is its caller's to give where a piece of the caller's follows. Over
	/// characters that trivia is inside the part's own reading, where the caller cannot see it; over tokens it is the input
	/// between the part's last token and the next one.
	/// </summary>
	string JoinedPair => _language.PairOf(_language.Spelling(KnownType.Text), _language.Spelling(KnownType.Text));

	/// <summary>The rules whose value is a <see cref="JoinedPair"/>.</summary>
	readonly HashSet<RuleSymbol> _paired = [];

	/// <summary>The rule made to join a string another string reads as a part, by the string: its body, as a pair.</summary>
	readonly Dictionary<RuleSymbol, RuleSymbol> _pairs = [];

	/// <summary>
	/// Every joined string that reads trivia and that another joined string reads, made a pair of its own
	/// (<see cref="JoinedPair"/>) that the string is the text of: a call that is a part reads the pair, and the trivia after
	/// its last piece is the caller's.
	/// </summary>
	void Pair()
	{
		var joined = _rules.Where(rule => _ruleValues.TryGetValue(rule, out var value) && value.Source == ValueSource.Joined).ToList();

		// What a joined string reads, an untyped rule it reads in place followed into, as far as that goes. A template is read
		// as the instance its call names; a call that still hands arguments over is read as it stands.
		var read    = new HashSet<RuleSymbol>();
		var handed  = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>(joined);
		var seen    = new HashSet<RuleSymbol>();

		while (pending.Count > 0)
		{
			var reader = pending.Pop();

			if (!seen.Add(reader) || !_bodies.TryGetValue(reader, out var body))
				continue;

			foreach (var call in CallsIn(body))
			{
				read.Add(call.Rule);

				if (call.Arguments.Count > 0)
					handed.Add(call.Rule);

				if (ReadThrough(call.Rule))
					pending.Push(call.Rule);
			}
		}

		foreach (var rule in joined)
		{
			if (!read.Contains(rule) || handed.Contains(rule) || !_trivia.ContainsKey(rule))
				continue;

			var pair = Synthetic(rule, rule.Name + "_Joined", _bodies[rule], JoinedPair, ValueSource.Joined);

			_paired.Add(pair);
			_pairs[rule]      = pair;
			_bodies[rule]     = new Node.Construct(new Node.Capture("joined", new Node.Call(pair, [])), new Construction.Expression("joined.Item1"));
			_ruleValues[rule] = _ruleValues[rule] with { Source = ValueSource.Explicit };
		}
	}

	/// <summary>
	/// A call as a part of a joined string: the pair it is read as where it has one, or the rule that reads an untyped rule in
	/// place; null where it is read as it stands. Where the rule reads no trivia there is none after its last piece either.
	/// </summary>
	Node.Call? PairOf(Node.Call call)
	{
		if (ReadThrough(call.Rule))
			return new Node.Call(ThroughRule(call.Rule, paired: _trivia.ContainsKey(call.Rule)), call.Arguments);

		return _pairs.TryGetValue(call.Rule, out var pair) ? new Node.Call(pair, call.Arguments) : null;
	}

	/// <summary>The rules <see cref="PartRule"/> made.</summary>
	readonly HashSet<RuleSymbol> _joinParts = [];

	/// <summary>The captures of trivia a joined string gives the text of, by rule (<see cref="ResultMember.Seam"/>).</summary>
	readonly HashSet<(RuleSymbol Rule, string Name)> _seamCaptures = [];

	/// <summary>The captures of a piece a seam follows, for that seam over tokens, by rule (<see cref="ResultMember.Trails"/>).</summary>
	readonly HashSet<(RuleSymbol Rule, string Name)> _trailCaptures = [];

	/// <summary>The string rules made to hand on the text of a trivia, by the trivia.</summary>
	readonly Dictionary<RuleSymbol, RuleSymbol> _seamRules = [];

	/// <summary>
	/// A string rule that reads a trivia and is the text it read, for a seam a joined string reads once per turn: a value per
	/// turn, where a capture of the text would be the text of every turn at once.
	/// </summary>
	RuleSymbol SeamRule(RuleSymbol trivia, RuleSymbol owner, bool paired = false)
	{
		var those = paired ? _pairedSeamRules : _seamRules;

		if (those.TryGetValue(trivia, out var made))
			return made;

		// As a pair the trivia is no text, and stands after it (JoinedPair).
		made = Synthetic(
			trivia.Declaration is null ? owner : trivia, trivia.Name + (paired ? "_SeamPair" : "_Seam"),
			new Node.Construct(
				new Node.Capture("seam", new Node.Call(trivia, [])),
				new Construction.Expression(paired ? _language.PairValue(null, "seam.ToString()") : "seam.ToString()")),
			paired ? JoinedPair : _language.Spelling(KnownType.Text), ValueSource.Explicit);

		those[trivia] = made;
		_seamCaptures.Add((made, "seam"));

		if (paired)
			_paired.Add(made);

		return made;
	}

	/// <summary>The rules <see cref="SeamRule"/> made as pairs, by the trivia.</summary>
	readonly Dictionary<RuleSymbol, RuleSymbol> _pairedSeamRules = [];

	/// <summary>A rule that reads a piece of text and is the pair of that text and nothing after it, made once per piece.</summary>
	RuleSymbol TextPair(RuleSymbol owner, Node.Call call)
	{
		var key = (owner, call.ToString());

		if (_textPairs.TryGetValue(key, out var made))
			return made;

		// Over tokens the input after the piece's last token stands after it (ResultMember.Trails); over characters nothing.
		made = Synthetic(
			call.Rule.Declaration is null || call.Arguments.Count > 0 ? owner : call.Rule, call.Rule.Name + "_Pair",
			new Node.Construct(
				new Node.Capture("after", new Node.Capture("text", call)), new Construction.Expression(_language.PairValue("text", "after.ToString()"))),
			JoinedPair, ValueSource.Explicit);

		_textPairs[key] = made;
		_paired.Add(made);
		_plainPairs.Add(made);
		_trailCaptures.Add((made, "after"));

		return made;
	}

	readonly Dictionary<(RuleSymbol, string), RuleSymbol> _textPairs = [];

	/// <summary>
	/// The pairs of a piece that is no joined string (<see cref="TextPair"/>): a seam after one gives its text as after the
	/// piece itself.
	/// </summary>
	readonly HashSet<RuleSymbol> _plainPairs = [];

	/// <summary>
	/// The pieces of a repetition a string joins where it stands, by rule: the member that gathers them, named by the first
	/// of them, and the captures it gathers in the order they were read.
	/// </summary>
	readonly Dictionary<RuleSymbol, List<(string Name, List<string> Captures, List<string> Made)>> _gatheredJoins = [];

	/// <summary>The rules made to hand on the text a terminal matched as a string, by the rule and the terminal as written.</summary>
	readonly Dictionary<(RuleSymbol, string), RuleSymbol> _matchedTexts = [];

	/// <summary>The rules made to hand on a character as a string, by the rule that builds it.</summary>
	readonly Dictionary<RuleSymbol, RuleSymbol> _charTexts = [];

	/// <summary>A string rule that reads a terminal and is the text it matched, for a piece gathered with others.</summary>
	RuleSymbol MatchedRule(RuleSymbol owner, Node terminal)
	{
		var key = (owner, terminal.ToString());

		if (!_matchedTexts.TryGetValue(key, out var made))
			_matchedTexts[key] = made = Synthetic(
				owner, owner.Name + "_Matched", new Node.Construct(terminal, new Construction.Expression("parserText.ToString()")),
				_language.Spelling(KnownType.Text), ValueSource.Explicit);

		return made;
	}

	/// <summary>A string rule that reads a character's rule and is that character, for a piece gathered with strings.</summary>
	RuleSymbol CharRule(RuleSymbol character)
	{
		if (!_charTexts.TryGetValue(character, out var made))
			_charTexts[character] = made = Synthetic(
				character, character.Name + "_String",
				new Node.Construct(new Node.Capture("character", new Node.Call(character, [])), new Construction.Expression("character.ToString()")),
				_language.Spelling(KnownType.Text), ValueSource.Explicit);

		return made;
	}

	Node Part(RuleSymbol owner, Node node)
	{
		return new Node.Call(PartRule(owner, node), []);
	}

	/// <summary>Whether a node binds a text or reads one again: <c>$q:</c>, <c>$q</c>, <c>#q</c>.</summary>
	static bool Bound(Node node)
	{
		return NodeWalk.Descendants(node).Any(static one =>
			one is Node.Bind or Node.Same || one is Node.Counted(_, var min, var max) && (min is CountBound.Length || max is CountBound.Length));
	}

	/// <summary>The rules <see cref="Synthetic"/> made.</summary>
	readonly HashSet<RuleSymbol> _made = [];

	/// <summary>
	/// A rule the compiler makes for a part of another, of the type and with the value given; added where the rules are being
	/// realised, so that it is realised in turn.
	/// </summary>
	RuleSymbol Synthetic(RuleSymbol from, string stem, Node body, string type, ValueSource source)
	{
		var name = stem;

		while (_rules.Exists(rule => rule.Namespace == from.Namespace && rule.Name == name))
			name += "_";

		// The declaration it was made from, under that rule's name, so that it is named what that rule is named wherever a
		// name is told: a refusal, a recovery, a trace.
		var declaration = from.Declaration! with
		{
			Params = [],
			Type   = new TypeRef(true, type, false, from.Declaration!.At),
			OnFail = null,
		};
		var made = new RuleSymbol(name, from.Namespace, declaration);

		_made.Add(made);
		_rules.Add(made);
		_bodies[made]     = body;
		_types[made]      = type;
		_nullable[made]   = FirstSets.Nullable(body, _ruleIsNullable);
		_ruleValues[made] = new RuleValue(source, type);

		if (_trivia.TryGetValue(from, out var trivia))
			_trivia[made] = trivia;

		return made;
	}

	/// <summary>A string rule that reads a piece of another type: the piece has no text to join.</summary>
	string NonTextMessage(RuleSymbol rule, Node.Call piece)
	{
		var type = ValueTypeOf(piece.Rule);

		return $"'{rule.Name}' is a string, which is the join of its pieces, and '{piece.Rule.Name}' is " +
			(type is null ? "a rule whose value is no text" : $"'{type}'") +
			$", which has no text to join (§4.1). Build the value with '=>', as in '<' & n: {piece.Rule.Declaration?.Name ?? piece.Rule.Name} & '>' => @(\"<\" + n + \">\").";
	}

	/// <summary>An array none of whose calls gives an element.</summary>
	string SequenceMessage(RuleSymbol rule, string element)
	{
		return $"'{rule.Name}' declares its result as a sequence of '{element}', and no call it reads gives one: every part " +
			$"either has no value or a value that is not a '{element}' (§4.1). Call a rule of that type, or build the array with '=>'.";
	}

	/// <summary>A rule of another type whose value nothing says, with the alternatives that leave it unsaid.</summary>
	string ValueMessage(RuleSymbol rule, string type, bool recursive, List<string> unsaid, bool named, HashSet<string> names)
	{
		var list  = string.Join(", ", names);
		var built = AbsentOf(type) ?? type;

		// The names build the value on some alternatives and the rest name none of them.
		if (named && unsaid.Count > 0 && Fill(built, [.. names]) is { } fill)
			return $"'{rule.Name}' is built by '{Shown(fill)}' from its names, and {string.Join("; ", unsaid)}. Write '=> …' on " +
				"every alternative, or name the parts there too.";

		var why = unsaid.Count > 0 ? string.Join("; ", unsaid) + "." : "";

		if (named)
			why += (why.Length > 0 ? " " : "") + $"No constructor of '{built}' has every parameter covered by its names ({list}), " +
				"or two are covered equally, and they set none of its settable properties.";

		return recursive
			? $"'{rule.Name}' is left-recursive and declares '{type}', and which value a step hands on is not said: {why} " +
				"Write '=> …' on each alternative."
			: $"'{rule.Name}' declares '{type}' and does not say how to build it: {why} Only a string or a span is what the rule " +
				$"matched (§4.1). Write '=> …' on each alternative, or leave one unnamed call of '{built}' on every route" +
				(built == type ? "." : ", or none on a route that is null.");

		string Shown(Construction construction)
		{
			return construction switch
			{
				Construction.Constructor(var order, _) => $"{built}({string.Join(", ", order)})",
				Construction.Initializer(var bindings) => $"{built} {{ {string.Join(", ", bindings.Select(static one => one.Property))} }}",
				_ => built,
			};
		}
	}
}
