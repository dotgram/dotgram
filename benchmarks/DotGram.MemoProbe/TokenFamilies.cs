using System.Text;

namespace TokenGate;

/// <summary>
/// A family of the gate: a grammar aimed at one ingredient of a key, inputs written by hand to reach it, a generator
/// of inputs biased to its shape, and the controls that leave the ingredient out.
/// </summary>
/// <param name="Name">What the rows are called.</param>
/// <param name="Aim">The ingredient, in a few words.</param>
/// <param name="Grammar">The grammar, over tokens.</param>
/// <param name="Host">C# members of the parser's class the grammar's constructions call.</param>
/// <param name="Witnesses">Inputs read before the random ones.</param>
/// <param name="Generate">An input biased to the family's shape.</param>
/// <param name="Controls">The controls aimed at the family: each has to find a difference on every carrier.</param>
/// <param name="Informational">Controls read for what they say, held to nothing.</param>
/// <param name="Sites">What to count in the design's parser to see that the ingredient is written there.</param>
/// <param name="Carriers">The carriers read; every one where null.</param>
/// <param name="Ladder">A ladder, read with no memo and with the design.</param>
sealed record Family(
	string Name,
	string Aim,
	string Grammar,
	string Host,
	string[] Witnesses,
	Func<Random, string> Generate,
	string[] Controls,
	string[] Informational,
	(string Label, string Marker)[] Sites,
	string[]? Carriers = null,
	LadderSpec? Ladder = null);

/// <summary>A ladder of inputs: how one is made from its size, the sizes read with no memo and with the design.</summary>
sealed record LadderSpec(Func<int, string> Make, int[] Plain, int[] Designed, double PlainLimitMs);

/// <summary>The families.</summary>
static class Families
{
	const string Head =
		"trivia = { (' ' | '\\t' | '\\r' | '\\n')* }\n\nnamespace Token\n{\n\ttrivia = none\n\n\tNumber = ['0'..'9']+\n}\n\n";

	internal static List<Family> All()
	{
		return [Unit(), Look(), Strength(), LookValue(), LookCell(), LookNest(), Looks(), Held(), RanOut()];
	}

	/// <summary>
	/// The unit in the key: a bracket read as a value, as a condition or as a pair, three alternatives of one rule
	/// entered at the token after the bracket; the first two are written as methods handed nothing (the last is read
	/// in place). The first fails there where the bracket holds a condition, and the second has to be read: with one
	/// bit for both, it is refused unread.
	/// </summary>
	static Family Unit()
	{
		const string grammar = Head + """
			Start : @string = c: Condition & eof => @(c)

			Condition : @string = l: Value & '=' & r: Value => @(l + "=" + r)

			Value : @string
				= n: Token.Number                       => @(n)
				| '(' & v: Value & ')'                  => @("(" + v + ")")
				| '(' & c: Condition & ')'              => @("[" + c + "]")
				| '(' & v: Value & ',' & w: Value & ')' => @("<" + v + "," + w + ">")

			parse Start
			""";

		return new Family(
			"unit",
			"the unit in a part bit's key",
			grammar,
			"",
			["(1=1)=1", "((1=1))=1", "(1=(2=2))=1", "(1=1=1)=1", "(1)=(2=2)", "((1)=1)=(1)", "(1=1", "((1=1)=1", "(1,2)=(1=2)", "((1,2)=1)=1"],
			random =>
			{
				var budget = new Budget(random.Next(4, 40));

				return Inputs.Shaped(random, UnitCondition(random, budget, random.Next(1, 7)), ["(", ")", "=", ",", "1", "2"]);
			},
			["sharedpart"],
			[],
			[("parts", "ways.PartBits[")]);
	}

	static List<string> UnitCondition(Random random, Budget budget, int depth)
	{
		var tokens = UnitValue(random, budget, depth);

		tokens.Add("=");
		tokens.AddRange(UnitValue(random, budget, depth));

		return tokens;
	}

	static List<string> UnitPair(Random random, Budget budget, int depth)
	{
		var tokens = UnitValue(random, budget, depth);

		tokens.Add(",");
		tokens.AddRange(UnitValue(random, budget, depth));

		return tokens;
	}

