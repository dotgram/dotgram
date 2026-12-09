using System.Globalization;
using System.Text;

namespace TokenGate;

/// <summary>
/// Grammars drawn from a pool of alternatives aimed at the memo's ingredients — a bracket read two ways, a look pair,
/// a negative look over the recursion, a look in a repetition, a rule with strengths under a look, a guard that reads
/// a value built inside a look, a rule that says its own refusal — a random subset in a random order a grammar; each
/// read by the parser with no memo and by the design on every carrier, over inputs written from the grammar itself.
/// </summary>
/// <remarks>tokens random [seed] [grammars] [inputs] [directory to write the grammars to]</remarks>
static class RandomGrammars
{
	/// <summary>An alternative of the pool: where it stands, its text, the rules it needs, and a sentence it reads.</summary>
	/// <param name="Name">What the grammar's comment calls it.</param>
	/// <param name="Top">Whether it is an alternative of <c>Top</c> rather than of <c>V</c>.</param>
	/// <param name="Alternatives">Its text, one alternative a line.</param>
	/// <param name="Needs">The helper rules it calls.</param>
	/// <param name="Sentence">A sentence of it, at a depth.</param>
	internal sealed record Item(string Name, bool Top, string[] Alternatives, string[] Needs, Func<Writer, int, List<string>> Sentence);

	/// <summary>The helper rules, by name.</summary>
	static readonly Dictionary<string, string> Helpers = new(StringComparer.Ordinal)
	{
		["C"]  = "C : @string = l: V & '=' & r: V => @(l + \"=\" + r)",
		["B2"] = "B2 : @string = '[' & v: V & ']' => @(\"[\" + v + \"]\")",
		["P"]  = "P = x: V & when @(x.Length < 6)",
		["S"]  = "S : @string on fail \"Expected something special.\" = '$' & v: V & '$' => @(\"$\" + v + \"$\") | '$' & '$' => @(\"$$\")",
		["E"]  =
			"E : @string = c: E & '?' & a: E & ':' & b: E >> 1 => @(\"(\" + c + \"?\" + a + \":\" + b + \")\")\n" +
			"            | l: E & '+' & r: E << 2 => @(\"(\" + l + \"+\" + r + \")\")\n" +
			"            | l: E & '*' & r: E << 3 => @(\"(\" + l + \"*\" + r + \")\")\n" +
			"            | '~' & v: E >> 4 => @(\"~\" + v)\n" +
			"            | a: V => @(a)",
	};

	static readonly Item[] Pool =
	[
		new("condition", true, ["c: C => @(\"C\" + c)"], ["C"], static (w, d) => w.C(d)),
		new("value", true, ["v: V => @(\"V\" + v)"], [], static (w, d) => w.V(d)),
		new("negative look, read again", true, ["?!(V & '!') & v: V & ';' => @(\"N\" + v)"], [], static (w, d) => w.Then(w.V(d), ";")),
		new("positive look, read again", true, ["?=(V & '!') & v: V & '!' => @(\"P\" + v)"], [], static (w, d) => w.Then(w.V(d), "!")),
		new("look in a repetition", true, ["'<' & first: V & (',' & ?!(V & '=') & rest: V)* & '>' => @(\"L\" + first + string.Concat(rest))"], [], static (w, d) => w.List(d)),
		new("strengths under a look", true, ["?=(E & '!') & e: E & '!' & '!' => @(\"E\" + e)"], ["E"], static (w, d) => w.Then(w.Then(w.E(d), "!"), "!")),

		new("bracket two ways", false, ["'(' & v: V & ')' => @(\"(\" + v + \")\")", "'(' & c: C & ')' => @(\"[\" + c + \"]\")"], ["C"], static (w, d) => w.Around("(", w.Random.Next(2) == 0 ? w.V(d - 1) : w.C(d - 1), ")")),
		new("pair", false, ["'(' & v: V & ',' & w: V & ')' => @(\"<\" + v + \",\" + w + \">\")"], [], static (w, d) => w.Around("(", w.Then(w.V(d - 1), ",", w.V(d - 1)), ")")),
		new("look pair", false, ["?=B2 & b: B2 => @(b)"], ["B2"], static (w, d) => w.Around("[", w.V(d - 1), "]")),
		new("negative look over the recursion", false, ["?!('{' & V & ';') & '{' & v: V & '}' => @(\"{\" + v + \"}\")", "'{' & v: V & ';' & u: V & '}' => @(\"{\" + v + \";\" + u + \"}\")"], [], static (w, d) => w.Around("{", w.Random.Next(2) == 0 ? w.V(d - 1) : w.Then(w.V(d - 1), ";", w.V(d - 1)), "}")),
		new("guard on a value built inside a look", false, ["'#' & ?=P & v: V => @(\"#\" + v)"], ["P"], static (w, d) => w.Then(["#"], w.V(d - 1))),
		new("on fail", false, ["s: S => @(s)"], ["S"], static (w, d) => w.Random.Next(3) == 0 ? ["$", "$"] : w.Around("$", w.V(d - 1), "$")),
		new("prefix", false, ["'-' & v: V => @(\"-\" + v)"], [], static (w, d) => w.Then(["-"], w.V(d - 1))),
		new("strengths", false, ["'@' & e: E => @(\"@\" + e)"], ["E"], static (w, d) => w.Then(["@"], w.E(d - 1))),
	];

