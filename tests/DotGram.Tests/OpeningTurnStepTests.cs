using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A repetition whose turn opens ways of its own and only recognizes, stepped over by a replay rather
/// than called again turn by turn: every input answered as the reader that calls every turn again
/// answers it, and as the reference interpreter says, and a long run of turns refused after its last
/// one read in rule entries linear in its length.
/// </summary>
/// <remarks>
/// <para>
/// The shape is an open tag whose attributes may have a value: <c>'&lt;' &amp; Name &amp; Attr* &amp; ' '? &amp; '&gt;'</c>
/// with <c>Attr = ' ' &amp; Name &amp; (' '? &amp; '=' &amp; Name)?</c>. The value begins with the space the next
/// attribute begins with, so each turn may end two ways and opens a way of its own, and the loop keeps a
/// way per turn. On a tag that never reaches its <c>'&gt;'</c> every turn is given back in turn, and each
/// give-back replayed the rule from its start, calling every turn before it again: n(n+1)/2 entries of
/// <c>Attr</c>, two million at two thousand attributes.
/// </para>
/// <para>
/// Each grammar is compiled twice, once with the step and once with every such turn called again
/// (<c>Machine.CallsOpeningTurnsAgain</c>), for both carriers of the reader; whether it accepts, where it
/// stops, the value and the message must be the same. Beside the rows written out, grammars of the same
/// family are drawn at random.
/// </para>
/// </remarks>
public sealed class OpeningTurnStepTests
{
	/// <param name="Piece">What the ladder repeats after <paramref name="Prefix"/>: one turn of the repetition.</param>
	/// <param name="Quadratic">Whether the reader that calls every turn again reads the ladder in entries that grow with its square.</param>
	/// <param name="Reference">Whether the reference interpreter reads the grammar: it has no semantics for the classes of <c>Std</c>.</param>
	sealed record Row(string Name, string Grammar, string[] Pieces, string Prefix, string Piece, bool Quadratic = true, bool Reference = true);

	/// <summary>The m3 inline grammar's open tag, its rules copied as they are written there.</summary>
	const string OpenTag = """
		trivia = none

		Start          = { Item* } & eof
		Item           = OpenTag | any
		OpenTag        = '<' & TagName & Attribute* & HtmlSpace? & '/'? & '>'
		TagName        = AsciiLetter & ['a'..'z' | 'A'..'Z' | '0'..'9' | '-']*
		Attribute      = HtmlSpace & AttributeName & (HtmlSpace? & '=' & HtmlSpace? & AttributeValue)?
		AttributeName  = ['a'..'z' | 'A'..'Z' | '_' | ':'] & ['a'..'z' | 'A'..'Z' | '0'..'9' | '_' | '.' | ':' | '-']*
		AttributeValue = [^ ' ' | '\t' | '\n' | '\r' | '"' | '\'' | '=' | '<' | '>' | '`']+
		               | '\'' & [^ '\'']* & '\''
		               | '"' & [^ '"']* & '"'
		HtmlSpace      = Std.Blank & ('\n' & Std.Space*)? | '\n' & Std.Space*
		AsciiLetter    = ['a'..'z' | 'A'..'Z']
		""";

	static readonly string[] TagPieces = ["x", "<", "<x", " ", "k", "=", "v", "'", "\"", ">", "/", "\t", "\n", " k", " k='v'", " k=v"];

