using System.Globalization;
using System.Text;

namespace MemoModel;

/// <summary>
/// A model grammar written as a grammar the generator compiles, over characters, whose every rule builds
/// the text of its own derivation in the form <see cref="Tr.Show"/> writes: a rule entered and left with
/// its places, and every choice with the alternative taken. A choice inside a body and the body of a
/// repetition that holds a call or a choice become rules of their own, which over characters changes
/// nothing of what is read; a look's body is written in place and captures nothing, as the model keeps
/// nothing of what a look read.
/// </summary>
static class C0Convert
{
	/// <summary>The grammar's text. The root is published whole (<c>parse Start</c>) and, where asked, as a search (<c>find Root</c>).</summary>
	public static string ToGram(Grammar g, bool find)
	{
		var text    = new StringBuilder();
		var helpers = new List<string>();

		text.Append("Start : @string = v: ").Append(RuleName(g, g.Root)).Append(" & eof => @(v)\n\n");

		for (var r = 0; r < g.Bodies.Count; r++)
		{
			var body  = g.Bodies[r];
			var head  = string.Create(CultureInfo.InvariantCulture, $"\"({r}@\" + parserSpan.Start + \" ");
			var tail  = " + \")\" + parserSpan.End + \" \"";
			var count = 0;

			text.Append(RuleName(g, r)).Append(" : @string\n");

			if (body is Alt alt)
			{
				for (var i = 0; i < alt.Alts.Length; i++)
				{
					var captures = new List<string>();
					var written  = Expr(g, r, alt.Alts[i], captures, helpers, ref count, capture: true, level: 1);
					var marker   = string.Create(CultureInfo.InvariantCulture, $"|{alt.Id}:{i} \"");

					text.Append(i == 0 ? "\t= " : "\t| ").Append(written).Append(" => @(D(").Append(head).Append(marker).Append(Arguments(captures)).Append(')').Append(tail).Append(")\n");
				}
			}
			else
			{
				var captures = new List<string>();
				var written  = Expr(g, r, body, captures, helpers, ref count, capture: true, level: 1);

				text.Append("\t= ").Append(written).Append(" => @(D(").Append(head).Append('"').Append(Arguments(captures)).Append(')').Append(tail).Append(")\n");
			}

			text.Append('\n');
		}

		foreach (var helper in helpers)
			text.Append(helper).Append('\n');

		text.Append("parse Start\n");

		if (find)
			text.Append("find ").Append(RuleName(g, g.Root)).Append(" as FindRoot\n");

		return text.ToString();
	}

	/// <summary>
	/// The grammar as it is written, choices in place: no rule is made of a choice or of what a repetition repeats,
	/// and no rule builds anything. Nothing then says which alternative a choice took, so there is no derivation to
	/// compare: the verdict, where a reading ends and where a refusal is told. It is the only form in which a rule
	/// that comes back to itself where it stands reaches the generator's parsers with the rules it was written
	/// with (the count is kept per rule), and the only one a rule with strengths can be written in.
	/// </summary>
	public static string ToGramInline(Grammar g, bool find)
	{
		var text = new StringBuilder();

		text.Append("Start = ").Append(RuleName(g, g.Root)).Append(" & eof\n\n");

		for (var r = 0; r < g.Bodies.Count; r++)
		{
			var body    = g.Bodies[r];
			var helpers = new List<string>();
			var none    = new List<string>();
			var count   = 0;

			text.Append(RuleName(g, r)).Append('\n');

			var alts = body is Alt alt ? alt.Alts : [body];

			for (var i = 0; i < alts.Length; i++)
				text.Append(i == 0 ? "\t= " : "\t| ").Append(Expr(g, r, alts[i], none, helpers, ref count, capture: false, level: 1)).Append('\n');

			text.Append('\n');
		}

		text.Append("parse Start\n");

		if (find)
			text.Append("find ").Append(RuleName(g, g.Root)).Append(" as FindRoot\n");

		return text.ToString();
	}

	/// <summary>The host of a grammar written with its choices in place: the recognizers, and the two answers without a value.</summary>
	public static string HostTextInline(bool find)
	{
		return
			"""
			static bool Still(global::System.ReadOnlySpan<char> input, ref int pos) { return true; }
			static bool Ws(global::System.ReadOnlySpan<char> input, ref int pos) { while (pos < input.Length && input[pos] == ' ') pos++; return true; }
			static bool Op(global::System.ReadOnlySpan<char> input, ref int pos) { if (pos < input.Length && (input[pos] == '+' || input[pos] == '-')) { pos++; return true; } return false; }

			public static string C0Parse(string input)
			{
				var m = TryParseStart(input);

				return m.IsSuccess ? "ok|" : "no|" + m.Position + "|" + m.Outcome + "|" + m.Error;
			}

			""" +
			(find
				? """
				public static string C0Find(string input)
				{
					foreach (var m in FindRoot(input))
						return "ok|" + m.Position + "|" + (m.Position + m.Length) + "|";

					return "no";
				}

				"""
				: "");
	}

