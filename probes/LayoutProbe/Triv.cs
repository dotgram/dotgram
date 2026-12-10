using System.Text;

namespace LayoutProbe;

/// <summary>What the small language of blocks by indentation is read into, and the run that shows it under three rules.</summary>
public static class Triv
{
	/// <summary>A statement as text: its words, and its block in braces.</summary>
	public static string Show(string head, string[]? block)
	{
		return block is null ? head : head + "{" + string.Join("; ", block) + "}";
	}

	sealed record Case(string Text, string Expected, string What);

	static readonly Case[] Cases =
	[
		new("a b\nc\n", "a b; c", "two statements"),
		new("a:\n  b\n  c\nd\n", "a{b; c}; d", "a block"),
		new("a:\n    b:\n        c\n    d\ne\n", "a{b{c}; d}; e", "blocks nested"),
		new("a\n    b\n", "refused", "a deeper line where no block opens"),
		new("a:\n    b\n      c\n", "refused", "a deeper line inside a block"),
		new("a:\n    b\n  c\n", "refused", "a line back at a column no block has"),
		new("  a\n", "refused", "the first line indented"),
		new("a:\nb\n", "refused", "a colon and no block"),
		new("a:\n    b\n# note\n\n    c\nd\n", "a{b; c}; d", "a comment at column 0 and a blank line inside a block"),
		new("a:\n    b\n          # note\n    c\n", "a{b; c}", "a comment deeper than its block"),
		new("a:\n# note\n\n    b\n", "a{b}", "a comment and a blank line before a block's first line"),
		new("a:  # opens\n    b   # says\n", "a{b}", "comments after statements"),
		new("# head\n\na\n\n  # tail\n", "a", "comments and blank lines around"),
		new("a:\n    b\n    \n    c", "a{b; c}", "a line of spaces, and no line break at the end"),
		new("a:\r\n    b\r\n\r\n    c\r\n", "a{b; c}", "line breaks of two characters"),
	];

	/// <summary>The three rules, each a grammar and what its support type is told.</summary>
	static readonly (string Name, string Grammar, bool Whole)[] Rules =
	[
		("today", "TrivToday.gram", false),
		("no trivia after newline", "Triv.gram", true),
		("first column that is not trivia", "TrivColumn.gram", true),
	];

	public static int Run(string here)
	{
		var bad     = 0;
		var answers = new string[Rules.Length][];

		for (var rule = 0; rule < Rules.Length; rule++)
		{
			var (name, grammar, whole) = Rules[rule];
			string[]? first = null;

			foreach (var reading in Reading.All)
			{
				var members  = File.ReadAllText(Path.Combine(here, "HostTriv.cs.txt")) + (whole ? File.ReadAllText(Path.Combine(here, "HostTrivWhole.cs.txt")) : "");
				var compiled = Compiled.Of(File.ReadAllText(Path.Combine(here, grammar)), "TrivGrammar", members, reading);
				var run      = compiled.Method<Func<string, Layout, string>>("Run");
				var wholeAt  = whole ? compiled.Method<Func<string, int, int>>("WholeAt") : null;
				var said     = new string[Cases.Length];

				foreach (var told in compiled.Told.Where(static one => !one.Contains(" Info ", StringComparison.Ordinal)))
					Console.Error.WriteLine($"[{name}, {reading}]   {told}");

				for (var index = 0; index < Cases.Length; index++)
				{
					var text   = Cases[index].Text;
					var layout = new Layout(text);

					if (wholeAt is not null)
						layout.Skipping(position => wholeAt(text, position));

					said[index] = run(text, layout);

					if (layout.Depth != 0 && !said[index].StartsWith("refused", StringComparison.Ordinal))
						said[index] += " (blocks left open)";
				}

				if (first is null)
				{
					first = said;
				}
				else if (!first.SequenceEqual(said))
				{
					bad++;

					Console.WriteLine($"{name}: {reading} differs from {Reading.All[0]}");

					for (var index = 0; index < Cases.Length; index++)
						if (first[index] != said[index])
							Console.WriteLine($"    {Quoted(Cases[index].Text)}: {said[index]} where the first reading said {first[index]}");
				}
			}

			answers[rule] = first!;
		}

		for (var index = 0; index < Cases.Length; index++)
		{
			var one = Cases[index];

			Console.WriteLine($"{index + 1,2}. {one.What}: {Quoted(one.Text)}");

			for (var rule = 0; rule < Rules.Length; rule++)
			{
				var said    = answers[rule][index];
				var refused = said.StartsWith("refused", StringComparison.Ordinal);
				var right   = one.Expected == "refused" ? refused : said == one.Expected;

				Console.WriteLine($"      {Rules[rule].Name,-32} {(right ? "  " : "!!")} {said}");

				// The proposed rule is the one held to what is expected.
				if (rule == 1 && !right)
					bad++;
			}
		}

		Console.WriteLine();
		Console.WriteLine(bad == 0
			? $"the proposed rule reads all {Cases.Length} as expected, the same in four readings; '!!' marks where another rule does not"
			: $"{bad} WRONG");

		return bad == 0 ? 0 : 1;
	}

	static string Quoted(string text)
	{
		var quoted = new StringBuilder("\"");

		foreach (var one in text)
			quoted.Append(one switch { '\n' => "\\n", '\r' => "\\r", _ => one.ToString() });

		return quoted.Append('"').ToString();
	}
}