	static List<string> UnitValue(Random random, Budget budget, int depth)
	{
		var roll = random.Next(100);

		if (depth <= 0 || !budget.Take(3) || roll < 25)
			return [Inputs.Pick(random, "1", "2", "12")];

		var inside = roll < 50 ? UnitValue(random, budget, depth - 1) : roll < 80 ? UnitCondition(random, budget, depth - 1) : UnitPair(random, budget, depth - 1);

		inside.Insert(0, "(");
		inside.Add(")");

		return inside;
	}

	/// <summary>
	/// The class "while looking": a unit that fails inside a positive look, then read outside the look at the same
	/// token by the next alternative, where its refusal is the furthest and names what it expected. Written into
	/// the recorded class, the failure is served there and the refusal goes unsaid.
	/// </summary>
	static Family Look()
	{
		const string grammar = Head + """
			Start : @string
				= ?=(Y & '!') & y: Y & '!' & eof => @("bang " + y)
				| y: Y & eof                     => @(y)

			Y : @string
				= '(' & y: Y & ')' => @("(" + y + ")")
				| '[' & y: Y & ']' => @("[" + y + "]")
				| n: Token.Number  => @(n)

			parse Start
			""";

		return new Family(
			"look",
			"the class while looking",
			grammar,
			"",
			["((1]", "((1)]", "[(1)", "(1)!", "(1)", "((1)", "[[1]]!", "((1]!", "[(1]]"],
			random =>
			{
				var budget = new Budget(random.Next(2, 30));
				var tokens = Brackets(random, budget, random.Next(0, 9));

				if (random.Next(3) == 0)
					tokens.Add("!");

				return Inputs.Shaped(random, tokens, ["(", ")", "[", "]", "!", "1"]);
			},
			["lookasrecorded"],
			[],
			[("look-class", "ways.LookFail("), ("parts", "ways.PartBits[")]);
	}

	static List<string> Brackets(Random random, Budget budget, int depth)
	{
		if (depth <= 0 || !budget.Take(2))
			return [Inputs.Pick(random, "1", "2")];

		var inside = Brackets(random, budget, depth - 1);
		var square = random.Next(2) == 0;

		inside.Insert(0, square ? "[" : "(");
		inside.Add(square ? "]" : ")");

		return inside;
	}

	/// <summary>
	/// Strengths in a turn's key: a rule with binding powers, a ternary at the weakest, <c>+</c>, <c>&lt;</c> and a
	/// prefix. In <c>1 + 2 ? 3 : 4</c> the right operand of <c>+</c>, read at a strength above the ternary's, refuses
	/// the turn at <c>?</c>, at the very token where the outer loop then takes it. A turn's bit without the strength
	/// serves the inner refusal to the outer loop.
	/// </summary>
	static Family Strength()
	{
		const string grammar = Head + """
			Start : @string = e: E & eof => @(e)

			E : @string = c: E & '?' & a: E & ':' & b: E   >> 1 => @("(" + c + "?" + a + ":" + b + ")")
			            | l: E & '+' & r: E                << 2 => @("(" + l + "+" + r + ")")
			            | l: E & '<' & r: E                << 3 => @("(" + l + "<" + r + ")")
			            | '-' & v: E                       >> 4 => @("-" + v)
			            | '(' & v: E & ')'                      => @("[" + v + "]")
			            | n: Token.Number                       => @(n)

			parse Start
			""";

		return new Family(
			"strength",
			"the strength in a turn's key",
			grammar,
			"",
			["1 + 2 ? 3 : 4", "1 < 2 + 3 ? 4 : 5", "- 1 + 2 ? 3 : 4", "1 + 2 < 3 ? 4 : 5 + 6", "(1 + 2 ? 3 : 4) < 5", "1 < 2 < 3 + 4", "1 + 2 ? 3", "1 ? 2 + 3 : 4 < 5"],
			random =>
			{
				var budget = new Budget(random.Next(3, 30));

				return Inputs.Shaped(random, Expression(random, budget, random.Next(1, 5)), ["?", ":", "+", "<", "-", "(", ")", "1", "2"]);
			},
			["nostrength"],
			["nostrengthrule"],
			[("turns", "ways.TurnFailed("), ("rule-bits", "MemoFailed(pos")]);
	}

	static List<string> Expression(Random random, Budget budget, int depth)
	{
		var tokens = Operand(random, budget, depth);

		while (budget.Take(2) && random.Next(100) < 55)
		{
			var roll = random.Next(3);

			if (roll == 0 && depth > 0)
			{
				tokens.Add("?");
				tokens.AddRange(Expression(random, budget, depth - 1));
				tokens.Add(":");
			}
			else
			{
				tokens.Add(roll == 1 ? "+" : "<");
			}

			tokens.AddRange(Operand(random, budget, depth));
		}

		return tokens;
	}

