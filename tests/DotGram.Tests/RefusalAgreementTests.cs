using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// One refusal, one sentence: a grammar refuses an input in the same words whichever way it is read —
/// by methods, by the engine, on the tape or the immediate carrier, traced — and whatever it is read
/// from — a string, a reader, a stream, bytes held whole, a list of segments or a sequence of them —
/// and whether the collection is parsed whole or its elements are yielded.
/// </summary>
/// <remarks>
/// <para>
/// Each grammar here is compiled in every rendering, and each input is read through every form the
/// rendering publishes. Every refusal is then a sentence and a place: a match's <c>Error</c> and its
/// <c>Position</c>, or what a form that throws says before <c>at</c> and after it. The sentences of one
/// input are one sentence; its places are one place, as an offset where the form counts offsets and as
/// a line and a column where it counts segments; and an input every form accepts is the same value in
/// every form, a recovered element's message included.
/// </para>
/// <para>
/// The shapes are the ones the forms once worded differently: a choice whose literal run gave way to
/// the alternative after it, a choice that passed alternatives over on their first character, a
/// repetition that could not begin where a buffer was refused, a collection that ends where its
/// element is refused, offset 0, the fewest elements of <c>Row+</c>, a lexeme as the element a yield
/// hands over, a streamed parse over segments, and a recovered element's message.
/// </para>
/// </remarks>
public sealed class RefusalAgreementTests
{
	sealed record Rendering(string Name, bool Direct, CarrierKind Carrier, bool Trace);

	static readonly Rendering[] Renderings =
	[
		new("direct",        true,  CarrierKind.Auto,      false),
		new("engine",        false, CarrierKind.Auto,      false),
		new("tape",          true,  CarrierKind.Deferred,  false),
		new("engine-tape",   false, CarrierKind.Deferred,  false),
		new("immediate",     true,  CarrierKind.Immediate, false),
		new("traced",        true,  CarrierKind.Auto,      true),
		new("traced-engine", false, CarrierKind.Auto,      true),
	];

	/// <summary>
	/// A grammar, what publishes it, and the inputs it is read from; segments joined by '|'. Every publication
	/// reads one collection, but for those <c>Apart</c> names, each of which reads a rule of its own. Beside the
	/// inputs given, every input over <c>Alphabet</c> up to <c>Max</c> characters long.
	/// </summary>
	sealed record Shape(string Grammar, bool Segmented, params string[] Given)
	{
		public string[] Apart { get; init; } = [];

		public string Alphabet { get; init; } = "";

		public int Max { get; init; }

		public IEnumerable<string> Inputs
		{
			get
			{
				var all   = new List<string>(Given);
				var layer = new List<string> { "" };

				for (var n = 0; n <= Max && Alphabet.Length > 0; n++)
				{
					all.AddRange(layer);
					layer = [.. layer.SelectMany(one => Alphabet.Select(c => one + c))];
				}

				return all.Distinct();
			}
		}
	}

