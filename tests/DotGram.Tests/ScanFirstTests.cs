using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A call of a rule that has a scanner, read by the reader with the scan first and the rule's method only where
/// the method's records are wanted (Machine.ScanFirst): in the quiet reading where the scan refused, and in the
/// reading that records, of a rule the engine scans first too, where it refused or matched short of where it
/// read to. The reader must answer as the engine does, which scans such a rule first and always did: what was
/// read, how far, and what a refusal says and where.
/// </summary>
/// <remarks>
/// The rows are the shapes the protocol has to keep: a lexeme whose scanner reports a reach past where it
/// matched (an optional fraction the input ends inside), a call that matches past where a refusal was recorded
/// before it, a rule the engine reads as one scan (scanned in the quiet reading alone), a rule that says its own
/// refusal, a choice that names its set over the call, a spaced grammar, RFC 3986's path, a repetition of a choice
/// that is more than one character on <c>%</c>, four repetitions whose class turns a scanner passes over, and a
/// repetition that recovers, which has no quiet reading. Each is read by the reader and by the engine over both
/// carriers, and the reader is also held to the reference semantics where they read the grammar.
/// </remarks>
public sealed class ScanFirstTests
{
	/// <param name="Quiet">
	/// Whether the call is scanned in the quiet reading alone, the engine reading the rule as one scan; null where the
	/// row's calls are scanned both ways.
	/// </param>
	/// <param name="Engine">
	/// Whether the engine's words are the reader's: a rule's own refusal is said where the reader calls the rule, and
	/// the engine names the rule there, scanned first or not.
	/// </param>
	/// <param name="Members">What the host declares beside the grammar, where it calls any.</param>
	/// <param name="Reference">Whether the reference semantics read the grammar: they do not recover, nor ask the host.</param>
	sealed record Row(
		string Name, string Grammar, string Alphabet, string[] Inputs, bool? Quiet = false, bool Engine = true, string? Members = null,
		bool Reference = true);