	static readonly (string Label, string Marker)[] Sites =
	[
		("parts", "ways.PartBits["), ("turns", "ways.TurnFailed("), ("look-class", "ways.LookFail("), ("look-cells", "failure.Looking == 0 ? p : ~p"),
	];

	static readonly string[] Alphabet = ["(", ")", "[", "]", "{", "}", ";", ",", "=", "!", "<", ">", "#", "$", "-", "@", "+", "*", "?", ":", "~", "1", "2", "1234567"];

	internal static int Run(string[] args)
	{
		var seed     = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
		var count    = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 30;
		var inputs   = args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 5000;
		var save     = args.Length > 5 ? args[5] : null;
		var refused  = new List<string>();
		var failures = new List<string>();
		var compared = 0L;

		Console.WriteLine($"# tokens random seed={seed} grammars={count} inputs={inputs}; design = partmemo lookmemo turnmemo against nomemo");
		Console.WriteLine(Row.Header);

		if (save is not null)
			Directory.CreateDirectory(save);

		for (var g = 0; g < count; g++)
		{
			var random = new Random(Gate.Stable(seed, "grammar" + g.ToString(CultureInfo.InvariantCulture)));
			var chosen = Choose(random);
			var name   = $"r{seed}-{g:00}";
			var text   = Text(name, chosen);

			if (save is not null)
				File.WriteAllText(Path.Combine(save, name + ".gram"), text);

			Console.WriteLine($"# {name}: {string.Join("; ", chosen.Select(static item => item.Name))}");

			foreach (var carrier in Gate.Carriers)
			{
				var plain  = Parser.Load(text, "", carrier, "nomemo", out var whyPlain);
				var design = plain is null ? null : Parser.Load(text, "", carrier, "partmemo lookmemo turnmemo", out whyPlain);

				if (plain is null || design is null)
				{
					refused.Add($"{name} {carrier}: {whyPlain}");

					continue;
				}

				// The same inputs on every carrier; what of the design is written in the parser, counted as the families count it.
				var sites  = string.Join(" ", Sites.Select(site => site.Label + "=" + Gate.Occurrences(design.Source, site.Marker).ToString(CultureInfo.InvariantCulture)));
				var row    = new Row(name, carrier, "design", sites);
				var writer = new Writer(new Random(Gate.Stable(seed, name)), chosen);

				for (var i = 0; i < inputs; i++)
				{
					var input    = writer.Input();
					var baseline = plain.Answer(input);

					row.Count(input, false, baseline, design.Answer(input));
					compared++;
				}

				Console.WriteLine(row);

				if (row.Different > 0)
					failures.Add($"{name} {carrier}: {row.Different} different");
			}

			GC.Collect();
			GC.WaitForPendingFinalizers();
		}

		Console.WriteLine();
		Console.WriteLine($"# compared {compared} inputs; grammars the generator refused: {refused.Count}");

		foreach (var one in refused)
			Console.WriteLine("refused " + one);

		if (failures.Count == 0)
		{
			Console.WriteLine("random: PASS (every design row 0 different)");

			return 0;
		}

		Console.WriteLine("random: FAIL");

		foreach (var failure in failures)
			Console.WriteLine("  " + failure);

		return 1;
	}