	static readonly Dictionary<string, Shape> Shapes = new()
	{
		// A literal run gives way to the alternative after it, and all three tie where none begins.
		["ties"] = new(
			"""
			Row  : @int   = ("ab" | "ac" | 'b' & 'x'?) & ';' => @(1)
			Rows : @int[] = Row*
			parse Row
			parse Rows
			parse Rows as Bytes stream bytes
			parse Rows as Each yield
			parse Rows as EachBytes stream bytes yield
			""",
			false, "1", "ab;1", "ab;a", "", "ab;ab;", "b") { Apart = ["Row"], Alphabet = "abcx;", Max = 4 },

		// A choice that passes its first alternative over on the character standing there.
		["skipped"] = new(
			"""
			X   = 'a' & 'z'
			Row = (X | 'b' | "cd" | "ce") & eof
			parse Row
			""",
			false, "q", "az", "c", "azx"),

		// A lexeme the publication reads from the top, with looks in it: where nothing called it, a look names nothing,
		// neither itself nor what its body wanted, as outside a lexeme. The engine compiled the rule's states as a
		// lexeme's and named the look as written, `Expected ?!"ab".`, or the literal of a positive look's body.
		["looksFromTheTop"] = new(
			"""
			Row = ?!"ab" & ('a' & ?=("bcd"))? & ['a'..'d']+ & ("zy")? & ';'
			parse Row
			""",
			false, "ab;", "abz", "abcd;", "a;", "z") { Alphabet = "abcdz;", Max = 3 },

		// A look inside a lexeme another rule calls, refused past where the lexeme began: nothing names it there — no
		// lexeme's name stands in for it — and it names nothing, as the methods said. The engine said the look as written,
		// `Expected ?!'z'.`; inside a recovering repetition that went into the recovered element's message, a value.
		["lookPastLexemeStart"] = new(
			"""
			Word = ['a'..'d']+ & ?!'z'
			Row  = Word & ';' & Word? & ';'
			parse Word
			parse Row
			""",
			false, "az", "ab;", "a;az") { Apart = ["Word", "Row"], Alphabet = "abz;", Max = 4 },
		["lookPastLexemeStartRecovered"] = new(
			"""
			Item  : @string   = 'a' & ?!'x' & ['a'..'c'] => @("i")
			Start : @string[] = Item* recover ';' => @(parserMessage)
			parse Item
			parse Start
			parse Start as Each yield
			""",
			false, "ax;ab", "ab;ax;") { Apart = ["Item"], Alphabet = "abx;", Max = 4 },

		// A recovered element at the place the reading began, after something before the repetition was refused there:
		// its message is what the element wanted, not what was wanted before its turn began
		// (A_recovered_element_says_what_its_own_turn_wanted).
		["recoveredAtTheStart"] = new(
			"""
			Row  : @string   = 'a' & 'b' & ';' => @("r")
			Body : @string[] = Row* recover ';' => @(parserMessage)
			Rows : @string[] = ?!'k' & ('m' & 'm')? & r: Body & eof => @(r)
			parse Rows
			""",
			false, "x;", "mx;", "ab;x;", "x;ab;") { Alphabet = "abmx;", Max = 3 },

		// A choice that keeps no way back to the alternatives after the first on the character standing there: where the
		// parse comes back for them, a turn of the repetition refused where it began is named in every form, a buffer's too.
		["wayBack"] = new(
			"""
			Row = ("ab"* | "aa") & 'c'
			parse Row
			""",
			false, "b", "abb", "aab") { Alphabet = "abc", Max = 3 },

		// A rule that is nothing but a look, named where it refused, in every form.
		["lookRule"] = new(
			"""
			Row  = Not & Tail
			Not  = ?!'a'
			Tail = ['a'..'c']+
			parse Row
			""",
			false, "a", "b") { Alphabet = "abc", Max = 3 },

		// A refusal tied where the reading began, before a call the reader scans first and gives back what it recorded:
		// what was tied there before the call stays. The methods' reader kept no count of it, as nothing was named
		// there yet, and the call that matched took it back: `Expected ',' or end of input.` on `*`.
		["givenBackAtTheStart"] = new(
			"""
			S  : @int   = ['a'..'z']+ => @(1) | none => @(0)
			Ss : @int[] = S & (',' & S)*
			parse Ss
			""",
			false, "*", ",*", "a,*") { Alphabet = "a,*", Max = 3 },

		// A choice that keeps no way back to the alternatives after the first on the character standing there, inside
		// braces: what they want is not said, since nothing would come back for them (A_choice_s_way_back_is_kept).
		["wayBackBraced"] = new(
			"""
			Row = { 'a'* | 'b' } & 'c'
			parse Row
			""",
			false, "d") { Alphabet = "abcd", Max = 3 },

		// A look outside any lexeme refuses where it began and names nothing: neither itself, nor what its body wanted,
		// nor what its body read and gave back. The engine read a look of one character as a test and named it, kept what
		// a positive look's body wanted, and recorded what a negative look's body gave back.
		["looks"] = new(
			"""
			Row  = ?!'a' & ?=("b" & "c") & ?!("bc"+ & 'b') & Tail
			Tail = ['a'..'c']+ & ';'
			parse Row
			""",
			false, "bc;", "a", "bcb;", "bd") { Alphabet = "abc;", Max = 4 },

		// A lexeme a publication also reads from the top, named where another rule calls it: the engine's call of it,
		// which builds a value, named it nowhere, while the methods named it.
		["calledPublication"] = new(
			"""
			Row  : @string = w: Word & ';' => @(w)
			Word : @string = ['a'..'b'] => @("w")
			parse Row
			find Word
			""",
			false, "c", ";") { Apart = ["FindWord"], Alphabet = "ab;c", Max = 2 },

		// A rule that reads one lexeme, named where a repetition of it could not begin.
		["lexeme"] = new(
			"""
			Row  = ("ab" | "ac" | 'b' & 'x'?) & ';'
			Rows = Row*
			parse Rows
			parse Rows as Bytes stream bytes
			""",
			false, "1", "ab;1", "ab;a"),

		// Optional lexemes, each named where its turn could not begin.
		["optional"] = new(
			"""
			T = C? & E? & ('d' | W)
			C = 'c' & 'x'
			E = 'e' & 'y'
			W : @int = t: ['g'..'z']+ => @(1)
			parse T
			""",
			false, "q", "cq", "cx!", "cxeyd") { Alphabet = "cxeydg", Max = 4 },

		// The fewest elements, at offset 0 and after one.
		["fewest"] = new(
			"""
			Row  : @int   = "ab" & ';' => @(1)
			Rows : @int[] = Row+
			parse Rows
			parse Rows as Bytes stream bytes
			parse Rows as Each yield
			parse Rows as EachBytes stream bytes yield
			""",
			false, "x", "", "ab;x", "ab;", "a") { Alphabet = "ab;x", Max = 4 },

		// A lexeme of a value type as the element a yield hands over.
		["valued"] = new(
			"""
			Num  : @int   = ['0'..'9']+ => @(1)
			Nums : @int[] = Num*
			parse Nums
			parse Nums as Each yield
			parse Nums as EachBytes stream bytes yield
			""",
			false, "x", "12x", ""),

		// A lexeme that builds a string, at least one of it.
		["words"] = new(
			"""
			Word  : @string   = ['a'..'z']+ => @("w")
			Words : @string[] = Word+
			parse Words
			parse Words as Each yield
			""",
			false, "1", "ab1", ""),

		// A recovered element's message, over text.
		["recovered"] = new(
			"""
			Item  : @string   = 'a' & 'b' => @("i") | 'a' & 'c' => @("j")
			Start : @string[] = Item* recover ';' => @(parserMessage)
			parse Start
			parse Start as Each yield
			""",
			false, "ab;x;ac", "ax;ab", "ab") { Alphabet = "abcx;", Max = 4 },

		// Shapes a review found the forms worded apart, each read over every short input of its alphabet: a look either
		// way before a repetition's turn, a repetition inside another, lexemes that tie, a guard, an optional run
		// before a repetition, a back-reference, and empty segments. A negative look inside a repetition that ends
		// a lexeme (`(?!"end" & ['a'..'z'])+`) is still worded apart over a buffer read by methods: docs/syntax.md §7.5.
		["lookNeg"] = new(
			"""
			Row  = ?!"ab" & ['a'..'z'] & 'x' | "ab" & 'y'
			Rows = Row*
			parse Rows
			parse Rows as Bytes stream bytes
			""",
			false, "abz", "q", "ax", "abyq", "zxab", "aby", "abx", "a") { Alphabet = "abxyz", Max = 4 },
		["lookPos"] = new(
			"""
			Row  = ?=('a' & 'b') & ['a'..'z']+ & ';' | 'c' & ';'
			Rows = Row*
			parse Rows
			parse Rows as Bytes stream bytes
			""",
			false, "ab;", "ac;", "c", "abc;x") { Alphabet = "abc;", Max = 4 },
		["nested"] = new(
			"""
			Item  = ('a' | 'b')+ & (',' & ('a' | 'b')+)* & ';'
			Items = (Item & ' '*)*
			parse Items
			parse Items as Bytes stream bytes
			""",
			false, "ab,a;", "ab,;", "ab,a; a", "a,b,c;", "  ") { Alphabet = "ab,; ", Max = 4 },
		["tieLexemes"] = new(
			"""
			A    = "ab"
			B    = "ac"
			C    = 'a' & ['0'..'9']
			Row  = (A | B | C) & ';'
			Rows = Row*
			parse Rows
			parse Rows as Bytes stream bytes
			""",
			false, "a", "ax", "ab;a", "a1;ad") { Alphabet = "abc1;", Max = 4 },
		["tieLexemesYield"] = new(
			"""
			A    = "ab"
			B    = "ac"
			Row  : @int   = (A | B | 'a' & ['0'..'9']) & ';' => @(1)
			Rows : @int[] = Row*
			parse Rows
			parse Rows as Each yield
			parse Rows as EachBytes stream bytes yield
			""",
			false, "a", "ab;a") { Alphabet = "abc1;", Max = 4 },
		["guard"] = new(
			"""
			Num  : @int   = d: ['0'..'9']+ => @(d.Length)
			Row  : @int   = n: Num & when @(n < 3) & ';' => @(n) | 'x' & ';' => @(0)
			Rows : @int[] = Row*
			parse Rows
			parse Rows as Each yield
			""",
			false, "1;", "123;", "12;x", "x;1234;") { Alphabet = "1x;", Max = 5 },
		["optionalRun"] = new(
			"""
			K    = 'k' & ['0'..'9']
			V    = 'v' & ['0'..'9']
			Row  = K? & V+ & (',' & K? & V+)* & ';'
			Rows = Row*
			parse Rows
			parse Rows as Bytes stream bytes
			""",
			false, "k1v1;", "k1;", "v1,", "v1,k1;", "k") { Alphabet = "kv1,;", Max = 5 },
		["backref"] = new(
			"""
			Q    = $q: '"'+ & ['a'..'z']* & $q
			Rows = (Q & ';')*
			parse Rows
			""",
			false, "\"a\";", "\"\"a\";", "\"a\"\";") { Alphabet = "\"a;", Max = 5 },
		["emptySegments"] = new(
			"""
			Row  : @int   = 'a' & ['a'..'z']* & eos => @(1)
			Rows : @int[] = Row*
			parse Rows
			parse Rows as Each yield
			""",
			true, "a||ab", "|a", "a|", "", "||") { Alphabet = "ab|", Max = 4 },
		["emptySegmentsOk"] = new(
			"""
			Row  : @int   = ['a'..'z']* & eos => @(1)
			Rows : @int[] = Row+
			parse Rows
			parse Rows as Each yield
			""",
			true, "a||ab", "|1", "1|", "", "||") { Alphabet = "a1|", Max = 4 },
		// Segments: the end of the input beside the element, at the first segment and the third.
		["segments"] = new(
			"""
			Row  : @int   = 'a' & ['a'..'z']* & eos => @(1)
			Rows : @int[] = Row*
			parse Rows
			parse Rows as Each yield
			""",
			true, "a|ab|1", "x", "a|ab"),

		// Segments, an element of one character.
		["segmentsItem"] = new(
			"""
			Start : @int[] = Item*
			Item  : @int   = 'a' & eos => @(1)
			parse Start
			parse Start as Each yield : @int
			""",
			true, "a|b", "b", "a|a"),

		// Segments, the fewest elements.
		["segmentsFewest"] = new(
			"""
			Row  : @int   = 'a' & ['a'..'z']* & eos => @(1)
			Rows : @int[] = Row+
			parse Rows
			parse Rows as Each yield
			""",
			true, "x", "a|ab|1"),

		// Segments read in stages, the last of which is refused.
		["stages"] = new(
			"""
			Feed : @int[] = rows: Row* recover eos & Tail & eof => @(rows)
			Row  : @int   = 'a' & eos => @(1)
			Tail = 'z' & eos
			parse Feed
			""",
			true, "a", "a|b", "a|z|a", "a|z") { Alphabet = "azb|", Max = 4 },

		// Segments, a recovered element's message.
		["segmentsRecovered"] = new(
			"""
			R    : @string   = 'a' & ['a'..'z']* & eos => @("r")
			Rows : @string[] = R* recover eos => @(parserMessage)
			parse Rows
			parse Rows as Each yield
			""",
			true, "a|1|a", "a|ab|1", "1") { Alphabet = "a1|", Max = 4 },
	};

