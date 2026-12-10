using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule read by a scan keeps the character it stands on in one local, and a choice whose
/// alternatives all begin with a character loads it once for all of them. Whatever reads another
/// character into it — an alternative that reads further before it refuses, a look ahead, the look
/// behind a word literal carries in a grammar with a <c>wordboundary</c> — must not leave the next
/// alternative, or what follows the look, comparing the wrong one.
/// </summary>
/// <remarks>
/// <para>
/// It did: <c>('a' &amp; ['x'..'y'] | 'b') &amp; 'b'</c> read <c>ab</c>, the <c>b</c> after the
/// <c>a</c> taken for the second alternative's own; <c>'-' &amp; ("no" | '-')</c> read <c>-n</c>;
/// <c>=a o=</c> was refused where <c>("no" | 'a')</c> stood before whitespace and <c>'o'</c>, and a
/// look over such a rule answered the other way round. The reader and the engine read the rule
/// again in place where the scan refused, which hid the refusals, but took a scan that read for
/// its word, and a look has nothing to read again.
/// </para>
/// <para>
/// Every way of reading is held to <see cref="ReferenceInterpreter"/>: the reader, the engine and
/// the flat method, both carriers, the string form and the buffered one, on the rows below and on
/// a family of small grammars of the same shapes, with and without a word boundary and trivia.
/// </para>
/// <para>
/// The two rows of <c>=a o=</c> and two of the family's seeds, 1 and 3, already agree where the
/// refused scan is read again in place; they stay for the shape the defect was first seen in. Every
/// other row, and seeds 2 and 4, failed before the scan read the character again.
/// </para>
/// </remarks>
public sealed class ScanCharacterTests
{
	public static TheoryData<string, string[]> Rows => new()
	{
		{
			"""
			wordboundary = [\p{L}]
			trivia = { ' '* }
			Other = '=' & ("no" | 'a') & 'o' & '='
			Start = Other*
			""",
			["=a o=", "=ao=", "=a o =", "=no o=", "=a\to=", "=aa o=", "= a o=", "=a o==a o="]
		},
		{
			"""
			wordboundary = [\p{L}]
			trivia = { ' '* }
			Other = '=' & ("no" | 'a')+ & 'o' & '='
			Start = Other
			""",
			["=a o=", "=ao=", "=no o=", "=a no o=", "= a o="]
		},
		{
			"""
			wordboundary = [\p{L}]
			Other = '-' & ("no" | '-')
			Start = Other
			""",
			["-n", "-nx", "--", "-no"]
		},
		{
			"""
			Other = ('a' & ['x'..'y'] | 'b') & 'b'
			Start = Other
			""",
			["ab", "axb", "bb", "ayb"]
		},
		{
			"""
			Other = ('a' & ?=['x'..'y'] & ['b'..'z'] | 'b') & 'b'
			Start = Other
			""",
			["ab", "axb", "bb", "abb"]
		},
		{
			"""
			Item  = ['a'..'z'] | '%' & ['0'..'9' | 'A'..'F'] & ['0'..'9' | 'A'..'F'] | ':'
			Start = Item+ & '@'
			""",
			["%4:@", "%41@", "a:b@", "%:@", "%4@"]
		},
		{
			"""
			wordboundary = [\p{L}]
			Other = '=' & ("no" | 'a') & '='
			Start = ?=Other & ['=' | 'a'..'z']+
			""",
			["=a=", "=no=", "=x="]
		},
		{
			"""
			wordboundary = [\p{L}]
			Other = '=' & ("no" | 'a') & '='
			Start = ?!Other & ['=' | 'a'..'z']+
			""",
			["=a=", "=no=", "=x="]
		},
		{
			"""
			Other = ('a' & ['x'..'y'] | 'b')+ & '='
			Start = Other
			""",
			["ab=", "ax=", "b=", "axb=", "aby="]
		},
		{
			"""
			Other = ('c' & ('a' | 'b') | 'd') & ['a'..'z']*
			Start = Other
			""",
			["cd", "ca", "d", "cbx", "dd"]
		},
		{
			"""
			Inner = 'a' | 'b'
			Other = ('c' & Inner | 'd') & ['a'..'z']*
			Start = Other
			""",
			["cd", "ca", "d", "cbx", "dd"]
		},
		{
			"""
			Other = (?=('a' & ['x'..'y'] | 'b') & ['a'..'b'])+ & '='
			Start = Other
			""",
			["ab=", "b=", "bb=", "a="]
		},
		{
			"""
			Other = (?=('a' & ['b'..'c']) & ['a'..'c'] | 'd') & ['a'..'z']*
			Start = Other
			""",
			["ad", "ab", "d", "dx", "ac"]
		},
	};

	[Theory]
	[MemberData(nameof(Rows))]
	public void Every_reading_agrees_with_the_semantics(string grammar, string[] inputs)
	{
		var wrong = Disagreements(grammar, inputs);

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}