	static List<string> Operand(Random random, Budget budget, int depth)
	{
		var roll = random.Next(100);

		if (roll < 15 && budget.Take(1))
		{
			var negated = Operand(random, budget, depth);

			negated.Insert(0, "-");

			return negated;
		}

		if (roll < 30 && depth > 0 && budget.Take(2))
		{
			var inside = Expression(random, budget, depth - 1);

			inside.Insert(0, "(");
			inside.Add(")");

			return inside;
		}

		return [Inputs.Pick(random, "1", "2", "3")];
	}

	/// <summary>
	/// A success inside a look whose value a guard asks (the Critic's <c>lv5.gram</c>): a look at a rule whose own
	/// guard reads the value it built, asked where the last value built is another's. An end served without its
	/// value hands the guard none.
	/// </summary>
	static Family LookValue()
	{
		const string grammar = Head + """
			Start : @string = v: Value & eof => @(v)

			Value : @string
				= n: Token.Number                                                             => @(n)
				| '(' & ?=Probe & v: Value & ')'                                              => @("(" + v + ")")
				| '{' & ?=(Value & ',' & Value) & ?=Probe & a: Value & ',' & b: Value & '}'   => @("{" + a + "," + b + "}")

			Probe = x: Value & when @(x.Length < 6)

			parse Start
			""";

		return new Family(
			"lookvalue",
			"a value asked inside a look",
			grammar,
			"",
			["{1,1}", "(1)", "{(1),1}", "{1234567,1}", "((1))", "{1,(1)}", "{1,1", "{{1,1},1}", "({1,1})"],
			random =>
			{
				var budget = new Budget(random.Next(2, 30));

				return Inputs.Shaped(random, Braces(random, budget, random.Next(0, 6)), ["(", ")", "{", "}", ",", "1", "1234567"]);
			},
			["lookends"],
			[],
			[("look-cells", "failure.Looking == 0 ? p : ~p"), ("look-class", "ways.LookFail(")]);
	}

	static List<string> Braces(Random random, Budget budget, int depth)
	{
		var roll = random.Next(100);

		if (depth <= 0 || roll < 25 || !budget.Take(3))
			return [Inputs.Pick(random, "1", "1", "1234567")];

		if (roll < 60)
		{
			var inside = Braces(random, budget, depth - 1);

			inside.Insert(0, "(");
			inside.Add(")");

			return inside;
		}

		var pair = Braces(random, budget, depth - 1);

		pair.Insert(0, "{");
		pair.Add(",");
		pair.AddRange(Braces(random, budget, depth - 1));
		pair.Add("}");

		return pair;
	}

	/// <summary>
	/// The class of a look's cell (0.4.0's lookahead memo, on the immediate carrier): a look that reads a rule whole,
	/// then the same rule read again after the look (0.4.0's own test grammar). A success read inside the look
	/// recorded nothing it refused on its way, so it is kept with its end complemented and serves only asks inside a
	/// look; kept as recorded, it is served to the reading after the look, and what that reading refuses inside the
	/// rule goes unsaid.
	/// </summary>
	static Family LookCell()
	{
		const string grammar = """
			trivia = { (' ' | '\t' | '\r' | '\n')* }

			namespace Token
			{
				trivia = none

				Name = ['a'..'z']+
			}

			Start : @string = v: V & eof => @(v)

			V : @string = '[' & ('!' & ?=S)? & s: S & ']' => @("[" + s + "]") | n: Token.Name => @(n)

			S : @string = n: Token.Name & ('/' & v: V)? => @(v is null ? n : n + "/" + v)

			parse Start
			""";

		return new Family(
			"lookcell",
			"the class of a look's cell",
			grammar,
			"",
			["[! a / [! a / a]]", "[! a / [a / [! a]]]", "[a / [! a / a]]", "[! a / [! a / a]", "[! a / [! a / ]]", "[! a / [! a / a / a]]", "[! a / [! a a]]", "[! a / [! a] a]", "[! a / a] x", "[! a / [! a / [! a / a", "[!"],
			random =>
			{
				var budget = new Budget(random.Next(2, 30));

				return Inputs.Shaped(random, LookCellV(random, budget, random.Next(1, 7)), ["[", "]", "!", "/", "a", "b"]);
			},
			["lookcellrecorded@immediate"],
			[],
			[("look-cells", "failure.Looking == 0 ? p : ~p"), ("look-class", "ways.LookFail(")]);
	}