	/// <summary>What the host class declares beside the grammar: the recognizers, the join of a derivation's parts, and the two answers as text.</summary>
	public static string HostText(bool find)
	{
		return
			"""
			static bool Still(global::System.ReadOnlySpan<char> input, ref int pos) { return true; }
			static bool Ws(global::System.ReadOnlySpan<char> input, ref int pos) { while (pos < input.Length && input[pos] == ' ') pos++; return true; }
			static bool Op(global::System.ReadOnlySpan<char> input, ref int pos) { if (pos < input.Length && (input[pos] == '+' || input[pos] == '-')) { pos++; return true; } return false; }

			static bool G(int kind, string read)
			{
				var events = 0;
				var firsts = 0;

				foreach (var one in read.Split(' ', global::System.StringSplitOptions.RemoveEmptyEntries))
				{
					events++;

					if (one[0] == '|' && one.EndsWith(":0", global::System.StringComparison.Ordinal))
						firsts++;
				}

				return kind == 0 ? events % 2 == 0 : kind == 1 ? events % 3 != 0 : firsts % 2 == 0;
			}

			static string D(string head, params object?[] parts)
			{
				var text = new global::System.Text.StringBuilder(head);

				foreach (var part in parts)
				{
					if (part is string one)
						text.Append(one);
					else if (part is string[] many)
						foreach (var item in many)
							text.Append(item);
				}

				return text.ToString();
			}

			public static string C0Parse(string input)
			{
				var m = TryParseStart(input);

				return m.IsSuccess ? "ok|" + m.Value : "no|" + m.Position + "|" + m.Outcome + "|" + m.Error;
			}

			""" +
			(find
				? """
				public static string C0Find(string input)
				{
					foreach (var m in FindRoot(input))
						return "ok|" + m.Position + "|" + (m.Position + m.Length) + "|" + m.Value;

					return "no";
				}

				"""
				: "");
	}

	static string RuleName(Grammar g, int rule)
	{
		// The model's names may be anything; the generator's are identifiers, and "Start" is taken.
		return "M" + rule.ToString(CultureInfo.InvariantCulture) + "_" + new string(g.Names[rule].Where(char.IsAsciiLetterOrDigit).ToArray());
	}

	static string Arguments(List<string> captures)
	{
		return captures.Count == 0 ? "" : ", " + string.Join(", ", captures);
	}

	/// <summary>Whether a node leaves something in a derivation: a call or a choice outside every look.</summary>
	static bool Tells(Node node)
	{
		switch (node)
		{
			case CallN or Alt or Guarded: return true;
			case Seq seq:      return seq.Items.Any(Tells);
			case Rep rep:      return Tells(rep.Body);
			case Atomic one:   return Tells(one.Body);
			default:           return false;
		}
	}

