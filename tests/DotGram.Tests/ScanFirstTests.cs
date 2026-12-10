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
/// refusal, a choice that names its set over the call, a spaced grammar, and RFC 3986's path, a repetition of a
/// choice that is more than one character on <c>%</c>. Each is read by the reader and by the engine over both
/// carriers, and the reader is also held to the reference semantics.
/// </remarks>
public sealed class ScanFirstTests
{
	/// <param name="Quiet">Whether the call is scanned in the quiet reading alone, the engine reading the rule as one scan.</param>
	sealed record Row(string Name, string Grammar, string Alphabet, string[] Inputs, bool Quiet = false);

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
			["1;", "1.5;", "1.;", "x;", ";", "1.x", "(1;)", "(x"]),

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
			var engine = Build(grammar, carrier, direct: false, null);
			var reader = Build(grammar, carrier, direct: true, row.Quiet);

			foreach (var input in Inputs(row))
			{
				var expected = (EmittedCode.Match(engine, "Grammar", "TryParseStart", input), EmittedCode.Outcome(engine, "Grammar", "TryParseStart", input));
				var actual   = (EmittedCode.Match(reader, "Grammar", "TryParseStart", input), EmittedCode.Outcome(reader, "Grammar", "TryParseStart", input));

				Assert.True(
					expected.Equals(actual),
					$"{row.Name}, {carrier}, \"{Escaped(input)}\": the engine says {expected}, the reader {actual}");

				Assert.True(
					actual.Item1.IsSuccess == ReferenceInterpreter.Parses(graph, start, input),
					$"{row.Name}, {carrier}, \"{Escaped(input)}\": the reader says {actual.Item1.IsSuccess}");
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

	/// <param name="quiet">Whether the call is scanned in the quiet reading alone; null for the engine, which is not asked.</param>
	static Assembly Build(string grammar, CarrierKind carrier, bool direct, bool? quiet)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", Carrier = carrier, Direct = direct, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var source = Assert.Single(result.Sources).Text;

		if (quiet is { } alone)
		{
			var scans = ScannedFirst.Matches(source).Select(static one => one.Groups["quiet"].Success).ToList();

			Assert.True(
				scans.Count > 0 && scans.TrueForAll(one => one == alone),
				$"Expected a call scanned first{(alone ? " in the quiet reading alone" : " in both readings")}, in:\n{grammar}");
		}

		return EmittedCode.Compile(source);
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