	static List<string> LookCellV(Random random, Budget budget, int depth)
	{
		if (depth <= 0 || random.Next(100) < 20 || !budget.Take(4))
			return [Inputs.Pick(random, "a", "b")];

		var tokens = new List<string> { "[" };

		if (random.Next(3) != 0)
			tokens.Add("!");

		tokens.Add(Inputs.Pick(random, "a", "b"));

		if (random.Next(100) < 70)
		{
			tokens.Add("/");
			tokens.AddRange(LookCellV(random, budget, depth - 1));
		}

		tokens.Add("]");

		return tokens;
	}

	/// <summary>
	/// A failure inside a look (the Critic's nest): a recursion tried two ways a level inside a negative look,
	/// failing at its innermost level. Exactness of the look class, and a ladder: exponential with no memo.
	/// </summary>
	static Family LookNest()
	{
		const string grammar = Head + """
			Start : @string = ?!Y & r: Rest & eof => @("ok")

			Y = '(' & Y & '+' | '(' & Y & '-' | Token.Number

			Rest = ('(' | '=' | '+' | '-' | Token.Number)*

			parse Start
			""";

		return new Family(
			"looknest",
			"a failure inside a look (nest)",
			grammar,
			"",
			["((((=", "(((1+)-)+", "((1+-", "1", "(1+", "((((1+-+-", "((((1+-+", "=", "(((("],
			random =>
			{
				var tokens = new List<string>();
				var depth  = random.Next(0, 11);

				for (var i = 0; i < depth; i++)
					tokens.Add("(");

				tokens.Add(random.Next(3) == 0 ? "=" : "1");

				for (var i = random.Next(0, depth + 1); i > 0; i--)
					tokens.Add(Inputs.Pick(random, "+", "-", "+", "-", "="));

				return Inputs.Shaped(random, tokens, ["(", "=", "+", "-", "1"]);
			},
			[],
			[],
			[("look-class", "ways.LookFail(")],
			Ladder: new LadderSpec(static n => new string('(', n) + "=", [12, 16, 20, 24, 28], [28, 1024, 4096], 2000));
	}

	/// <summary>
	/// Looks of every kind over a recursion (the Critic's <c>l6.gram</c>): nested, negative, in a repetition, at a
	/// rule with strengths, and a rule that says its own refusal. Exactness of the look class.
	/// </summary>
	static Family Looks()
	{
		const string grammar = Head + """
			Start : @string = c: List & eof => @(c)

			List : @string = first: Item & (',' & ?!(Item & '=') & rest: Item)* => @(first + string.Concat(rest))

			Item : @string
				= ?=(Sum & '=') & c: Condition                      => @("C" + c)
				| ?!(Sum & ('=' | ',' | ')' | eof)) & b: Odd         => @("O" + b)
				| s: Sum                                             => @("S" + s)

			Condition : @string = l: Sum & '=' & r: Sum => @(l + "=" + r)

			Sum  : @string = l: Sum & '+' & r: Prod   => @("{" + l + "+" + r + "}") | p: Prod  => @(p)
			Prod : @string = l: Prod & '*' & r: Value => @("{" + l + "*" + r + "}") | v: Value => @(v)

			Value : @string
				= n: Token.Number                                    => @(n)
				| '(' & ?=(?!(Sum & ')') & List & ')') & l: List & ')' => @("<" + l + ">")
				| '(' & ?=(Sum & ')') & v: Sum & ')'                 => @("(" + v + ")")
				| '(' & c: Condition & ')'                           => @("[" + c + "]")
				| '-' & v: Value                                     => @("-" + v)

			Odd : @string on fail "Expected something odd." = '(' & ?!(Value & ')') & s: Sum & '*' => @(s) | '-' & '-' => @("--")

			parse Start
			""";

		return new Family(
			"looks",
			"failures inside looks of every kind",
			grammar,
			"",
			["1,2=3", "(1+2)*3=4", "(1,2)", "--", "(1*", "1,(2*", "-(1)=2,3", "((1=2))", "(1,(2=3))", "1,2,3=4"],
			random =>
			{
				var budget = new Budget(random.Next(3, 32));

				return Inputs.Shaped(random, LooksList(random, budget, random.Next(1, 5)), ["(", ")", "=", "+", "*", "-", "1", "2", ","]);
			},
			[],
			[],
			[("look-class", "ways.LookFail(")]);
	}

