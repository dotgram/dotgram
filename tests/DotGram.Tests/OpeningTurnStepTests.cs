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
/// stops, the value and the message must be the same. The tag is read on its own, with nothing after it
/// that would take what it refuses, so a replay that stood at the wrong turn shows: in a refusal's place
/// and message, and where a tail reads turns back, in the value, which is the text of the turns the loop
/// kept. Beside the rows written out, grammars of the same family are drawn at random.
/// </para>
/// </remarks>
public sealed class OpeningTurnStepTests
{
	/// <param name="Piece">What the ladder repeats after <paramref name="Prefix"/>: one turn of the repetition.</param>
	/// <param name="Reference">Whether the reference interpreter reads the grammar: it has no semantics for the classes of <c>Std</c>.</param>
	sealed record Row(string Name, string Grammar, string[] Pieces, string Prefix, string Piece, bool Reference = true);

	/// <summary>The m3 inline grammar's open tag, its rules copied as they are written there.</summary>
	const string OpenTag = """
		trivia = none

		Start          = OpenTag & eof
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

	static readonly string[] TagPieces =
	[
		"x", "<", "<x", " ", "k", "=", "v", "'", "\"", ">", "/", "!", "?", "\t", "\n", " k", " k='v'", " k=v", " k =v", " k!",
	];

	static readonly Row[] Rows =
	[
		new("an attribute whose value begins with a space", """
			trivia = none

			Start = Tag & eof
			Tag   = '<' & Name & Attr* & ' '? & '>'
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", TagPieces, "<x", " k"),

		new("the m3 open tag, bare attributes", OpenTag, TagPieces, "<x", " k", Reference: false),

		new("the m3 open tag, quoted values", OpenTag, TagPieces, "<x", " k='v'", Reference: false),

		// What follows takes turns back: a turn given up leaves its attribute to the tail, which reads it, and
		// the value says how many the loop kept and which name the tail read.
		new("a tail that reads a turn given back", """
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & n: Name & a: Attrs & ' ' & l: Name & '!' => @(n + "|" + a + "|" + l)
			Attrs : string = Attr*
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  : string = ['a'..'z']+
			""", TagPieces, "<x", " k"),

		// The tail is an attribute itself, with a value or without.
		new("a tail that is an attribute", """
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & Name & a: Attrs & l: Last & '!' => @(a + "|" + l)
			Attrs : string = Attr*
			Last  : string = Attr
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", TagPieces, "<x", " k"),

		// At least one turn: the count of turns is held to the fewest, and no way is opened below it.
		new("one turn or more", """
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & Name & a: Attrs & (' ' & Name)? & ' '? & '>' => @(a)
			Attrs : string = Attr+
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", TagPieces, "<x", " k"),

		// Turns of a repetition inside the turns of another: both step, the outer over turns that hold
		// the inner's ways.
		new("turns inside turns", """
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & Name & a: Lists & (' ' & Name & '!' | ' '? & '>') => @(a)
			Lists : string = (Attr* & ';')*
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", [.. TagPieces, ";", " k;"], "<x", " k;"),

		// A turn that is a choice whose alternatives begin alike.
		new("a turn of a choice", """
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & Name & a: Attrs & ' ' & Name & '!' => @(a)
			Attrs : string = Attr*
			Attr  = ' ' & Name & '=' & Name | ' ' & Name
			Name  = ['a'..'z']+
			""", TagPieces, "<x", " k"),

		// A group in braces inside the turn: what it decided is sealed, and the replay steps over it.
		new("a sealed group inside the turn", """
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & Name & a: Attrs & (' ' & Name & '!' | ' '? & '>') => @(a)
			Attrs : string = Attr*
			Attr  = ' ' & { Name & ('-' & Name)? } & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", [.. TagPieces, "-", " k-v"], "<x", " k"),

		// The rule that holds the loop is replayed from outside it as well: a start that tries the tag twice,
		// and a nest of brackets around it.
		new("a retry from outside the tag", """
			trivia = none

			Start = Tag & eof | Tag & ' '? & '?' & eof | '(' & Start & ')'
			Tag   = '<' & Name & Attr* & ' ' & Name & '!'
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  = ['a'..'z']+
			""", [.. TagPieces, "(", ")", "(<x"], "<x", " k"),
	];

	public static TheoryData<string> Names => new(Rows.Select(static row => row.Name));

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

	/// <summary>
	/// What the rows compare can tell a wrong replay from a right one: each row's inputs are accepted and
	/// refused, refused at more than one place with more than one message, and where the tag builds a value,
	/// accepted with more than one.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void The_answers_of_a_row_tell_its_inputs_apart(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";
		var parser  = EmittedCode.Compile(Source(grammar, CarrierKind.Deferred, counts: false, stepped: true));
		var answers = Inputs(row.Pieces, row.Name.Length).Select(input => EmittedCode.Match(parser, "Grammar", "TryParseStart", input)).ToList();
		var refused = answers.Where(static one => !one.IsSuccess).ToList();

		Assert.Contains(answers, static one => one.IsSuccess);
		Assert.True(refused.Select(static one => one.Position).Distinct().Count() > 1, $"{name}: every refusal stands at one place");
		Assert.True(refused.Select(static one => one.Error).Distinct().Count() > 1, $"{name}: every refusal says the same");

		if (row.Grammar.Contains("@string", StringComparison.Ordinal))
			Assert.True(answers.Where(static one => one.IsSuccess).Select(static one => one.Value).Distinct().Count() > 1, $"{name}: every value is the same");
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
	/// tail inside an attribute, what a turn is, the fewest turns, what follows the loop, what the tag is
	/// read inside of, and whether it builds the text of its turns — each that the step reads answered
	/// alike with the step and without it, and as the reference interpreter says.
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

		for (var drawn = 0; drawn < 60 && stepped < 10; drawn++)
		{
			var grammar = Variant(random);

			if (!Steps(Source(grammar, CarrierKind.Deferred, counts: false, stepped: true)))
				continue;

			stepped++;
			differ.AddRange(Differences(grammar, grammar, VariantInputs(random), reference: true));
		}

		Assert.True(differ.Count == 0, string.Join("\n", differ.Take(10)));
		Assert.True(stepped == 10, $"only {stepped} of the variants drawn step over their turns");
	}

