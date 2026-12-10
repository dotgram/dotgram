using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What the witnesses the analysis shows are and how the parser reads them: shared with DotGram.Tests.Slow, which
/// reads every witness, where DotGram.Tests reads one of each family.
/// </summary>
public sealed partial class ExponentialRepetitionTests
{
	/// <summary>Rules whose repetition in <c>R</c> reads a text in two ways, each with the witness it is told with.</summary>
	static readonly (string Rules, string Witness)[] Shown =
	[
		("R = (('a' | 'a' & 'a')+)* & 'b'", "'a' 'a'"),
		("R = ('x'+)* & 'b'",                "'x' 'x'"),
		("R = ('x'+)+ & 'b'",                "'x' 'x'"),
		("R = (\"xy\" | \"xy\")* & 'b'",     "'x' 'y'"),
		("R = ('a' | 'a' & 'a')+ & 'b'",     "'a' 'a'"),

		// Through a call: what a rule reads is read where it is called.
		("X = 'x'+\nR = X* & 'b'", "'x' 'x'"),

		// A bounded repetition inside is written out turn by turn, and still cuts two ways.
		("R = ('x'{1,2})* & 'b'", "'x' 'x'"),

		// A choice of two that can both read nothing is two ways to read nothing, between two letters.
		("R = ('a' & ('b'? | 'c'?) & 'd')* & ';'", "'a' 'd'"),

		// One character read by either of two rules is two readings where it is not the whole turn.
		("X = 'x'\nY = 'x'\nR = ((X | Y) & 'z')* & 'b'", "'x' 'z'"),

		// Trivia the author joined with `~` is no seam, and is read as any call is.
		("trivia = 'a'*\nR = (trivia ~ 'a')* ~ 'b'", "'a' 'a'"),

		// Braces that never succeed never commit: a count the input sets can fail after any reading.
		("R = $q:{ 'q'+ } ~ ':' ~ { ('a' | 'a' & 'a'){#q,} } ~ 'b'", "'a' 'a'"),

		// What follows a repetition inside braces or a look can fail, and asks for another reading.
		("R = { (('a' | 'a' & 'a')+ & 'c')* } & 'b'", "'a' 'a'"),
		("R = (?=(('a' | 'a' & 'a')+ & 'c')) & 'a'+ & 'b'", "'a' 'a'"),

		// A line end read whole or as two: the shape of four examples' blank lines.
		("R = ([' ']* & eol)* & '!'", "'\\r' '\\n'"),

		// Braces that read one way inside are read as what they hold: their run read to its end, and beside them
		// another way to read the same text. The Markdown study's shape, plain and through a rule with a parameter.
		("T = { ['a'..'z']+ } | any\nR = T+ & '!'", "['a'..'z']"),
		("T = { ['a'..'z']+ } | any\nP(c) = (?!c & T)+ & c\nR = P('!')", "['a'..'z']"),
		("R = ({ \"ab\" } | 'a' & 'b')+ & '!'", "'a' 'b'"),
		("C = { \"--\" & [^ '\\n']* }\nR = (C | any)+ & '!'", "'-' '-'"),
		("W = { ['a'..'z'] & ['0'..'9']* }\nR = (W | ['a'..'z'] & ['0'..'9'])+ & '!'", "['a'..'z'] ['0'..'9']"),

		// The witness is what both readings read at each step: after the braced run, only what the run left.
		("W = { ['a'..'z']+ }\nR = (W & ['0'..'9' | 'a'..'z'] | ['a'..'z'] & ['0'..'9' | 'a'..'z'])+ & '!'", "['a'..'z'] ['0'..'9']"),
	];