	public static TheoryData<string> Names()
	{
		var names = new TheoryData<string>();

		foreach (var name in Shapes.Keys)
			names.Add(name);

		return names;
	}

	[Theory]
	[MemberData(nameof(Names))]
	public void A_refusal_is_one_sentence_in_every_rendering_and_carrier(string name)
	{
		var shape    = Shapes[name];
		var built     = Renderings.Select(rendering => (Rendering: rendering, Assembly: Build(shape, rendering))).ToArray();
		var byTheRule = !shape.Grammar.Contains("recover", StringComparison.Ordinal);
		var failures  = new List<string>();
		var asked     = 0;

		foreach (var input in shape.Inputs)
		{
			var answers = new List<(string Read, string Who, string? Direct, Answer Answer)>();

			foreach (var (rendering, assembly) in built)
				foreach (var (read, form, answer) in Ask(assembly, input, shape.Segmented))
					answers.Add((shape.Apart.Contains(read) ? read : "", $"{rendering.Name} {form}", rendering.Direct ? form : null, answer));

			asked += answers.Count;

			foreach (var one in answers.GroupBy(static one => one.Read))
			{
				var those = one.Select(static each => (each.Who, each.Answer)).ToList();

				// Where the readers say a refusal by the rule the engine still words it as it did, and a form a recognizer reads
				// says what it says: the sentence is one across the engine's renderings and one across each form's direct
				// renderings, and the place one across all. What the readers say is held to the rule by the parity census.
				if (byTheRule)
				{
					foreach (var machine in one.GroupBy(static each => each.Direct))
						Agree(failures, input, machine.Select(static each => (each.Who, each.Answer)).ToList(), static each => each.Said, "said");
				}
				else
					Agree(failures, input, those, static each => each.Said, "said");

				Agree(failures, input, those.Where(static each => each.Answer.Place is not null && !each.Answer.Lines).ToList(), static each => each.Place, "placed");
				Agree(failures, input, those.Where(static each => each.Answer.Place is not null && each.Answer.Lines).ToList(), static each => each.Place, "placed by line");
			}
		}

		TestContext.Current.TestOutputHelper?.WriteLine($"{name}: {asked} answers held to one another.");

		Assert.True(asked > 0);
		Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
	}