	/// <summary>
	/// A tag of n attributes that never ends, refused: read in rule entries linear in n with the step, and
	/// in entries that grow with the square of n without it — the ladder the step was made for.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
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

		var space = Pick("' '", "' '+", "' ' | '\\n'", "{ ' '+ }", "' ' & ('\\n' & ' '*)? | '\\n'", "' ' | ' ' & ' '");
		var name  = Pick("['a'..'c']+", "['a'..'c']", "'a' | 'b'", "['a'..'c'] & ['a'..'c' | '-']*", "'a' & 'b'? | 'a'", "('a' | 'b')+");
		var value = Pick("Name", "'\\'' & [^ '\\'']* & '\\''", "Name | '\\'' & [^ '\\'']* & '\\''", "[^ ' ' | '>' | '=' | '!']+", "Name & (',' & Name)*");
		var tail  = Pick(
			" & (Sp? & '=' & Value)?",
			" & (Sp? & '=' & Sp? & Value)?",
			" & ('=' & Value | Sp & '=' & Value)?",
			" & (Sp & '=' & Value)?",
			" & (Sp? & '=' & Value)? & ('/' & Name)?",
			" & (Sp? & '=' & Value)*",
			" & { (Sp? & '=' & Value)? }",
			" & (Sp? & '=' & Value | Sp & Name & '.')?",
			"");
		var turn  = Pick("Attr", "Attr", "(Attr | Sp & '#' & Name)", "(Attr & ';'?)", "Group", "(Attr* & ';')", "(Attr | Attr & '=')");
		var least = Pick("*", "*", "+", "{2,}");
		var after = Pick(
			" & Sp? & '>'",
			" & Sp? & '/'? & '>'",
			" & Sp & Name & '!'",
			" & Sp? & ?!'=' & '>'",
			" & Attr & '!'",
			" & (Sp & Name)* & '!'",
			" & Sp & Name & '=' & Value & '!'",
			" & Sp? & ('>' | '!' & '>')",
			"");
		var start = Pick(
			"Start = Tag & eof",
			"Start = Tag & eof | Tag & Sp? & '?' & eof",
			"Start = E & eof\nE = '(' & E & ')' | Tag",
			"Start = Tag & (Sp & Tag)* & eof",
			"Start = Wrap & eof\nWrap = Tag & '.' | Tag");
		var tag   = random.Next(3) == 0
			? $"Start : @string = t: Tag & eof => @(t)\nTag : @string = '<' & n: Name & a: Attrs{after} => @(n + \"|\" + a)\nAttrs : string = {turn}{least}"
			: $"{start}\nTag = '<' & Name & {turn}{least}{after}";

