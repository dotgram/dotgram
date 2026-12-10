using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RegexEt;

// What RegexParser decides with the whole pattern in view: group numbers (its CountCaptures
// pre-pass), back references against octal escapes, `(?(name)…)`, and the meaning of every
// piece under the options in force where it stands.
public sealed class Resolver
{
	readonly HashSet<int>            _slots      = [0];
	readonly Dictionary<string, int> _names      = new(StringComparer.Ordinal);
	readonly List<string>            _nameOrder  = [];
	int                              _autoNumber = 1;

	public static ResolvedPattern Parse(string pattern, RegexOptions options)
	{
		var x     = (options & RegexOptions.IgnorePatternWhitespace) != 0;
		var match = x ? RegexSyntax.TryParsePatternX(pattern) : RegexSyntax.TryParsePatternPlain(pattern);

		if (!match.IsSuccess)
			throw new PatternException($"Invalid pattern at {match.Position}: {match.Error}");

		var resolver = new Resolver();

		resolver.Count(match.Value, options);
		resolver.AssignNames();

		var root    = resolver.Sequence(match.Value, options, conditionBody: false);
		var numbers = new List<int>(resolver._slots);

		numbers.Sort();

		return new ResolvedPattern(root, numbers.ToArray(), resolver._names);
	}

	// ---- numbering --------------------------------------------------------------------------

	static RegexOptions Apply(string flags, RegexOptions options)
	{
		var on = true;

		foreach (var c in flags)
		{
			var option = char.ToLowerInvariant(c) switch
			{
				'i' => RegexOptions.IgnoreCase,
				'm' => RegexOptions.Multiline,
				'n' => RegexOptions.ExplicitCapture,
				's' => RegexOptions.Singleline,
				'x' => RegexOptions.IgnorePatternWhitespace,
				'-' => (RegexOptions)(-1),
				_   => (RegexOptions)(-2),
			};

			if (option == (RegexOptions)(-1))
				on = false;
			else if (option == (RegexOptions)(-2))
				on = true;
			else if (on)
				options |= option;
			else
				options &= ~option;
		}

		return options;
	}

	void Count(Piece[] body, RegexOptions options)
	{
		foreach (var piece in body)
		{
			switch (piece)
			{
				case OptionSet set:
					options = Apply(set.Flags, options);
					break;
				case Quantified quantified:
					Count([quantified.Atom], options);
					break;
				case GroupPiece group:
					CountGroup(group, options);
					break;
				case ConditionPiece condition:
					if (condition.Test.Group != null)
						Count(condition.Test.Group.Body, options);

					Count(condition.Body, options);
					break;
			}
		}
	}