	static readonly Row[] Rows =
	[
		new("fraction",
			"""
			Num   = ['0'..'9']+ & ('.' & ['0'..'9']+)?
			Start : @int = Num & ',' & Num & ';' => @(1)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"12.,;()x",
			["1,2;", "1.5,2;", "1.,2;", "1.x,2;", "1.5,2.", "1.5,2.;", "12", "1,", ",", "(1,2;)", "(1.5,", "1.5,2.5"]),

		// What the call recorded where it ended is given back, and with it what was recorded before the call
		// nearer than that: the refusal of `!` stands short of where `Num` ends.
		new("matched past a refusal",
			"""
			Num   = ['0'..'9']+ & ('.' & ['0'..'9']+)?
			Start : @int = ('1' & '!')? & Num & ';' => @(1)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"12.!;()",
			["12;", "1!2;", "1!", "1", "12", "12.", "12.5", "1.5;", "1!2.;", "(12;)", "(1"]),

		new("one scan",
			"""
			Digits = ['0'..'9']+
			Letters = ['a'..'z']+
			Start : @int = Digits & ';' => @(1)
			      | Letters & ';' => @(2)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"1a;()",
			["1;", "a;", "12a;", "a1", ";", "(1;)", "(a", "1"],
			Quiet: true),

		new("says its refusal",
			"""
			Num on fail "Expected a number." = ['0'..'9']+ & ('.' & ['0'..'9']+)?
			Start : @int = Num & ';' => @(1)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"1.;()x",
			["1;", "1.5;", "1.;", "x;", ";", "1.x", "(1;)", "(x"],
			Engine: false),

		new("named in a choice",
			"""
			Num   = ['0'..'9']+ & ('.' & ['0'..'9']+)?
			Name  = ['a'..'z']+ & ('-' & ['a'..'z']+)?
			Start : @int = Num & ';' => @(1)
			      | Name & ':' => @(2)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"1.a-;:()",
			["1;", "a:", "1.5;", "a-b:", "a-:", "1.:", "a;", "-", "(a-b:)", "(1."]),

		new("spaced",
			"""
			trivia = { ' '* }
			Num   = { ['0'..'9']+ & ('.' & ['0'..'9']+)? }
			Start : @int = Num & '+' & Num => @(1)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"1. +()",
			["1+2", " 1 + 2 ", "1.5 + 2.", "1. + 2", "1 +", "( 1 + 2 )", "1 2", "+"]),

		new("path",
			"""
			Hex     = ['0'..'9' | 'a'..'f']
			Pchar   = ['a'..'z' | ':'] | '%' & Hex & Hex
			Segment = Pchar*
			Start : @int = ('/' & Segment)+ & ';' => @(1)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"/ab:%0fG;()",
			["/;", "/ab/c;", "/a%0f;", "/a%0g;", "/a%0", "/a%", "/a", "a;", "(/a;)", "//;"]),

		// A lexeme tried in order that refuses after reading: the quiet reading takes the scan's refusal and goes on to
		// the next alternative without reading the text again with the method.
		new("refused after reading",
			"""
			Float = ['0'..'9']+ & '.' & ['0'..'9']+
			Int   = ['0'..'9']+
			Item  : @int = Float & ',' => @(1)
			      | Int & ',' => @(2)
			      | '(' & inner: Item & ')' => @(inner)
			Start : @int = Item* & ';' => @(1)
			""",
			"12.,;()",
			["1,;", "1.5,;", "12,3.25,7,;", "1.,;", "1.,2,;", "1;", ".5,;", "(1.5,)2,;", "12.5,", "1"],
			Quiet: null),

		// A scanner passes over the class turns of a repetition as the readers do: a literal tried before the class,
		// one whose case partner the class holds, a look before it with a counted minimum, a literal past the BMP.
		new("ignoring case before the class",
			"""
			Seg   = ("%2F"i | ['a'..'c'] | 'x' & 'y')*
			Start : @int = Seg & ';' => @(1)
			      | Seg & ',' => @(2)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"%2Ffabcxy;,()",
			["abc;", "%2f;", "%2Fab,", "xy;", "x;", "%2;", "a%2Fb,", "(ab;)", ";", "abx"]),

		new("a case partner in the class",
			"""
			Seg   = { ("ab"i | ['c'..'e' | 'B'] | '%' & ['0'..'9'])* }
			Start : @int = Seg & ';' => @(1)
			      | Seg & ',' => @(2)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"aAbBcde%09;,()",
			["ab;", "AB;", "aB,", "Bc;", "%0;", "%x;", "a;", "cdeab,", "(%9;)", "Ab"]),

		new("a look before the class",
			"""
			Seg   = (?!"ab" & ['a'..'c'] | 'x' & 'y'){2,}
			Start : @int = Seg & ';' => @(1)
			      | Seg & ',' => @(2)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"abcxy;,()",
			["ca;", "bb;", "ab;", "xyc,", "a;", "cab;", "(cc;)", "bab,", "xy"],
			// Where Seg refuses at the start, the engine names it alone and the reader names the '(' beside it, as both
			// did before a reader scanned first: the words of the two machines are another line's to bring together.
			Engine: false),

		new("past the BMP after the class",
			"""
			Seg   = (['a'..'c'] | "x😀")+ & 'z'?
			Start : @int = Seg & ';' => @(1)
			      | Seg & ',' => @(2)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			"abcx😀z;,()",
			["a;", "x😀;", "abx😀z,", "x;", "az;", "z;", "(a😀;)", "ax\uD83D;"]),

		// A repetition that recovers, which has no quiet reading: the elements it could not read come back in order,
		// each with where it was and what it wanted there, as the engine hands them back.
		new("recovering",
			"""
			Num    = ['0'..'9']+ & ('.' & ['0'..'9']+)?
			Field : @string = t: ['a'..'z']+ & '=' & Num & ';' => @(Text(t))
			Start : @string = fields: Field* recover ';' => @(Bad(parserText, parserOrdinal, parserMessage)) & eof => @(string.Join(",", fields))
			""",
			"ab=1.;",
			["a=1;b=2.5;", "a=1;b=;c=3;", "a=1.;b=2;", "=;x=9;", "a=1;b=", "a=1.5", "a=x;b=2;"],
			Members: """
				static string Text(string text) { return text; }
				static string Text(global::System.ReadOnlySpan<char> text) { return text.ToString(); }
				static string Bad(string text, int ordinal, string message) { return "!" + text + "@" + ordinal + "/" + message; }
				static string Bad(global::System.ReadOnlySpan<char> text, int ordinal, string message) { return Bad(text.ToString(), ordinal, message); }
				""",
			Reference: false),
	];

	public static TheoryData<string> RowNames
	{
		get
		{
			var rows = new TheoryData<string>();

			foreach (var row in Rows)
				rows.Add(row.Name);

			return rows;
		}
	}

	[Theory]
	[MemberData(nameof(RowNames))]
	public void The_reader_answers_as_the_engine(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";
		var graph   = Normalized(grammar);
		var start   = graph.Rules.First(rule => rule.Name == "Start");

		foreach (var carrier in new[] { CarrierKind.Deferred, CarrierKind.Immediate })
		{
			var engine = Build(grammar, carrier, direct: false, null, row.Members);
			var reader = Build(grammar, carrier, direct: true, row.Quiet, row.Members);

			foreach (var input in Inputs(row))
			{
				// The reader says a refusal by the rule and the engine still words it as it did: the answers, not the words.
				var expected = Answer(engine, input) with { Error = null };
				var actual   = Answer(reader, input) with { Error = null };

				Assert.True(
					expected.Equals(actual) || !row.Engine && expected.IsSuccess == actual.IsSuccess,
					$"{row.Name}, {carrier}, \"{Escaped(input)}\": the engine says {expected}, the reader {actual}");

				Assert.True(
					!row.Reference || actual.IsSuccess == ReferenceInterpreter.Parses(graph, start, input),
					$"{row.Name}, {carrier}, \"{Escaped(input)}\": the reader says {actual.IsSuccess}");
			}
		}
	}

	/// <summary>
	/// A trace build is told of every rule entered, and a counted one counts every entry: neither scans a call
	/// first, so the reader is what it was.
	/// </summary>
	[Fact]
	public void A_traced_or_counted_reader_calls_the_method()
	{
		var grammar = Rows.Single(one => one.Name == "fraction").Grammar + "\nparse Start\n";

		foreach (var options in new[]
		{
			new GramCompilerOptions { ClassName = "Grammar", Direct = true, Trace = true, CSharpScanner = RoslynCSharpScanner.Instance },
			new GramCompilerOptions { ClassName = "Grammar", Direct = true, CountRules = true, CSharpScanner = RoslynCSharpScanner.Instance },
		})
		{
			var result = GramCompiler.Compile(grammar, options);

			EmittedCode.Quiet(result.Diagnostics);

			Assert.DoesNotContain(result.Sources, source => ScannedFirst.IsMatch(source.Text));
		}
	}

	/// <summary>
	/// The quiet reading asks no method after a scan that refused: the method would refuse where the scan did, having
	/// read the same text again.
	/// </summary>
	[Fact]
	public void A_quiet_reading_asks_no_method_after_a_scan_that_refused()
	{
		var grammar = Rows.Single(one => one.Name == "refused after reading").Grammar + "\nparse Start\n";
		var result  = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", Direct = true, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var source = Assert.Single(result.Sources).Text;

		Assert.Contains("Scan_DotGram_Float(text, p", source, StringComparison.Ordinal);
		Assert.Matches(@"q\d+ = failure\.Quiet \? -1 : Read(Given)?_Float\(p\);", source);
		Assert.DoesNotMatch(@"failure\.Quiet \? Read_Float\(p\)", source);
	}

	/// <summary>
	/// What a parse answers: whether, how far, what a refusal says, its outcome, and the value where it is a string
	/// (what a recovering row's elements were read and handed back as).
	/// </summary>
	static (bool IsSuccess, string? Error, long Position, string Outcome, string? Value) Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return (match.IsSuccess, match.Error, match.Position, EmittedCode.Outcome(assembly, "Grammar", "TryParseStart", input), match.Value as string);
	}

	/// <param name="quiet">
	/// Whether the reader's calls are scanned in the quiet reading alone; null where they may be either. Not asked of the
	/// engine.
	/// </param>
	/// <param name="members">What the host declares beside the grammar, or null.</param>
	static Assembly Build(string grammar, CarrierKind carrier, bool direct, bool? quiet, string? members = null)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", Carrier = carrier, Direct = direct, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var source = Assert.Single(result.Sources).Text;

		if (direct)
		{
			var scans = ScannedFirst.Matches(source).Select(static one => one.Groups["quiet"].Success).ToList();
			var form  = quiet switch { true => " in the quiet reading alone", false => " in both readings", _ => "" };

			Assert.True(
				scans.Count > 0 && (quiet is not { } alone || scans.TrueForAll(one => one == alone)),
				$"Expected a call scanned first{form}, in:\n{grammar}");
		}

		return EmittedCode.Compile(source, declarationMembers: members);
	}

	/// <summary>A call the reader scans first (Machine.ScanFirst), and whether only the quiet reading does.</summary>
	static readonly Regex ScannedFirst = new(
		@"var q\d+ = (?<quiet>failure\.Quiet \? )?Scan_DotGram_\w+\(text, p", RegexOptions.CultureInvariant);

	/// <summary>The row's own inputs, and short random ones over its alphabet.</summary>
	static IEnumerable<string> Inputs(Row row)
	{
		var random = new Random(row.Name.Length * 7919 + row.Grammar.Length);
		var made   = new List<string>(row.Inputs) { "" };

		for (var i = 0; i < 150; i++)
		{
			var built = new StringBuilder();

			// Most begin as the row's own inputs do, so the call is reached at all.
			if (random.Next(4) != 0 && row.Inputs[random.Next(row.Inputs.Length)] is var opening)
				built.Append(opening, 0, Math.Min(3, opening.Length));

			for (var length = random.Next(10); length > 0; length--)
				built.Append(row.Alphabet[random.Next(row.Alphabet.Length)]);

			if (random.Next(2) == 0)
				built.Append(row.Inputs[random.Next(row.Inputs.Length)]);

			made.Add(built.ToString());
		}

		return made;
	}

	static RecognitionGraph Normalized(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}

	static string Escaped(string input)
	{
		return string.Concat(input.Select(c => c is < ' ' or > '~' ? $"\\u{(int)c:X4}" : c.ToString()));
	}
}