		return $"""
			trivia = none

			{tag}
			Attr  = Sp & Name{tail}
			Group = '(' & Attr* & Sp? & ')'
			Sp    = {space}
			Name  = {name}
			Value = {value}

			parse Start
			""";
	}

	static readonly string[] VariantPieces =
	[
		"a", "b", "c", " ", "  ", "=", " =", "= ", "'", "'a'", ">", "/", "!", "\n", " a", " a=b", " a='b'", " a =b",
		"<a", "#", ";", "(", ")", " ab", "-", ",", ".", "?",
	];

	/// <summary>A variant's inputs: tags begun with one piece of each, runs of pieces, and runs of turns with an ending.</summary>
	static List<string> VariantInputs(Random random)
	{
		var made = new HashSet<string>(StringComparer.Ordinal)
		{
			"", "<a>", "<a a>", "<a a=b>", "<a a = b>", "<a a='b'>", "<a a a>", "<a a =b a>", "<a a a ", "<a a a!", "<a a=b a!",
			"<a a a=b!", "<a a; a;>", "<a (a a) >", "((<a a a>))", "<a a a=>", "<a a a =>", "<a a a? ", "<a a a ?",
		};

		foreach (var piece in VariantPieces)
		{
			made.Add("<a" + piece);
			made.Add("<a" + piece + ">");
			made.Add("<a a" + piece + "a>");
			made.Add("<a a a" + piece);
		}

		for (var i = 0; i < 160; i++)
		{
			var built = new StringBuilder(random.Next(4) == 0 ? "" : "<a");

			for (var length = random.Next(1, 12); length > 0; length--)
				built.Append(VariantPieces[random.Next(VariantPieces.Length)]);

			made.Add(built.ToString());
		}

		foreach (var turn in new[] { " a", " a=b", " a =b", " a b", " a;", " (a)" })
			foreach (var end in new[] { "", ">", "!", " a!", " =", "=>", " ?", "?" })
				made.Add("<a" + string.Concat(Enumerable.Repeat(turn, 6)) + end);

		return [.. made];
	}

	/// <summary>
	/// Every input read by the reader with the step and without it, for both carriers, and where asked by the
	/// reference interpreter: what differs, at most ten lines.
	/// </summary>
	internal static List<string> Differences(string name, string grammar, IEnumerable<string> inputs, bool reference)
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

	internal static IEnumerable<double> Growth(long[] ladder)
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

	/// <summary>The entries to every rule, reading one input that is refused.</summary>
	internal static long Entries(Assembly assembly, string input)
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

		Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

		return counters.Sum(static one => (long)one.GetValue(null)!);
	}

	/// <summary>Every piece alone, after a tag's start and before its end, and random runs of the pieces.</summary>
	static IEnumerable<string> Inputs(string[] pieces, int seed, int count = 1500)
	{
		var random = new Random(20261222 + seed);
		var made   = new HashSet<string>(StringComparer.Ordinal)
		{
			"", "<x>", "<x k>", "<x k=v>", "<x k = v>", "<x k='v'>", "<x k k>", "<x k =v k>", "<x k k ", "<x k k",
			"<x k=v/>", "<x k=v />", "<x k-v=v>", "<x k; k;>", "<x k; k k!", "<x k k!", "<x k k k!", "<x k=v k!", "<x k k=v!",
			"<x k =v k k!", "<x k k?", "<x k k ?", "(<x k k!)", "((<x k k k!))", "<x\tk\n=v>", "<x k k=v k!", "<x k=v k=v!",
		};

		foreach (var piece in pieces)
		{
			made.Add(piece);
			made.Add("<x" + piece + ">");
			made.Add("<x k" + piece + "k>");
			made.Add("<x k k" + piece);
			made.Add("<x k k" + piece + "!");
		}

		for (var i = 0; i < count; i++)
		{
			var built = new StringBuilder(random.Next(4) == 0 ? "" : "<x");

			for (var length = random.Next(1, 10); length > 0; length--)
				built.Append(pieces[random.Next(pieces.Length)]);

			made.Add(built.ToString());
		}

		return made;
	}

	internal static string Source(string grammar, CarrierKind carrier, bool counts, bool stepped)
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

			// A drawn grammar may leave a rule it writes unread, and a start may begin two alternatives with the
			// tag on purpose, to replay it from outside: both are warned of and neither is what is compared.
			EmittedCode.Quiet(result.Diagnostics, GrammarNormalizer.UnusedRule, GrammarNormalizer.SharedPrefix);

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