	void CountGroup(GroupPiece group, RegexOptions options)
	{
		switch (group.Kind)
		{
			case GroupKind.Capture:
				if ((options & RegexOptions.ExplicitCapture) == 0)
					_slots.Add(_autoNumber++);

				break;
			case GroupKind.Named:
				var name = group.Name!;
				var dash = name.IndexOf('-', StringComparison.Ordinal);
				var own  = dash < 0 ? name : name.Substring(0, dash);

				if (own.Length > 0 && own[0] != '0')
				{
					if (char.IsAsciiDigit(own[0]))
					{
						if (int.TryParse(own, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
							_slots.Add(number);
					}
					else if (!_nameOrder.Contains(own))
						_nameOrder.Add(own);
				}

				break;
			case GroupKind.Options:
				options = Apply(group.Name!, options);
				break;
		}

		Count(group.Body, options);
	}

	void AssignNames()
	{
		foreach (var name in _nameOrder)
		{
			while (_slots.Contains(_autoNumber))
				_autoNumber++;

			_names[name] = _autoNumber;
			_slots.Add(_autoNumber);
			_autoNumber++;
		}
	}

	// ---- meaning ----------------------------------------------------------------------------

	static int Decimal(string digits)
	{
		if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
			throw new PatternException("Number out of range.");

		return value;
	}

	int Slot(string reference)
	{
		if (char.IsAsciiDigit(reference[0]))
		{
			var number = Decimal(reference);

			if (!_slots.Contains(number))
				throw new PatternException($"Reference to undefined group number {number}.");

			return number;
		}

		if (!_names.TryGetValue(reference, out var slot))
			throw new PatternException($"Reference to undefined group name '{reference}'.");

		return slot;
	}

	// A group's run of pieces: alternatives split at `|`, an option set acting on the rest.
	Node Sequence(Piece[] body, RegexOptions options, bool conditionBody)
	{
		var branches = new List<Node>();
		var items    = new List<Node>();

		foreach (var piece in body)
		{
			switch (piece)
			{
				case Bar:
					branches.Add(Concat(items));
					items = [];
					break;
				case OptionSet set:
					if (conditionBody)
						throw new PatternException("Options are not allowed in an expression condition.");

					options = Apply(set.Flags, options);
					break;
				default:
					if (conditionBody && IsOptionGroup(piece))
						throw new PatternException("Options are not allowed in an expression condition.");

					AddPiece(items, piece, options);
					break;
			}
		}

		branches.Add(Concat(items));

		return branches.Count == 1 ? branches[0] : new AlternateNode(branches.ToArray());
	}

	static bool IsOptionGroup(Piece piece)
	{
		if (piece is Quantified quantified)
			piece = quantified.Atom;

		return piece is GroupPiece { Kind: GroupKind.Options };
	}

	static Node Concat(List<Node> items)
	{
		return items.Count switch
		{
			0 => EmptyNode.Instance,
			1 => items[0],
			_ => new ConcatNode(items.ToArray()),
		};
	}

	void AddPiece(List<Node> items, Piece piece, RegexOptions options)
	{
		if (piece is Quantified quantified)
		{
			var (min, max) = Bounds(quantified.Quant.Text);
			var start      = items.Count;

			AddPiece(items, quantified.Atom, options);

			// A number escape read as an octal escape and digits: the quantifier takes the last.
			var last = items[items.Count - 1];

			items[items.Count - 1] = new LoopNode(last, min, max, quantified.Quant.Lazy);

			_ = start;

			return;
		}

		switch (piece)
		{
			case NumberEscape number:
				AddNumberEscape(items, number.Digits, options);
				return;
			default:
				items.Add(Atom(piece, options));
				return;
		}
	}

	static (int Min, int Max) Bounds(string text)
	{
		switch (text)
		{
			case "*": return (0, int.MaxValue);
			case "+": return (1, int.MaxValue);
			case "?": return (0, 1);
		}

		var inner = text.Substring(1, text.Length - 2);
		var comma = inner.IndexOf(',', StringComparison.Ordinal);

		if (comma < 0)
		{
			var n = Decimal(inner);

			return (n, n);
		}

		var min = Decimal(inner.Substring(0, comma));
		var max = comma == inner.Length - 1 ? int.MaxValue : Decimal(inner.Substring(comma + 1));

		if (min > max)
			throw new PatternException("Illegal {x,y} with x > y.");

		return (min, max);
	}

	// `\nn`: a back reference if that group exists; else, past 9, an octal escape of at most
	// three digits followed by the rest as characters.
	void AddNumberEscape(List<Node> items, string digits, RegexOptions options)
	{
		var number = Decimal(digits);

		if (_slots.Contains(number))
		{
			items.Add(new BackReferenceNode(number, (options & RegexOptions.IgnoreCase) != 0));

			return;
		}

		if (number <= 9)
			throw new PatternException($"Reference to undefined group number {number}.");

		if (digits[0] > '7')
			throw new PatternException("Unrecognized escape sequence.");

		var length = 1;

		while (length < 3 && length < digits.Length && digits[length] <= '7')
			length++;

		items.Add(Char(Build.Octal(digits.Substring(0, length)), options));

		for (var i = length; i < digits.Length; i++)
			items.Add(Char(digits[i], options));
	}

	static Node Char(char c, RegexOptions options)
	{
		var set = CharSet.Of(c);

		if ((options & RegexOptions.IgnoreCase) != 0)
			set.AddCaseEquivalences();

		return new SetNode(set);
	}

	Node Atom(Piece piece, RegexOptions options)
	{
		var ignoreCase = (options & RegexOptions.IgnoreCase) != 0;
		var multiline  = (options & RegexOptions.Multiline) != 0;

		switch (piece)
		{
			case Literal literal:
				return Char(literal.Value, options);
			case Dot:
				var dot = new CharSet();

				if ((options & RegexOptions.Singleline) != 0)
					dot.Negated = true;
				else
				{
					dot.AddRange('\n', '\n');
					dot.Negated = true;
				}

				return new SetNode(dot);
			case AnchorPiece anchor:
				return new AnchorNode(anchor.Kind switch
				{
					'^' => multiline ? AnchorKind.Bol : AnchorKind.Beginning,
					'$' => multiline ? AnchorKind.Eol : AnchorKind.EndZ,
					'A' => AnchorKind.Beginning,
					'Z' => AnchorKind.EndZ,
					'z' => AnchorKind.End,
					'G' => AnchorKind.Start,
					'b' => AnchorKind.Boundary,
					_   => AnchorKind.NonBoundary,
				});
			case Shorthand shorthand:
				var shortSet = new CharSet();

				CharClasses.AddShorthand(shortSet, shorthand.Kind);

				return new SetNode(shortSet);
			case Property property:
				var propSet = new CharSet();

				if (property.Name == "LuLlLt" || !CharClasses.TryAddProperty(propSet, property.Name, property.Negated, ignoreCase))
					throw new PatternException($"Unknown property '{property.Name}'.");

				if (ignoreCase)
					propSet.AddCaseEquivalences();

				return new SetNode(propSet);
			case NamedReference reference:
				return new BackReferenceNode(Slot(reference.Name), ignoreCase);
			case ClassPiece cls:
				return new SetNode(Class(cls.Value, ignoreCase));
			case GroupPiece group:
				return Group(group, options);
			case ConditionPiece condition:
				return Condition(condition, options);
			default:
				throw new InvalidOperationException(piece.GetType().Name);
		}
	}

	static CharSet Class(ClassSyntax syntax, bool ignoreCase)
	{
		var set = new CharSet { Negated = syntax.Negated };

		foreach (var item in syntax.Items)
		{
			switch (item)
			{
				case ClassChar c:
					set.AddRange(c.Value, c.Value);
					break;
				case ClassRange range:
					if (range.Low > range.High)
						throw new PatternException("Range in reverse order.");

					set.AddRange(range.Low, range.High);
					break;
				case ClassShorthand shorthand:
					CharClasses.AddShorthand(set, shorthand.Kind);
					break;
				case ClassProperty property:
					if (property.Name == "LuLlLt" || !CharClasses.TryAddProperty(set, property.Name, property.Negated, ignoreCase))
						throw new PatternException($"Unknown property '{property.Name}'.");

					break;
			}
		}

		if (ignoreCase)
			set.AddCaseEquivalences();

		if (syntax.Subtraction != null)
			set.Subtraction = Class(syntax.Subtraction, ignoreCase);

		return set;
	}

	Node Group(GroupPiece group, RegexOptions options)
	{
		switch (group.Kind)
		{
			case GroupKind.Capture:
				// RegexParser's _ignoreNextParen: after an expression condition begins, the next
				// plain `(` captures nothing and takes no number, although its pre-pass counted
				// one when that `(` was not the condition's own.
				if ((options & RegexOptions.ExplicitCapture) != 0 || _ignoreNextParen)
				{
					_ignoreNextParen = false;

					return Sequence(group.Body, options, false);
				}

				// Numbers are given in the order the pre-pass met the groups' openings.
				var number = _nextCapture++;

				return new CaptureNode(number, -1, Sequence(group.Body, options, false));
			case GroupKind.NonCapture:
				return Sequence(group.Body, options, false);
			case GroupKind.Options:
				return Sequence(group.Body, Apply(group.Name!, options), false);
			case GroupKind.Atomic:
				return new AtomicNode(Sequence(group.Body, options, false));
			case GroupKind.Lookahead:
				return new LookNode(Sequence(group.Body, options, false), false, false);
			case GroupKind.NegativeLookahead:
				return new LookNode(Sequence(group.Body, options, false), false, true);
			case GroupKind.Lookbehind:
				return new LookNode(Sequence(group.Body, options, false), true, false);
			case GroupKind.NegativeLookbehind:
				return new LookNode(Sequence(group.Body, options, false), true, true);
			default:
				return Named(group, options);
		}
	}

	int  _nextCapture = 1;
	bool _ignoreNextParen;

	Node Named(GroupPiece group, RegexOptions options)
	{
		var name  = group.Name!;
		var dash  = name.IndexOf('-', StringComparison.Ordinal);
		var own   = dash < 0 ? name : name.Substring(0, dash);
		var other = dash < 0 ? null : name.Substring(dash + 1);
		var slot  = -1;

		if (own.Length > 0)
		{
			if (char.IsAsciiDigit(own[0]))
			{
				slot = Decimal(own);

				if (slot == 0)
					throw new PatternException("Capture group number zero.");

				// The pre-pass skips a number written with a leading zero, so `(?<01>…)` names
				// group 1 only where group 1 exists anyway, and is no group of its own.
				if (!_slots.Contains(slot))
					slot = -1;
			}
			else
				slot = _names[own];
		}

		var uncapture = other == null ? -1 : Slot(other);

		if (slot < 0 && uncapture < 0)
			throw new PatternException("Invalid group name.");
		var body      = Sequence(group.Body, options, false);

		return new CaptureNode(slot, uncapture, body);
	}

	Node Condition(ConditionPiece condition, RegexOptions options)
	{
		var test = condition.Test;

		if (test.Number != null)
		{
			var number = Decimal(test.Number);

			if (!_slots.Contains(number))
				throw new PatternException($"Condition refers to undefined group {number}.");

			return Branches(condition.Body, options, false, branches => new ReferenceConditionNode(number, branches.Yes, branches.No));
		}

		if (test.Name != null && _names.TryGetValue(test.Name, out var slot))
			return Branches(condition.Body, options, false, branches => new ReferenceConditionNode(slot, branches.Yes, branches.No));

		Node testNode;

		if (test.Name == null)
			_ignoreNextParen = true;

		if (test.Name != null)
		{
			var literal = new List<Node>();

			foreach (var c in test.Name)
				literal.Add(Char(c, options));

			testNode = Concat(literal);
		}
		else
			testNode = Group(test.Group!, options);

		return Branches(condition.Body, options, true, branches => new ExpressionConditionNode(testNode, branches.Yes, branches.No));
	}

	Node Branches(Piece[] body, RegexOptions options, bool expression, Func<(Node Yes, Node No), Node> make)
	{
		var node = Sequence(body, options, expression);

		if (node is AlternateNode alternate)
		{
			if (alternate.Items.Length > 2)
				throw new PatternException("Too many | in (?()|).");

			return make((alternate.Items[0], alternate.Items[1]));
		}

		return make((node, EmptyNode.Instance));
	}
}
