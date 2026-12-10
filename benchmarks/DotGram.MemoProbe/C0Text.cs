using System.Globalization;
using System.Text;

namespace MemoModel;

/// <summary>
/// The model's grammars as text, read and written, so that a family is a line in a file and a
/// grammar a search found can be kept: <c>Start = X &amp; 'c' | X &amp; 'aab'; X = ('aa' | 'a'){2,}</c>.
/// Rules are separated by ';' or a line end; the first rule is the root.
/// </summary>
static class C0Text
{
	public static Grammar Parse(string text)
	{
		var g     = new Grammar();
		var rules = new List<(string Name, string Body)>();

		foreach (var line in Lines(text))
		{
			var at = line.IndexOf('=');

			// "?=" inside a body is not the rule's sign: the sign is the first '=' not after '?'.
			while (at > 0 && line[at - 1] == '?')
				at = line.IndexOf('=', at + 1);

			if (at < 0)
				throw new FormatException($"no '=' in rule '{line}'");

			rules.Add((line[..at].Trim().TrimEnd('*'), line[(at + 1)..]));
		}

		foreach (var (name, _) in rules)
			g.Rule(name);

		foreach (var (name, body) in rules)
		{
			var reader = new Reader(g, body);

			g.Bodies[g.Rule(name)] = reader.Alt();
			reader.End();
		}

		for (var r = 0; r < g.Bodies.Count; r++)
			if (g.Bodies[r] == null)
				throw new FormatException($"rule '{g.Names[r]}' is called and not declared");

		g.Root = 0;
		g.Finish();

		return g;
	}

	/// <summary>The rules of a text: cut at a line end or at a ';' that stands outside a literal and a set.</summary>
	static List<string> Lines(string text)
	{
		var lines  = new List<string>();
		var from   = 0;
		var quoted = false;
		var set    = false;

		for (var at = 0; at <= text.Length; at++)
		{
			var c = at < text.Length ? text[at] : '\n';

			if (c == '\'' && !set)
				quoted = !quoted;
			else if (c == '[' && !quoted)
				set = true;
			else if (c == ']' && !quoted)
				set = false;

			if (c == '\n' || c == ';' && !quoted && !set)
			{
				var line = text[from..at].Trim();

				if (line.Length > 0)
					lines.Add(line);

				from   = at + 1;
				quoted = false;
				set    = false;
			}
		}

		return lines;
	}

	sealed class Reader(Grammar g, string text)
	{
		int _at;

		void Skip()
		{
			while (_at < text.Length && text[_at] == ' ')
				_at++;
		}

		bool Peek(string what)
		{
			Skip();

			return string.CompareOrdinal(text, _at, what, 0, what.Length) == 0;
		}

		bool Take(string what)
		{
			if (!Peek(what))
				return false;

			_at += what.Length;

			return true;
		}

		public void End()
		{
			Skip();

			if (_at != text.Length)
				throw new FormatException($"unread '{text[_at..]}' in '{text}'");
		}

		public Node Alt()
		{
			var alts = new List<Node> { Seq() };

			while (Take("|"))
				alts.Add(Seq());

			return alts.Count == 1 ? alts[0] : new Alt([.. alts]);
		}

		Node Seq()
		{
			var items = new List<Node> { Post() };

			while (Take("&"))
				items.Add(Post());

			return items.Count == 1 ? items[0] : new Seq([.. items]);
		}

		Node Post()
		{
			if (Take("?="))
				return new Look(Post(), true);

			if (Take("?!"))
				return new Look(Post(), false);

			var node = Prim();

			while (true)
			{
				if (_at < text.Length && text[_at] == '?' && !(_at + 1 < text.Length && text[_at + 1] is '=' or '!'))
				{
					_at++;
					node = new Rep(node, 0, 1);
				}
				else if (_at < text.Length && text[_at] == '*')
				{
					_at++;
					node = new Rep(node, 0, int.MaxValue);
				}
				else if (_at < text.Length && text[_at] == '+')
				{
					_at++;
					node = new Rep(node, 1, int.MaxValue);
				}
				else if (_at + 1 < text.Length && text[_at] == '{' && char.IsAsciiDigit(text[_at + 1]))
				{
					var close = text.IndexOf('}', _at);
					var parts = text[(_at + 1)..close].Split(',');
					var min   = int.Parse(parts[0], CultureInfo.InvariantCulture);
					var max   = parts.Length == 1 ? min : parts[1].Trim().Length == 0 ? int.MaxValue : int.Parse(parts[1], CultureInfo.InvariantCulture);

					_at  = close + 1;
					node = new Rep(node, min, max);
				}
				else
				{
					return node;
				}
			}
		}