	/// <summary>A random subset of the pool in a random order: one to four alternatives of <c>Top</c>, two or more of <c>V</c>.</summary>
	static List<Item> Choose(Random random)
	{
		var tops   = Pool.Where(static item => item.Top).OrderBy(_ => random.Next()).Take(1 + random.Next(4)).ToList();
		var values = Pool.Where(static item => !item.Top).OrderBy(_ => random.Next()).Take(2 + random.Next(Pool.Count(static item => !item.Top) - 1)).ToList();

		return [.. tops, .. values];
	}

	/// <summary>The grammar: the alternatives chosen, the base of <c>V</c> at a random place among its own, and the helpers they call.</summary>
	static string Text(string name, List<Item> chosen)
	{
		var text   = new StringBuilder();
		var random = new Random(Gate.Stable(chosen.Count, name));
		var values = chosen.Where(static item => !item.Top).SelectMany(static item => item.Alternatives).ToList();

		values.Insert(random.Next(values.Count + 1), "n: Token.Number => @(n)");

		text.Append("trivia = { (' ' | '\\t' | '\\r' | '\\n')* }\n\nnamespace Token\n{\n\ttrivia = none\n\n\tNumber = ['0'..'9']+\n}\n\n");
		text.Append($"// {name}: {string.Join("; ", chosen.Select(static item => item.Name))}\n");
		text.Append("Start : @string = s: Top & eof => @(s)\n\n");
		text.Append("Top : @string\n\t= " + string.Join("\n\t| ", chosen.Where(static item => item.Top).SelectMany(static item => item.Alternatives)) + "\n\n");
		text.Append("V : @string\n\t= " + string.Join("\n\t| ", values) + "\n\n");

		foreach (var helper in chosen.SelectMany(static item => item.Needs).Distinct(StringComparer.Ordinal).OrderBy(static one => one, StringComparer.Ordinal))
			text.Append(Helpers[helper]).Append("\n\n");

		text.Append("parse Start\n");

		return text.ToString();
	}

	/// <summary>Writes sentences of a random grammar, then changes them as the families' inputs are changed.</summary>
	internal sealed class Writer(Random random, List<Item> chosen)
	{
		readonly Item[] _tops   = chosen.Where(static item => item.Top).ToArray();
		readonly Item[] _values = chosen.Where(static item => !item.Top).ToArray();
		Budget _budget = new(0);

		internal Random Random => random;

		internal string Input()
		{
			_budget = new Budget(random.Next(2, 36));

			var top = _tops[random.Next(_tops.Length)];

			return Inputs.Shaped(random, top.Sentence(this, random.Next(1, 6)), Alphabet);
		}

		internal List<string> V(int depth)
		{
			if (depth <= 0 || random.Next(100) < 25 || !_budget.Take(3))
				return [Inputs.Pick(random, "1", "2", "1234567")];

			return _values[random.Next(_values.Length)].Sentence(this, depth);
		}

		internal List<string> C(int depth)
		{
			return Then(V(depth), "=", V(depth));
		}

		internal List<string> E(int depth)
		{
			var tokens = random.Next(5) == 0 ? Then(["~"], V(depth)) : V(depth);

			while (_budget.Take(2) && random.Next(100) < 50)
			{
				var roll = random.Next(3);

				tokens = roll == 0 && depth > 0 ? Then(tokens, "?", E(depth - 1), ":", V(depth)) : Then(tokens, roll == 1 ? "+" : "*", V(depth));
			}

			return tokens;
		}

		internal List<string> List(int depth)
		{
			var tokens = Then(["<"], V(depth));

			while (random.Next(100) < 40 && _budget.Take(2))
				tokens = Then(tokens, ",", V(depth));

			return Then(tokens, ">");
		}

		internal List<string> Around(string open, List<string> inside, string close)
		{
			return Then([open], inside, close);
		}

		internal List<string> Then(List<string> first, params object[] rest)
		{
			var tokens = new List<string>(first);

			foreach (var one in rest)
			{
				if (one is string token)
					tokens.Add(token);
				else
					tokens.AddRange((List<string>)one);
			}

			return tokens;
		}
	}
}
