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
/// The rows and the family of <see cref="ScanCharacterTests"/>, and how each is held to the semantics: shared with
/// DotGram.Tests.Slow, which reads every row in every rendering and the family, where DotGram.Tests reads the rows in two.
/// </summary>
public sealed partial class ScanCharacterTests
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

	/// <summary>
	/// Every input every way of reading answers otherwise than the semantics, one line each: every rendering where
	/// <paramref name="everyRendering"/>, else the reader on the immediate carrier and the engine on the tape, each over a
	/// string and a reader.
	/// </summary>
	static List<string> Disagreements(string grammar, string[] inputs, bool everyRendering)
	{
		var graph    = GrammarNormalizer.Normalize(GrammarBinder.Bind(GramParser.Parse(GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance)).File));
		var start    = graph.Rules.First(static rule => rule.Name == "Start");
		var expected = inputs.Select(input => ReferenceInterpreter.Parses(graph, start, input)).ToArray();
		var wrong    = new List<string>();

		foreach (var direct in new[] { true, false })
			foreach (var carrier in new[] { CarrierKind.Immediate, CarrierKind.Deferred })
				foreach (var buffered in new[] { false, true })
				{
					if (!everyRendering && (!buffered || carrier != (direct ? CarrierKind.Immediate : CarrierKind.Deferred)))
						continue;

					var result = GramCompiler.Compile(grammar + "\nparse Start\n", new GramCompilerOptions
					{
						ClassName     = "Grammar",
						CSharpScanner = RoslynCSharpScanner.Instance,
						Direct        = direct,
						Carrier       = carrier,
						BufferedInput = buffered,
					});

					Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

					var way = $"{(direct ? "reader" : "engine")} {carrier}{(buffered ? " buffered" : "")}";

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

	static bool Read(Assembly assembly, string input, bool buffered)
	{
		var type  = assembly.GetType("Grammar")!;
		var match = buffered
			? type.GetMethod("TryParseStart", [typeof(TextReader), typeof(int?), typeof(int?)])!.Invoke(null, [new StringReader(input), 1, null])!
			: type.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;

		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!;
	}
}