	static readonly Row[] Rows =
	[
		new("an attribute whose value begins with a space", """
			trivia = none

			Start = { Item* } & eof
			Item  = Tag | any
			Tag   = '<' & Name & Attr* & ' '? & '>'
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", TagPieces, "x <x", " k"),

		new("the m3 open tag, bare attributes", OpenTag, TagPieces, "x <x", " k", Reference: false),

		new("the m3 open tag, quoted values", OpenTag, TagPieces, "x <x", " k='v'", Reference: false),

		// What follows can take a turn back: a turn given up leaves its attribute to the tail, which
		// reads it and fails only at the '!' it then wants.
		new("a tail that reads a turn given back", """
			trivia = none

			Start = { Item* } & eof
			Item  = Tag | any
			Tag   = '<' & Name & Attr* & ' ' & Name & '!'
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", [.. TagPieces, "!", " k!"], "x <x", " k"),

		// At least one turn: the count of turns is held to the fewest, and no way is opened below it.
		new("one turn or more", """
			trivia = none

			Start = { Item* } & eof
			Item  = Tag | any
			Tag   = '<' & Name & Attr+ & ' '? & '>'
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", TagPieces, "x <x", " k"),

		// A rule that builds a value around the loop, whose turns build nothing.
		new("a value built around the turns", """
			trivia = none

			Start : @string = items: { Item* } & eof => @(string.Join("|", items))
			Item  : @string = tag: Tag => @(tag) | c: any => @(c.ToString())
			Tag   : @string = '<' & name: Name & Attr* & ' '? & '>' => @("<" + name + ">")
			Attr  = ' ' & Word & (' '? & '=' & Word)?
			Name  : string = ['a'..'z']+
			Word  = ['a'..'z']+
			""", TagPieces, "x <x", " k"),

		// Turns of a repetition inside the turns of another: both step, the outer over turns that hold
		// the inner's ways.
		new("turns inside turns", """
			trivia = none

			Start = { Item* } & eof
			Item  = Tag | any
			Tag   = '<' & Name & (Attr* & ';')* & ' '? & '>'
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", [.. TagPieces, ";", " k;"], "x <x", " k;"),

		// A turn that is a choice whose alternatives begin alike.
		new("a turn of a choice", """
			trivia = none

			Start = { Item* } & eof
			Item  = Tag | any
			Tag   = '<' & Name & Attr* & ' '? & '>'
			Attr  = ' ' & Name & '=' & Name | ' ' & Name
			Name  = ['a'..'z']+
			""", TagPieces, "x <x", " k"),

		// A group in braces inside the turn: what it decided is sealed, and the replay steps over it.
		new("a sealed group inside the turn", """
			trivia = none

			Start = { Item* } & eof
			Item  = Tag | any
			Tag   = '<' & Name & Attr* & ' '? & '>'
			Attr  = ' ' & { Name & ('-' & Name)? } & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", [.. TagPieces, "-", " k-v"], "x <x", " k"),
	];

	public static TheoryData<string> Names => new(Rows.Select(static row => row.Name));

	public static TheoryData<string> Ladders => new(Rows.Where(static row => row.Quadratic).Select(static row => row.Name));

	/// <summary>
	/// Every input answered by the reader that steps over the turns as by the one that calls them again —
	/// whether, how far, the value and the message — with both carriers; and accepted or refused as the
	/// reference interpreter says.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_input_is_answered_as_when_every_turn_is_called_again_and_as_the_reference_answers_it(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";
		var differ  = Differences(row.Name, grammar, Inputs(row.Pieces, row.Name.Length), row.Reference);

		Assert.True(differ.Count == 0, string.Join("\n", differ));
	}

	/// <summary>The step is written for every row: without it the rows hold nothing.</summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_row_is_read_by_the_step(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";

		Assert.True(Steps(Source(grammar, CarrierKind.Deferred, counts: false, stepped: true)), $"{name}: no turn that opens ways is stepped over");
		Assert.False(Steps(Source(grammar, CarrierKind.Deferred, counts: false, stepped: false)), $"{name}: the reader without the step still steps");
	}

	/// <summary>
	/// Grammars of the open tag's family drawn at random — what separates, what a name is, the value, the
	/// tail after the attributes, one turn or none at the least — each answered alike with the step and
	/// without it, and as the reference interpreter says.
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void Random_variants_are_answered_as_when_every_turn_is_called_again(int seed)
	{
		var random  = new Random(20261222 + seed * 7919);
		var differ  = new List<string>();
		var stepped = 0;

		for (var drawn = 0; drawn < 12; drawn++)
		{
			var grammar = Variant(random);

			if (Steps(Source(grammar, CarrierKind.Deferred, counts: false, stepped: true)))
				stepped++;

			differ.AddRange(Differences(grammar, grammar, Inputs(TagPieces, seed * 100 + drawn, count: 400), reference: true));
		}

		Assert.True(differ.Count == 0, string.Join("\n", differ.Take(10)));
		Assert.True(stepped >= 6, $"only {stepped} of the twelve variants step over their turns");
	}

	/// <summary>
	/// A tag of n attributes that never reaches its end, refused: read in rule entries linear in n with the
	/// step, and in entries that grow with the square of n without it — the ladder the step was made for.
	/// </summary>
	[Theory]
	[MemberData(nameof(Ladders))]
	public void A_long_run_of_turns_refused_after_the_last_is_read_in_entries_linear_in_its_length(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";
		var with    = Ladder(EmittedCode.Compile(Source(grammar, CarrierKind.Auto, counts: true, stepped: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]), row);
		var without = Ladder(EmittedCode.Compile(Source(grammar, CarrierKind.Auto, counts: true, stepped: false), "Grammar", symbols: ["DOTGRAM_COUNTS"]), row);

		TestContext.Current.SendDiagnosticMessage($"{name}: with the step {string.Join(", ", with)}; without it {string.Join(", ", without)}");

		Assert.True(Growth(with).All(static ratio => ratio <= 2.3), $"{name}: entries grew more than linearly: " + string.Join(", ", with));
		Assert.True(Growth(without).All(static ratio => ratio >= 3.5), $"{name}: without the step the ladder no longer grows with the square, so it proves nothing: " + string.Join(", ", without));
	}

	/// <summary>One grammar of the family, drawn.</summary>
	static string Variant(Random random)
	{
		string Pick(params string[] choices)
		{
			return choices[random.Next(choices.Length)];
		}

		var space = Pick("' '", "[' ' | '\\t']+", "' ' | '\\n'", "{ [' ' | '\\t']+ }", "[' ' | '\\t'] & ('\\n' & [' ' | '\\t']*)? | '\\n'");
		var name  = Pick("['a'..'z']+", "['a'..'z']", "'k' | 'v'", "['a'..'z'] & ['a'..'z' | '-']*");
		var value = Pick("Name", "'\\'' & [^ '\\'']* & '\\''", "Name | '\\'' & [^ '\\'']* & '\\''", "[^ ' ' | '>' | '=']+");
		var tail  = Pick(
			"(Sp? & '=' & Value)?",
			"(Sp? & '=' & Sp? & Value)?",
			"('=' & Value | Sp & '=' & Value)?",
			"(Sp & '=' & Value)?",
			"(Sp? & '=' & Value)? & ('/' & Name)?");
		var after = Pick("Sp? & '>'", "Sp? & '/'? & '>'", "Sp & Name & '>'", "Sp? & ('/' & '>' | '>')", "Sp? & ?!'=' & '>'");
		var least = Pick("*", "*", "+");

		return $"""
			trivia = none

			Start = {"{"} Item* {"}"} & eof
			Item  = Tag | any
			Tag   = '<' & Name & Attr{least} & {after}
			Attr  = Sp & Name & {tail}
			Sp    = {space}
			Name  = {name}
			Value = {value}

			parse Start
			""";
	}

	/// <summary>
	/// Every input read by the reader with the step and without it, for both carriers, and where asked by the
	/// reference interpreter: what differs, at most ten lines.
	/// </summary>
	static List<string> Differences(string name, string grammar, IEnumerable<string> inputs, bool reference)
	{
		var differ = new List<string>();
		var held   = reference ? Normalized(grammar) : null;
		var start  = held?.Rules.First(static rule => rule.Name == "Start");
		var list   = inputs.ToList();

		foreach (var carrier in Carriers)
		{
			var parser = EmittedCode.Compile(Source(grammar, carrier, counts: false, stepped: true));
			var plain  = EmittedCode.Compile(Source(grammar, carrier, counts: false, stepped: false));

			foreach (var input in list)
			{
				var got      = Answer(parser, input);
				var expected = Answer(plain, input);

				if (got != expected && differ.Count < 10)
					differ.Add($"{name}, {carrier}, \"{input}\": without the step {expected} | with it {got}");

				if (held is null)
					continue;

				var parses = ReferenceInterpreter.Parses(held, start!, input);

				if (!got.StartsWith(parses ? "True" : "False", StringComparison.Ordinal) && differ.Count < 10)
					differ.Add($"{name}, {carrier}, \"{input}\": the reference says {parses}, the parser {got}");
			}
		}

		return differ;
	}

	/// <summary>The carriers of the reader every input is read by; the engine does not replay and is not changed.</summary>
	static readonly CarrierKind[] Carriers = [CarrierKind.Immediate, CarrierKind.Deferred];

	/// <summary>Whether a reader steps over turns that open ways: the walk back from the last turn is written.</summary>
	static bool Steps(string source)
	{
		return System.Text.RegularExpressions.Regex.IsMatch(source, @"while \(w\d+ >= ways\.Count\)");
	}

	/// <summary>The rule entries of a tag of 128, 256, 512 and 1,024 turns that never ends, refused.</summary>
	static long[] Ladder(Assembly parser, Row row)
	{
		return [.. new[] { 128, 256, 512, 1024 }.Select(n => Entries(parser, row.Prefix + string.Concat(Enumerable.Repeat(row.Piece, n))))];
	}

	static IEnumerable<double> Growth(long[] ladder)
	{
		for (var i = 1; i < ladder.Length; i++)
			yield return (double)ladder[i] / ladder[i - 1];
	}

	/// <summary>Everything a publication answers, as one line: whether, how far, the value and the message.</summary>
	static string Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return $"{match.IsSuccess} {match.Position} {match.Value} {match.Error}";
	}

	/// <summary>The entries to every rule, reading one input.</summary>
	/// <remarks>
	/// Every input of the ladder is accepted — the tag that never ends is read as characters — so what is
	/// counted is the refusal of the tag and the reading of the rest that follows it.
	/// </remarks>
	static long Entries(Assembly assembly, string input)
	{
		var type     = assembly.GetType("Grammar")!;
		var counters = new[] { type }
			.Concat(type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
			.SelectMany(static one => one.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && field.Name.StartsWith("CountEntered_", StringComparison.Ordinal))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		Assert.True(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

		return counters.Sum(static one => (long)one.GetValue(null)!);
	}

	/// <summary>Every piece alone, after a tag's start and before its end, and random runs of the pieces.</summary>
	static IEnumerable<string> Inputs(string[] pieces, int seed, int count = 1500)
	{
		var random = new Random(20261222 + seed);
		var made   = new HashSet<string>(StringComparer.Ordinal)
		{
			"", "<x>", "<x k>", "<x k=v>", "<x k = v>", "<x k='v'>", "<x k k>", "<x k =v k>", "<x k k ", "x <x k k",
			"<x k=v/>", "<x k=v />", "<x k-v=v>", "<x k; k;>", "<x k k!", "<x k k k!", "<x k=v k!", "<x\tk\n=v>",
		};

		foreach (var piece in pieces)
		{
			made.Add(piece);
			made.Add("<x" + piece + ">");
			made.Add("<x k" + piece + "k>");
		}

		for (var i = 0; i < count; i++)
		{
			var built = new StringBuilder();

			for (var length = random.Next(1, 10); length > 0; length--)
				built.Append(pieces[random.Next(pieces.Length)]);

			made.Add(built.ToString());
		}

		return made;
	}

	static string Source(string grammar, CarrierKind carrier, bool counts, bool stepped)
	{
		var flag = (AsyncLocal<bool>)typeof(CSharpEmitter).Assembly.GetType("DotGram.Grammar.Emit.Machine", throwOnError: true)!
			.GetField("CallsOpeningTurnsAgain", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

		flag.Value = !stepped;

		try
		{
			var result = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName     = "Grammar",
				CSharpScanner = RoslynCSharpScanner.Instance,
				Direct        = true,
				CountRules    = counts,
				Carrier       = carrier,
			});

			EmittedCode.Quiet(result.Diagnostics);

			return Assert.Single(result.Sources).Text;
		}
		finally
		{
			flag.Value = false;
		}
	}

	static RecognitionGraph Normalized(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}
}