	/// <summary>level 0: a choice may stand bare; 1: a sequence may; 2: an operand only.</summary>
	static string Expr(Grammar g, int rule, Node node, List<string> captures, List<string> helpers, ref int count, bool capture, int level)
	{
		switch (node)
		{
			case Lit lit:
				return lit.Text.Length == 1 ? "'" + Escaped(lit.Text) + "'" : "\"" + Escaped(lit.Text) + "\"";

			case Cls cls:
				return "[" + (cls.Negate ? "^ " : "") + string.Join(" | ", cls.Chars.Select(static c => "'" + Escaped(c.ToString()) + "'")) + "]";

			case Eof:
				return "eof";

			case Host host:
				return host.Kind == 0 ? "@Still" : host.Kind == 1 ? "@Ws" : "@Op";

			case Strength:
				throw new NotSupportedException("a strength that is not written last in an alternative of a rule written in place");

			case Seq seq:
			{
				var parts = new List<string>();

				// A strength is written last in an alternative, after its operands and without a connector.
				var strength = !capture && level == 1 && seq.Items.Length > 1 ? seq.Items[^1] as Strength : null;

				foreach (var item in strength == null ? seq.Items : seq.Items[..^1])
					parts.Add(Expr(g, rule, item, captures, helpers, ref count, capture, 2));

				if (strength != null)
					return string.Join(" & ", parts) + (strength.Left ? " << " : " >> ") + strength.Level.ToString(CultureInfo.InvariantCulture);

				return Wrap(string.Join(" & ", parts), level > 1);
			}

			case Alt alt:
			{
				if (!capture)
				{
					var parts = new List<string>();

					foreach (var item in alt.Alts)
						parts.Add(Expr(g, rule, item, captures, helpers, ref count, false, 1));

					return Wrap(string.Join(" | ", parts), level > 0);
				}

				// A choice inside a body: a rule of its own, so that the alternative taken is told.
				var name = Capture(captures, ref count);

				return name + ": " + Helper(g, rule, alt, helpers);
			}

			case Rep rep:
			{
				var quantifier = C0Text.Quantifier(rep);

				if (!capture || !Tells(rep.Body))
					return Operand(g, rule, rep.Body, captures, helpers, ref count, false) + quantifier;

				var name = Capture(captures, ref count);

				// What is repeated is one call, so that the turns come as a sequence of their values.
				if (rep.Body is CallN call)
					return name + ": " + RuleName(g, call.Rule) + quantifier;

				return name + ": " + Helper(g, rule, rep.Body, helpers) + quantifier;
			}

			case CallN call:
				return capture ? Capture(captures, ref count) + ": " + RuleName(g, call.Rule) : RuleName(g, call.Rule);

			case Guarded guarded:
			{
				// A guard is asked of a capture, and nothing may be captured inside a look: there the grammar cannot be written.
				if (!capture)
					throw new NotSupportedException("a guard inside a look");

				var name = Capture(captures, ref count);

				return string.Create(CultureInfo.InvariantCulture, $"{name}: {RuleName(g, guarded.Call.Rule)} & when @(G({guarded.Kind}, {name}))");
			}

			case Look look:
				return Wrap((look.Positive ? "?=" : "?!") + Operand(g, rule, look.Body, captures, helpers, ref count, false), level > 1);

			case Atomic one:
				return "{ " + Expr(g, rule, one.Body, captures, helpers, ref count, capture, 0) + " }";

			default:
				throw new InvalidOperationException();
		}
	}

	static string Operand(Grammar g, int rule, Node node, List<string> captures, List<string> helpers, ref int count, bool capture)
	{
		var written = Expr(g, rule, node, captures, helpers, ref count, capture, 2);

		return node is Lit or Cls or Eof or Host or CallN or Atomic ? written : written.StartsWith('(') && Balanced(written) && node is not Guarded ? written : "(" + written + ")";
	}

	/// <summary>Whether a text's first bracket closes at its end.</summary>
	static bool Balanced(string text)
	{
		var depth = 0;

		for (var at = 0; at < text.Length; at++)
		{
			if (text[at] == '\'' || text[at] == '"')
			{
				at = text.IndexOf(text[at], at + 1);

				continue;
			}

			if (text[at] == '(')
				depth++;
			else if (text[at] == ')' && --depth == 0)
				return at == text.Length - 1;
		}

		return false;
	}

	static string Capture(List<string> captures, ref int count)
	{
		var name = "c" + (count++).ToString(CultureInfo.InvariantCulture);

		captures.Add(name);

		return name;
	}

	/// <summary>A rule of the written grammar that stands for a part of a model rule's body: a choice, with the alternative it took, or what a repetition repeats.</summary>
	static string Helper(Grammar g, int rule, Node node, List<string> helpers)
	{
		var name = string.Create(CultureInfo.InvariantCulture, $"H{rule}_{node.Id}");
		var text = new StringBuilder();
		var slot = helpers.Count;

		// Its place is taken before its own helpers are written, so that the helpers come in the order of their nodes.
		helpers.Add("");
		text.Append(name).Append(" : @string\n");

		var count = 0;

		if (node is Alt alt)
		{
			for (var i = 0; i < alt.Alts.Length; i++)
			{
				var captures = new List<string>();
				var written  = Expr(g, rule, alt.Alts[i], captures, helpers, ref count, capture: true, level: 1);

				text.Append(i == 0 ? "\t= " : "\t| ").Append(written).Append(string.Create(CultureInfo.InvariantCulture, $" => @(D(\"|{alt.Id}:{i} \"")).Append(Arguments(captures)).Append("))\n");
			}
		}
		else
		{
			var captures = new List<string>();
			var written  = Expr(g, rule, node, captures, helpers, ref count, capture: true, level: 1);

			text.Append("\t= ").Append(written).Append(" => @(D(\"\"").Append(Arguments(captures)).Append("))\n");
		}

		helpers[slot] = text.ToString();

		return name;
	}

	static string Escaped(string text)
	{
		return text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
	}

	static string Wrap(string text, bool wrap)
	{
		return wrap ? "(" + text + ")" : text;
	}
}