		Node Prim()
		{
			Skip();

			if (_at >= text.Length)
				throw new FormatException($"an operand is missing in '{text}'");

			var c = text[_at];

			if (c == '\'')
			{
				var close = text.IndexOf('\'', _at + 1);
				var lit   = text[(_at + 1)..close];

				_at = close + 1;

				return new Lit(lit);
			}

			if (c == '[')
			{
				var close  = text.IndexOf(']', _at);
				var chars  = text[(_at + 1)..close];
				var negate = chars.StartsWith('^');

				_at = close + 1;

				if (negate)
					chars = chars[1..];

				if (chars == "0-9")
					chars = "0123456789";

				return new Cls(chars, negate);
			}

			if (c == '(')
			{
				_at++;

				var inner = Alt();

				if (!Take(")"))
					throw new FormatException($"')' is missing in '{text}'");

				return inner;
			}

			if (c == '{')
			{
				_at++;

				var inner = Alt();

				if (!Take("}"))
					throw new FormatException($"'}}' is missing in '{text}'");

				return new Atomic(inner);
			}

			// A strength, written last in an alternative: <<n or >>n.
			if ((c == '<' || c == '>') && _at + 2 < text.Length && text[_at + 1] == c && char.IsAsciiDigit(text[_at + 2]))
			{
				var from = _at += 2;

				while (_at < text.Length && char.IsAsciiDigit(text[_at]))
					_at++;

				return new Strength(c == '<', int.Parse(text[from.._at], CultureInfo.InvariantCulture));
			}

			if (c == '@')
			{
				var from = ++_at;

				while (_at < text.Length && char.IsAsciiLetter(text[_at]))
					_at++;

				return text[from.._at] switch
				{
					"Still" => new Host(0),
					"Ws"    => new Host(1),
					"Op"    => new Host(2),
					var other => throw new FormatException($"no recognizer '@{other}'"),
				};
			}

			if (char.IsAsciiLetter(c))
			{
				var from = _at;

				while (_at < text.Length && char.IsAsciiLetterOrDigit(text[_at]))
					_at++;

				var name = text[from.._at];

				if (name == "eof")
					return new Eof();

				// Name~k: the call, and a guard of kind k asked of what it read.
				if (_at + 1 < text.Length && text[_at] == '~' && char.IsAsciiDigit(text[_at + 1]))
				{
					_at += 2;

					return new Guarded(new CallN(g.Rule(name)), text[_at - 1] - '0');
				}

				return new CallN(g.Rule(name));
			}

			throw new FormatException($"'{c}' is no operand in '{text}'");
		}
	}

	/// <summary>The grammar on one line, in the notation <see cref="Parse"/> reads: every look and every repeated group in brackets.</summary>
	public static string Show(Grammar g)
	{
		var text = new StringBuilder();

		for (var r = 0; r < g.Bodies.Count; r++)
		{
			if (r > 0)
				text.Append("; ");

			text.Append(g.Names[r]).Append(" = ").Append(Show(g, g.Bodies[r], 0));
		}

		return text.ToString();
	}

	/// <summary>level 0: a choice may stand bare; 1: a sequence may; 2: an operand only.</summary>
	public static string Show(Grammar g, Node node, int level)
	{
		switch (node)
		{
			case Lit lit:    return "'" + lit.Text + "'";
			case Cls cls:    return "[" + (cls.Negate ? "^" : "") + (cls.Chars == "0123456789" ? "0-9" : cls.Chars) + "]";
			case Eof:        return "eof";
			case Host host:  return host.Kind == 0 ? "@Still" : host.Kind == 1 ? "@Ws" : "@Op";
			case Seq seq:    return Wrap(string.Join(" & ", seq.Items.Select(item => Show(g, item, 2))), level > 1);
			case Alt alt:    return Wrap(string.Join(" | ", alt.Alts.Select(item => Show(g, item, 1))), level > 0);
			case Rep rep:    return Operand(g, rep.Body) + Quantifier(rep);
			case CallN call: return g.Names[call.Rule];
			case Guarded one: return g.Names[one.Call.Rule] + "~" + (char)('0' + one.Kind);
			case Look look:  return Wrap((look.Positive ? "?=" : "?!") + Operand(g, look.Body), level > 1);
			case Atomic one: return "{ " + Show(g, one.Body, 0) + " }";
			case Strength s: return (s.Left ? "<<" : ">>") + s.Level.ToString(CultureInfo.InvariantCulture);
			default:         throw new InvalidOperationException();
		}
	}

	static string Operand(Grammar g, Node node)
	{
		return node is Lit or Cls or Eof or Host or CallN or Guarded or Atomic or Strength ? Show(g, node, 2) : "(" + Show(g, node, 0) + ")";
	}

	public static string Quantifier(Rep rep)
	{
		return
			rep.Min == 0 && rep.Max == 1 ? "?" :
			rep.Min == 0 && rep.Max == int.MaxValue ? "*" :
			rep.Min == 1 && rep.Max == int.MaxValue ? "+" :
			rep.Max == int.MaxValue ? "{" + rep.Min.ToString(CultureInfo.InvariantCulture) + ",}" :
			rep.Min == rep.Max ? "{" + rep.Min.ToString(CultureInfo.InvariantCulture) + "}" :
			"{" + rep.Min.ToString(CultureInfo.InvariantCulture) + "," + rep.Max.ToString(CultureInfo.InvariantCulture) + "}";
	}

	static string Wrap(string text, bool wrap)
	{
		return wrap ? "(" + text + ")" : text;
	}
}