	/// <summary>
	/// A choice that keeps no way back to its alternatives after the first, where none of them can begin on the character
	/// standing there, keeps it in a reading that records: what they want is said where the parse comes back for them, as
	/// the methods' reader, which keeps every way back, says it. Over a string here; every form of it is held to one
	/// sentence by the shape <c>wayBack</c>. Where the passed-over alternative stood beside an entry cut at once, the engine
	/// said nothing at all (ReentryTests, <c>cutnamed</c>).
	/// </summary>
	[Theory]
	[InlineData("b",   "no@0 Expected \"ab\", 'c' or \"aa\".")]
	[InlineData("",    "no@0 Expected \"ab\", 'c' or \"aa\".")]
	[InlineData("aab", "no@2 Expected 'c'.")]
	[InlineData("abb", "no@2 Expected \"ab\" or 'c'.")]
	public void A_choice_s_way_back_is_kept(string input, string expected)
	{
		const string Grammar = """
			Row = ("ab"* | "aa") & 'c'
			parse Row
			""";

		foreach (var rendering in Renderings)
		{
			var result   = GramCompiler.Compile(Grammar, Options(rendering, buffered: false));
			var assembly = EmittedCode.Compile(result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
			var match    = EmittedCode.Match(assembly, "Grammar", "TryParseRow", input);

			Assert.Equal(expected, $"no@{match.Position} {match.Error}");
		}
	}

	/// <summary>
	/// A recovered element's message is what was wanted where it stopped since its turn began, in every rendering and
	/// carrier. At the place the reading began, where a refusal names nothing until one is tied, what was tied there
	/// before the turn — the optional before the repetition — was counted as nothing said, and so as the turn's:
	/// `Expected "mm", end of input or Row.`
	/// </summary>
	[Theory]
	[InlineData("x;",    "Expected end of input or Row at 1:1.")]
	[InlineData("ab;x;", "r|Expected end of input or Row at 1:4.")]
	public void A_recovered_element_says_what_its_own_turn_wanted(string input, string expected)
	{
		foreach (var rendering in Renderings)
		{
			var result   = GramCompiler.Compile(Shapes["recoveredAtTheStart"].Grammar, Options(rendering, buffered: false));
			var assembly = EmittedCode.Compile(result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
			var parse    = assembly.GetType("Grammar")!.GetMethods()
				.Single(static one => one.Name == "TryParseRows" && one.GetParameters() is [{ ParameterType: var type }] && type == typeof(string));
			var match    = parse.Invoke(null, [input])!;
			var value    = (string[])match.GetType().GetProperty("Value")!.GetValue(match)!;

			var said     = string.Join("|", value);

			Assert.True(said == expected, $"{rendering.Name}: {said}");
		}
	}

	/// <summary>
	/// Over tokens a refusal names the tokens a group can begin with, never the numbers the kinds are read as: the engine
	/// printed a repetition of a choice of kinds as written, <c>(('\u0004' | '\u0005')+ | '\u0002')+</c>. Every rendering
	/// and carrier says the one sentence the methods said, which names the tokens.
	/// </summary>
	[Fact]
	public void A_refusal_over_tokens_names_no_kind_by_its_number()
	{
		const string Grammar = """
			trivia = { ' '* }
			namespace Lexical
			{
				trivia = none
				Word = { ['a'..'z']+ }
				Num  = { ['0'..'9']+ }
			}
			Start = '(' & (((Lexical.Word | Lexical.Num)+ | '-')+ | Lexical.Num)+ & ')'
			parse Start
			""";

		foreach (var rendering in Renderings)
		{
			var options = Options(rendering, buffered: false);

			options.Lexical = true;

			var result   = GramCompiler.Compile(Grammar, options);
			var assembly = EmittedCode.Compile(result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
			var match    = EmittedCode.Match(assembly, "Grammar", "TryParseStart", "(  )");

			Assert.True(match.Error == "Expected Word, Num or '-'." && match.Position == 3, $"{rendering.Name}: {match.Position} {match.Error}");
		}
	}

	/// <summary>
	/// A buffered yield over a trace build tells the sink of the refusal it throws, as every other form
	/// tells it, in the words it throws: the sink was handed nothing of an element a reader refused.
	/// </summary>
	[Fact]
	public void A_traced_yield_tells_its_sink_what_it_refused()
	{
		const string members = """
			public sealed class Heard : GramTrace
			{
				public string Said = "";

				public override void Rejected(long position, string message)
				{
					Said += position + " " + message + ";";
				}
			}

			public static string Rejections(global::System.Func<object?> read)
			{
				var heard = new Heard();

				using (Tracing(heard))
				{
					try
					{
						read();
					}
					catch (global::System.FormatException)
					{
					}
				}

				return heard.Said;
			}
			""";

		foreach (var direct in new[] { true, false })
		{
			var result = GramCompiler.Compile(Shapes["ties"].Grammar, Options(new Rendering("traced", direct, CarrierKind.Auto, true), buffered: true));

			Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

			var assembly = EmittedCode.Compile(
				result.Sources[0].Text, "Grammar", declarationMembers: "\n#nullable enable\n" + members,
				sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
			var host     = assembly.GetType("Grammar")!;
			var each     = host.GetMethods().Single(one => one.Name == "Each" && one.GetParameters()[0].ParameterType == typeof(TextReader));
			var heard    = (string)host.GetMethod("Rejections")!.Invoke(null, [new Func<object?>(() =>
			{
				var parameters = each.GetParameters();
				var arguments  = new object?[parameters.Length];

				arguments[0] = new StringReader("ab;1");

				for (var i = 1; i < arguments.Length; i++)
					arguments[i] = Type.Missing;

				return ((IEnumerable)each.Invoke(null, arguments)!).Cast<object>().ToList();
			})])!;

			// Row is published as well, and named all the same where the collection calls it.
			Assert.Equal("3 Expected Row or end of input.;", heard);
		}
	}

	static GramCompilerOptions Options(Rendering rendering, bool buffered)
	{
		return new GramCompilerOptions
		{
			ClassName      = "Grammar",
			Direct         = rendering.Direct,
			Carrier        = rendering.Carrier,
			Trace          = rendering.Trace,
			BufferedInput  = buffered,
			BufferedBytes  = buffered,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		};
	}

	static Assembly Build(Shape shape, Rendering rendering)
	{
		// A grammar that names `eos` reads segments, which the buffered and byte forms do not (GRAM4050).
		var result = GramCompiler.Compile(shape.Grammar, Options(rendering, buffered: !shape.Segmented));

		EmittedCode.Quiet(result.Diagnostics, GramCompiler.BufferedUnsupported, GramCompiler.BufferedOnEngine, "GRAM5001");

		return EmittedCode.Compile(
			result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	/// <summary>
	/// What one form answered: the value where it read one, or the sentence and the place where it refused —
	/// <c>Lines</c> where the place is a line and a column.
	/// </summary>
	sealed record Answer(string Said, string? Place, bool Lines);

	static void Agree(
		List<string> failures, string input, List<(string Who, Answer Answer)> answers, Func<Answer, string?> part, string what)
	{
		var groups = answers.GroupBy(one => part(one.Answer)).ToList();

		if (groups.Count <= 1)
			return;

		var said = new StringBuilder($"\"{input}\" is not {what} alike:");

		foreach (var group in groups)
			said.Append(Environment.NewLine).Append("  ").Append(group.Key ?? "null").Append("  <= ")
				.Append(string.Join(", ", group.Select(static one => one.Who).Take(6)))
				.Append(group.Count() > 6 ? $" and {group.Count() - 6} more" : "");

		failures.Add(said.ToString());
	}

	/// <summary>
	/// Every form the host publishes that takes a carrier of the input and nothing it must be told: what it
	/// reads (its name without <c>Try</c> and <c>Parse</c>), the form, and what it answered.
	/// </summary>
	static IEnumerable<(string Read, string Form, Answer Answer)> Ask(Assembly assembly, string input, bool segmented)
	{
		var host     = assembly.GetType("Grammar")!;
		var segments = segmented ? input.Split('|') : null;
		var text     = segmented ? string.Join("\n", segments!) : input;

		foreach (var method in host.GetMethods(BindingFlags.Public | BindingFlags.Static).OrderBy(static one => one.ToString(), StringComparer.Ordinal))
		{
			var parameters = method.GetParameters();

			if (parameters.Length == 0 || parameters.Skip(1).Any(static one => !one.IsOptional))
				continue;

			var over = parameters[0].ParameterType;

			object? argument = over switch
			{
				_ when over == typeof(string)                             => segmented ? null : text,
				// Lines read from a reader end where its text ends: an empty segment at the end, or no segment at all, is
				// no line there, so the reader is not read the same input as the list.
				_ when over == typeof(TextReader) && segmented && segments!.Any(static one => one.Length == 0) => null,
				_ when over == typeof(TextReader)                         => new StringReader(text),
				_ when over == typeof(Stream)                             => new MemoryStream(Encoding.UTF8.GetBytes(text)),
				_ when over == typeof(byte[])                             => Encoding.UTF8.GetBytes(text),
				_ when over == typeof(ReadOnlyMemory<byte>)               => new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(text)),
				_ when over == typeof(IReadOnlyList<string>) && segmented => segments,
				_ when over == typeof(IEnumerable<string>) && segmented   => segments!.Select(static one => one),
				_                                                         => null,
			};

			if (argument is null)
				continue;

			var arguments = new object?[parameters.Length];

			arguments[0] = argument;

			for (var i = 1; i < arguments.Length; i++)
				arguments[i] = Type.Missing;

			var read = method.Name.StartsWith("Try", StringComparison.Ordinal) ? method.Name[3..] : method.Name;

			read = read.StartsWith("Parse", StringComparison.Ordinal) ? read[5..] : read;

			yield return (read, $"{method.Name}({over.Name})", Answered(method, arguments, segmented));
		}
	}

	static Answer Answered(MethodInfo method, object?[] arguments, bool lines)
	{
		try
		{
			var result = method.Invoke(null, arguments);

			if (result is not null && result.GetType() is { IsGenericType: true } type && type.Name.StartsWith("Match", StringComparison.Ordinal))
			{
				if ((bool)type.GetProperty("IsSuccess")!.GetValue(result)!)
					return new Answer("accepted " + Values(type.GetProperty("Value")!.GetValue(result)), null, false);

				var error    = (string)type.GetProperty("Error")!.GetValue(result)!;
				var position = Convert.ToString(type.GetProperty("Position")!.GetValue(result), System.Globalization.CultureInfo.InvariantCulture);

				return new Answer(Unstopped(error), position, false);
			}

			return new Answer("accepted " + Values(result), null, false);
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is FormatException format)
		{
			return Thrown(format.Message, lines);
		}
		catch (FormatException format)
		{
			return Thrown(format.Message, lines);
		}
	}

	/// <summary>A message a form throws: the sentence, and the place after its last <c>at</c>.</summary>
	static Answer Thrown(string message, bool lines)
	{
		var at = message.LastIndexOf(" at ", StringComparison.Ordinal);

		Assert.True(at > 0 && message.EndsWith('.'), message);

		return new Answer(message[..at], message[(at + " at ".Length)..^1], lines);
	}

	static string Unstopped(string error)
	{
		return error.EndsWith('.') ? error[..^1] : error;
	}

	/// <summary>
	/// A value as the forms are held to it: a sequence item by item, a yield's included, and the bytes a byte form
	/// hands over for the text a string form hands over, as that text.
	/// </summary>
	static string Values(object? value)
	{
		if (value is byte[] bytes)
			return Encoding.UTF8.GetString(bytes);

		if (value is IEnumerable sequence and not string)
			return "[" + string.Join("|", sequence.Cast<object?>().Select(static one => one?.ToString())) + "]";

		return value?.ToString() ?? "null";
	}
}