	/// <summary>
	/// Every grammar these tests show a witness of in characters: the rows above, and those told below. The unbraced
	/// address is not among them, since its witness has a letter of braces in it that is no character; nor is a count
	/// by a length, which cannot be read apart from what binds the length.
	/// </summary>
	public static TheoryData<string> Witnessed()
	{
		var data = new TheoryData<string>();

		// The count the input sets reads a length bound before it in its rule, and is not read alone.
		foreach (var (rules, _) in Shown)
			if (!rules.Contains("#q", StringComparison.Ordinal))
				data.Add(rules + "\nparse R\n");

		data.Add(SpacedWords);
		data.Add(TemplateRun);
		data.Add(DeadTurn);
		data.Add("R = (\"xy\" | \"xy\"){2,} & 'b'\nparse R\n");
		data.Add("R = (\"xy\" | \"xy\"){3,} & 'b'\nparse R\n");

		return data;
	}

	/// <summary>
	/// One of each family of <see cref="Witnessed"/>: a repetition of repetitions, one through a call, one inside braces,
	/// braces read as what they hold, and the folding white space told below.
	/// </summary>
	public static TheoryData<string> WitnessedSample()
	{
		return new TheoryData<string>
		{
			"R = (('a' | 'a' & 'a')+)* & 'b'\nparse R\n",
			"X = 'x'+\nR = X* & 'b'\nparse R\n",
			"R = { (('a' | 'a' & 'a')+ & 'c')* } & 'b'\nparse R\n",
			"T = { ['a'..'z']+ } | any\nR = T+ & '!'\nparse R\n",
			SpacedWords,
		};
	}

	/// <summary>
	/// A warning that is not true fails a build that treats warnings as errors, so each witness these tests show is held
	/// to the parser the grammar compiles to, by methods and in the engine: the repetition, read alone and every reading
	/// of it refused, hands over at least two readings that end where the witness does. The engine takes a choice of
	/// two equal literals for one, and reads <c>("xy" | "xy")</c> one way; methods, which a parser is compiled as unless
	/// it needs the engine, read it both ways.
	/// </summary>
	static void ReadTwoWays(string grammar)
	{
		var told = Assert.Single(Analyse(grammar).Found);

		Assert.NotNull(told.Text);

		foreach (var direct in grammar.Contains("\"xy\" | \"xy\"", StringComparison.Ordinal) ? new[] { true } : [true, false])
		{
			var readings = Readings(grammar, told, direct);

			Assert.True(readings >= 2, $"{(direct ? "By methods" : "In the engine")} '{told.Loop}' reads \"{told.Text}\" in {readings} ways:\n{grammar}");
		}
	}

	/// <summary>The probe's host: how many of the readings handed to it end at each length.</summary>
	const string Probe = """
		public static readonly System.Collections.Generic.Dictionary<int, long> Ends = new System.Collections.Generic.Dictionary<int, long>();
		static bool Tick(string read) { return Tick(read.Length); }
		static bool Tick(System.ReadOnlySpan<char> read) { return Tick(read.Length); }
		static bool Tick(int length) { Ends[length] = Ends.TryGetValue(length, out var count) ? count + 1 : 1; return false; }
		""";