	static List<string> LooksList(Random random, Budget budget, int depth)
	{
		var tokens = LooksItem(random, budget, depth);

		while (random.Next(100) < 30 && budget.Take(2))
		{
			tokens.Add(",");
			tokens.AddRange(LooksItem(random, budget, depth));
		}

		return tokens;
	}

	static List<string> LooksItem(Random random, Budget budget, int depth)
	{
		var roll = random.Next(100);

		if (roll < 15)
			return ["-", "-"];

		if (roll < 25 && budget.Take(2))
		{
			var odd = LooksSum(random, budget, depth);

			odd.Insert(0, "(");
			odd.Add("*");

			return odd;
		}

		var tokens = LooksSum(random, budget, depth);

		if (roll < 60 && budget.Take(1))
		{
			tokens.Add("=");
			tokens.AddRange(LooksSum(random, budget, depth));
		}

		return tokens;
	}

	static List<string> LooksSum(Random random, Budget budget, int depth)
	{
		var tokens = LooksValue(random, budget, depth);

		while (random.Next(100) < 35 && budget.Take(2))
		{
			tokens.Add(Inputs.Pick(random, "+", "*"));
			tokens.AddRange(LooksValue(random, budget, depth));
		}

		return tokens;
	}

	static List<string> LooksValue(Random random, Budget budget, int depth)
	{
		var roll = random.Next(100);

		if (depth <= 0 || roll < 35 || !budget.Take(2))
			return [Inputs.Pick(random, "1", "2")];

		if (roll < 45)
		{
			var negated = LooksValue(random, budget, depth);

			negated.Insert(0, "-");

			return negated;
		}

		var inside = roll < 70 ? LooksSum(random, budget, depth - 1) : roll < 85 ? LooksList(random, budget, depth - 1) : LooksItem(random, budget, depth - 1);

		inside.Insert(0, "(");
		inside.Add(")");

		return inside;
	}

	/// <summary>
	/// Held exceptions: the bracket read two ways, whose number throws <c>FormatException</c> when it is longer than
	/// three digits. On the immediate carrier the exception escapes wherever the construction runs; under
	/// <c>ConstructionsMayThrow</c> it is held and thrown where the deferred carrier would. Exactness only.
	/// </summary>
	static Family Held()
	{
		const string grammar = Head + """
			Start : @string = c: Condition & eof => @(c)

			Condition : @string = l: Value & '=' & r: Value => @(l + "=" + r)

			Value : @string
				= n: Token.Number          => @(Check(n))
				| '(' & v: Value & ')'     => @("(" + v + ")")
				| '(' & c: Condition & ')' => @("[" + c + "]")

			parse Start
			""";

		const string host = "static string Check(string v) { if (v.Length > 3) throw new System.FormatException(\"too long: \" + v); return v; }";

		return new Family(
			"held",
			"exceptions held under maythrow",
			grammar,
			host,
			["(1234=1)=1", "((1234))=1", "(1=1)=12345", "(12=(123=1))=1", "1234=1", "(1234", "((1=1234)=1", "((1234)=1)=1"],
			random =>
			{
				var budget = new Budget(random.Next(4, 36));
				var tokens = UnitCondition(random, budget, random.Next(1, 6));

				for (var i = 0; i < tokens.Count; i++)
					if (char.IsDigit(tokens[i][0]))
						tokens[i] = random.Next(8) == 0 ? Inputs.Pick(random, "1234", "12345") : Inputs.Pick(random, "1", "12", "123");

				return Inputs.Shaped(random, tokens, ["(", ")", "=", "1", "1234"]);
			},
			[],
			[],
			[("parts", "ways.PartBits[")]);
	}