	/// <summary>
	/// Small grammars of the shapes above, drawn by the seed: a word literal or not, an alternative
	/// that reads further than its first character or looks ahead, the choice once, optional or
	/// repeated, followed by a literal, read by itself, repeated or under a look either way.
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void A_family_of_choices_agrees_with_the_semantics(int seed)
	{
		var random = new Random(seed * 7919);
		var wrong  = new List<string>();

		for (var i = 0; i < 10; i++)
			wrong.AddRange(Disagreements(Grammar(random), Inputs(random)));

		Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(20)));
	}

	static readonly string[] Words     = ["\"no\"", "\"no\"i"];
	static readonly string[] Others    = ["'a'", "'-'", "\"ab\"", "'a' & ['x'..'y']", "'n' & ['x'..'y']", "'-' & ['a'..'z']", "'a' & ?=['x'..'y'] & ['a'..'z']"];
	static readonly string[] Counts    = ["", "?", "+", "*"];
	static readonly string[] Followers = ["'o'", "\"on\"", "'='", "'-'"];
	static readonly string[] Starts    = ["Other", "Other*", "Other & Start?", "?=Other & Any+", "?!Other & Any+"];
	static readonly string[] Pieces    = ["=", "no", "NO", "n", "a", "ab", "ax", "nx", "-", "-a", "o", "on", " ", "  ", "\t"];

	static string Grammar(Random random)
	{
		var text   = new StringBuilder();
		var word   = Words[random.Next(Words.Length)];
		var other  = Others[random.Next(Others.Length)];
		var choice = random.Next(2) == 0 ? $"({word} | {other})" : $"({other} | {word})";

		if (random.Next(4) != 0)
			text.Append("wordboundary = [\\p{L}]\n");

		if (random.Next(2) == 0)
			text.Append("trivia = { ' '* }\n");

		text.Append($"Other = '=' & {choice}{Counts[random.Next(Counts.Length)]} & {Followers[random.Next(Followers.Length)]} & '='\n");
		text.Append($"Start = {Starts[random.Next(Starts.Length)]}\n");
		text.Append("Any   = ['=' | '-' | ' ' | 'a'..'z' | 'A'..'Z']\n");

		return text.ToString();
	}

	static string[] Inputs(Random random)
	{
		var inputs = new List<string> { "=no o=", "=a o=", "=ab o=", "=- o=", "=a on=", "=ax o=", "=nx==", "=-a-=", "=a==", "=n-=", "=ao=" };

		for (var i = 0; i < 30; i++)
		{
			var input = new StringBuilder("=");
			var count = random.Next(1, 5);

			for (var j = 0; j < count; j++)
				input.Append(Pieces[random.Next(Pieces.Length)]);

			input.Append('=');

			if (random.Next(4) == 0)
				input.Append(input.ToString());

			inputs.Add(input.ToString());
		}

		return [.. inputs.Distinct(StringComparer.Ordinal)];
	}

	/// <summary>Every input every way of reading answers otherwise than the semantics, one line each.</summary>
	static List<string> Disagreements(string grammar, string[] inputs)
	{
		var graph    = GrammarNormalizer.Normalize(GrammarBinder.Bind(GramParser.Parse(GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance)).File));
		var start    = graph.Rules.First(static rule => rule.Name == "Start");
		var expected = inputs.Select(input => ReferenceInterpreter.Parses(graph, start, input)).ToArray();
		var wrong    = new List<string>();

		foreach (var direct in new[] { true, false })
			foreach (var carrier in new[] { CarrierKind.Immediate, CarrierKind.Deferred })
				foreach (var buffered in new[] { false, true })
				{
					var result = Compiled(grammar, direct, carrier, buffered);

					Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

					var way = $"{string.Join("+", MachineAxis.Machines(result))} {carrier}{(buffered ? " buffered" : "")}";

					CollectibleContext.Run(
						nameof(ScanCharacterTests),
						EmittedCode.Image(Assert.Single(result.Sources).Text),
						assembly =>
						{
							for (var i = 0; i < inputs.Length; i++)
							{
								var whole = Read(assembly, inputs[i], buffered: false);

								if (whole != expected[i])
									wrong.Add($"{way}, string: \"{inputs[i]}\" read {whole}, the semantics say {expected[i]}\n{grammar}");

								if (!buffered)
									continue;

								var window = Read(assembly, inputs[i], buffered: true);

								if (window != expected[i])
									wrong.Add($"{way}, TextReader: \"{inputs[i]}\" read {window}, the semantics say {expected[i]}\n{grammar}");
							}
						});
				}

		return wrong;
	}

	/// <summary>
	/// The grammar built for methods, lowered to the flat machine where it can be, or for the engine with nothing
	/// lowered: the engine is held to the semantics even where the shape is simple enough to be read flat.
	/// </summary>
	static GramCompilation Compiled(string grammar, bool direct, CarrierKind carrier, bool buffered)
	{
		var options = new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Direct        = direct,
			Carrier       = carrier,
			BufferedInput = buffered,
		};

		return MachineAxis.Compile(grammar + "\nparse Start\n", options, lowers: direct);
	}

	/// <summary>
	/// Every row is read by the engine where the engine is asked for, and the rows read by methods reach both the flat
	/// machine and the methods between them.
	/// </summary>
	[Fact]
	public void The_readings_reach_every_machine()
	{
		var reached = new SortedSet<string>(StringComparer.Ordinal);
		var wrong   = new List<string>();

		foreach (var row in Rows)
		{
			var grammar = row.Data.Item1;

			foreach (var direct in new[] { true, false })
				foreach (var buffered in new[] { false, true })
				{
					var machines = MachineAxis.Machines(Compiled(grammar, direct, CarrierKind.Immediate, buffered));

					if (!direct && !machines.SequenceEqual(["engine"]))
						wrong.Add($"the engine{(buffered ? " buffered" : "")} is {string.Join("+", machines)}:\n{grammar}");

					reached.UnionWith(machines);
				}
		}

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
		Assert.Equal(["engine", "flat", "methods"], reached);
	}

	static bool Read(Assembly assembly, string input, bool buffered)
	{
		var type  = assembly.GetType("Grammar")!;
		var match = buffered
			? type.GetMethod("TryParseStart", [typeof(TextReader), typeof(int?), typeof(int?)])!.Invoke(null, [new StringReader(input), 1, null])!
			: type.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;

		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!;
	}
}