	/// <summary>
	/// How many readings of the told repetition, read alone from the start of its witness's text, end where that text
	/// does: a guard after it notes each one and refuses it, so that every reading is handed over. A refused input is
	/// read more than once, and the count is taken for one of those times: as a multiple of how often one character,
	/// read one way, is handed over by the same parser.
	/// </summary>
	static double Readings(string grammar, ExponentialRepetition.Told told, bool direct)
	{
		var probe    = $"{grammar}\nZz = x: {Written(told.Loop)} & when @(Tick(x))\nZo = x: any & when @(Tick(x))\nparse Zz\nparse Zo\n";
		var compiled = GramCompiler.Compile(probe, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			Direct         = direct,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var parser = EmittedCode.Compile(compiled.Sources[0].Text, "Grammar", declarationMembers: Probe, sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text));
		var type   = parser.GetType("Grammar")!;
		var ends   = (Dictionary<int, long>)type.GetField("Ends", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

		ends.Clear();
		type.GetMethod("TryParseZo", [typeof(string)])!.Invoke(null, ["a"]);

		var once = ends.TryGetValue(1, out var single) ? single : 0;

		Assert.True(once > 0, $"One character was never handed over:\n{probe}");

		ends.Clear();
		type.GetMethod("TryParseZz", [typeof(string)])!.Invoke(null, [told.Text]);

		return ends.TryGetValue(told.Text!.Length, out var readings) ? (double)readings / once : 0;
	}

	/// <summary>
	/// A repetition written back in the grammar's notation, every group in parentheses, so that it reads the same
	/// written alone in a rule of its own; the trivia woven at a seam is written as the call it is.
	/// </summary>
	static string Written(Node node)
	{
		switch (node)
		{
			case Node.Literal or Node.Element:
				return node.ToString();

			case Node.Sequence(var parts):
			{
				var text = new StringBuilder();

				foreach (var part in parts)
				{
					if (part is Node.Glue)
					{
						text.Append(" ~ ");

						continue;
					}

					if (text.Length > 0 && !text.ToString().EndsWith(" ~ ", StringComparison.Ordinal))
						text.Append(" & ");

					text.Append(Written(part));
				}

				return $"({text})";
			}

			case Node.Choice { Selection: null } choice:
				return $"({string.Join(" | ", choice.Nodes.Select(Written))})";

			case Node.Repeat(var body, var min, var max):
			{
				var turn = Written(body);

				return (min, max) switch
				{
					(0, null) => $"({turn})*",
					(1, null) => $"({turn})+",
					(0, 1)    => $"({turn})?",
					_         => $"({turn}){{{min},{max}}}",
				};
			}

			case Node.Call(var called, { Count: 0 }):
				return called.Name;

			case Node.Atomic(var body):
				return $"{{ {Written(body)} }}";

			case Node.Lookahead(var positive, var body):
				return $"{(positive ? "?=" : "?!")}{Written(body)}";

			case Node.Capture(_, var body):    return Written(body);
			case Node.Marked(var body, _):     return Written(body);
			case Node.Construct(var body, _):  return Written(body);
			case Node.Bind(_, var body, _):    return Written(body);

			default:
				throw new NotSupportedException($"'{node}' is not written back here.");
		}
	}

	const string SpacedWords = "Cfws = ' '+\nW = { ['a'..'z']+ }\nR = (Cfws? & W & Cfws?)+ & ';'\nparse R\n";

	const string TemplateRun =
		"LiteralChar = ['a'..'z' | '0'..'9']\n" +
		"Pct = '%' & ['0'..'9'] & ['0'..'9']\n" +
		"Literals = (LiteralChar | Pct)+\n" +
		"Part = Literals | '{' & ['a'..'z']+ & '}'\n" +
		"R = Part* & eof\n" +
		"parse R\n";

	const string DeadTurn = "R = ((\"xy\" | \"xy\")+ & ['b'..'a'] | 'z')* & eof\nparse R\n";

	internal static ExponentialRepetition.Result Analyse(string grammar, bool lexical = false)
	{
		var graph = Graph(grammar, lexical, out var split);

		return ExponentialRepetition.Check(graph, split);
	}

	/// <summary>The graph the compiler builds, and the grammar cut in two where that was asked for and done.</summary>
	internal static RecognitionGraph Graph(string grammar, bool lexical, out LexicalSplit? split)
	{
		var parsed = GramCompiler.Read(grammar, RoslynCSharpScanner.Instance);

		Assert.DoesNotContain(parsed.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var model = GrammarBinder.Bind(parsed.File, null, grammar.Length);
		var graph = GrammarNormalizer.Normalize(model, scanner: RoslynCSharpScanner.Instance);

		Assert.DoesNotContain(graph.Diagnostics, static one => one.Severity == GramSeverity.Error);

		split = lexical ? LexicalSplit.Of(graph) : null;

		if (lexical)
			Assert.NotNull(split);

		return graph;
	}
}