	/// <summary>
	/// The mark of input that ran out: a unit asked under a negative look and then under a positive one at the same
	/// token, on inputs cut short, some inside a token of two characters. Over tokens no reader writes the mark (every
	/// literal is one kind), so this holds the outcome to the parser with no memo and aims no control.
	/// </summary>
	static Family RanOut()
	{
		const string grammar = Head + """
			Start : @string
				= ?!(X & ';') & ?=X & x: X & eof => @(x)
				| x: X & ';' & eof               => @(x + ";")

			X : @string
				= '(' & x: X & ')'               => @("(" + x + ")")
				| '(' & x: X & ":=" & y: X & ')' => @("(" + x + ":=" + y + ")")
				| n: Token.Number                => @(n)

			parse Start
			""";

		return new Family(
			"ranout",
			"the ran-out mark (outcome)",
			grammar,
			"",
			["((1", "((1 :", "((1 :=", "(1 := 2", "(1)", "(1);", "(1 := 2);", "((1) :", "1;", "(1 := (2", "(1 :"],
			random =>
			{
				var budget = new Budget(random.Next(2, 24));
				var tokens = RanOutX(random, budget, random.Next(0, 6));

				if (random.Next(3) == 0)
					tokens.Add(";");

				// Cut short more often than the others: the outcome is what this family is about.
				if (tokens.Count > 1 && random.Next(2) == 0)
					tokens = tokens.Take(1 + random.Next(tokens.Count - 1)).ToList();

				return Inputs.Shaped(random, tokens, ["(", ")", ":=", ";", "1"]);
			},
			[],
			[],
			[("look-class", "ways.LookFail("), ("ran-out-marks", "OutOfInput = ")]);
	}

	static List<string> RanOutX(Random random, Budget budget, int depth)
	{
		var roll = random.Next(100);

		if (depth <= 0 || roll < 25 || !budget.Take(3))
			return [Inputs.Pick(random, "1", "2")];

		var inside = RanOutX(random, budget, depth - 1);

		inside.Insert(0, "(");

		if (roll < 60)
		{
			inside.Add(":=");
			inside.AddRange(RanOutX(random, budget, depth - 1));
		}

		inside.Add(")");

		return inside;
	}
}

/// <summary>How many tokens a sentence being written may still take.</summary>
sealed class Budget(int tokens)
{
	int _left = tokens;

	internal bool Take(int count)
	{
		if (_left < count)
			return false;

		_left -= count;

		return true;
	}
}

/// <summary>Inputs: tokens joined into text, and a sentence changed the ways that reach a memo's edge cases.</summary>
static class Inputs
{
	internal static string Pick(Random random, params string[] items)
	{
		return items[random.Next(items.Length)];
	}

	/// <summary>
	/// A sentence as generated or changed: cut short at a token, a token left out, put in or replaced, a run of
	/// tokens at random, or the text cut inside a token; now and then two of these.
	/// </summary>
	internal static string Shaped(Random random, List<string> tokens, string[] alphabet)
	{
		var list   = new List<string>(tokens);
		var inside = false;

		for (var turn = 0; turn < (random.Next(6) == 0 ? 2 : 1); turn++)
		{
			var roll = random.Next(100);

			if (roll < 30)
				continue;

			if (roll < 50)
			{
				// Cut short at a token.
				if (list.Count > 1)
					list = list.Take(1 + random.Next(list.Count - 1)).ToList();
			}
			else if (roll < 62)
			{
				if (list.Count > 1)
					list.RemoveAt(random.Next(list.Count));
			}
			else if (roll < 74)
			{
				list.Insert(random.Next(list.Count + 1), Pick(random, alphabet));
			}
			else if (roll < 86)
			{
				if (list.Count > 0)
					list[random.Next(list.Count)] = Pick(random, alphabet);
			}
			else if (roll < 92)
			{
				list = Enumerable.Range(0, 1 + random.Next(14)).Select(_ => Pick(random, alphabet)).ToList();
			}
			else
			{
				inside = true;
			}
		}

		var text = Join(random, list);

		if (inside && text.Length > 1)
			text = text.Substring(0, 1 + random.Next(text.Length - 1));

		return text;
	}

	/// <summary>Tokens joined with a space, left out at random where that cannot join two tokens into one.</summary>
	internal static string Join(Random random, List<string> tokens)
	{
		var text = new StringBuilder();

		for (var i = 0; i < tokens.Count; i++)
		{
			if (i > 0 && (random.Next(3) != 0 || Joins(tokens[i - 1], tokens[i])))
				text.Append(' ');

			text.Append(tokens[i]);
		}

		return text.ToString();
	}

	/// <summary>Whether two tokens written together would be read as one: a run of digits, or the two characters of <c>:=</c>.</summary>
	static bool Joins(string before, string after)
	{
		return char.IsLetterOrDigit(before[^1]) && char.IsLetterOrDigit(after[0]) || before.EndsWith(':') && after.StartsWith('=');
	}
}
