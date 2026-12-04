using System;
using System.Collections.Generic;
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
/// A name read by a run that gives characters back, before a word literal under <c>wordboundary</c>:
/// what the literal begins with overlaps the run's class, but the literal refuses where a word
/// character stands before it, and a character given back always leaves one there. Every answer is
/// the reference interpreter's, and a long name refused at its end is read in steps linear in its
/// length.
/// </summary>
/// <remarks>
/// <para>
/// The shape is the grammar of grammars' rule: <c>Name &amp; ("on" &amp; "fail" &amp; String)? &amp; '='</c>.
/// Before it was settled a rule name read again at every place a reference before it gave back to
/// was itself given back one character at a time, and <c>A = aaa… !</c> took the square of its
/// length to refuse.
/// </para>
/// <para>
/// Two rows hold where the character before a give-back is not one the literal refuses after: a name
/// that may end in a digit, and a name whose run may take no turn after a digit. There the literal
/// can begin where the name gave back to, and the run keeps its ways back.
/// </para>
/// </remarks>
public sealed class WordBehindRunTests
{
	/// <param name="Linear">Whether the name before the keyword gives nothing back, and a long reference is refused in linear steps.</param>
	/// <param name="Recovers">
	/// Whether a repetition in it is marked <c>recover</c>, which the reference interpreter reads as a plain repetition: such a
	/// row is held only to the parser without the proof.
	/// </param>
	sealed record Row(string Name, string Grammar, string[] Pieces, bool Linear, bool Recovers = false);

	const string Head = """
		wordboundary = ['a'..'z' | 'A'..'Z']
		trivia = { ' '* }

		""";

	static readonly Row[] Rows =
	[
		new("keyword after a name", Head + """
			namespace L
			{
				trivia = none

				Name = ['a'..'z'] & ['a'..'z']*
			}

			Rule  = L.Name & ("on" & L.Name)? & '=' & L.Name
			Start = Rule*
			""", ["a", "b", "on", "o", "n", "=", " ", "!"], true),

		new("keyword after a run that must take a turn", Head + """
			namespace L
			{
				trivia = none

				Name = ['a'..'z']+
			}

			Rule  = L.Name & ("on" & L.Name)? & '=' & L.Name
			Start = Rule*
			""", ["a", "b", "on", "o", "n", "=", " ", "!"], true),

		new("keyword without regard to case", Head + """
			namespace L
			{
				trivia = none

				Name = ['a'..'z' | 'A'..'Z'] & ['a'..'z' | 'A'..'Z']*
			}

			Rule  = L.Name & ("on"i & L.Name)? & '=' & L.Name
			Start = Rule*
			""", ["a", "B", "on", "ON", "o", "N", "=", " ", "!"], true),

		new("a name that may end in a digit", Head + """
			namespace L
			{
				trivia = none

				Name = ['a'..'z' | '0'..'9']+
			}

			Rule  = L.Name & "on" & '=' & L.Name
			Start = Rule*
			""", ["a", "1", "on", "o", "n", "=", " ", "!"], false),

		new("a run that may take no turn after a digit", Head + """
			namespace L
			{
				trivia = none

				Name = ['0'..'9'] & ['a'..'z']*
			}

			Rule  = L.Name & "on" & '=' & L.Name
			Start = Rule*
			""", ["a", "1", "on", "o", "n", "=", " ", "!"], false),

		// A turn that recovers ends on its synchronization, which the keyword does not refuse after: the
		// repetition of such turns before the keyword keeps its ways back.
		new("a recovering turn before a keyword", """
			wordboundary = ['a'..'z']
			trivia = none

			Item  = ['x'] & ['a'..'z']+ recover ';'
			Start = Item+ & "xy" & '!'
			""", ["x", "a", "b", ";", "xy", "!", "1"], false, Recovers: true),

		new("a recovering turn that may be none before a keyword", """
			wordboundary = ['a'..'z']
			trivia = none

			Item  = ['x'] & ['a'..'z']+ recover ';'
			Start = ['q'] & Item* & "xy" & '!'
			""", ["q", "x", "a", "b", ";", "xy", "!", "1"], false, Recovers: true),

		// What stands before a repetition that may take none is the end of the part before it, and a part
		// that recovers ends on its synchronization there too, whether it is a rule or written in place.
		new("a recovering rule before a repetition that may be none", """
			wordboundary = ['a'..'z']
			trivia = none

			P     = ['q'] & ['a'..'z']+ recover ';'
			Item  = ['x'] & ['a'..'z']
			Start = P & Item* & "xy" & '!'
			""", ["q", "x", "a", "y", ";", "xy", "!", "1"], false, Recovers: true),

		new("a recovering part in place before a repetition that may be none", """
			wordboundary = ['a'..'z']
			trivia = none

			Item  = ['x'] & ['a'..'z']
			Start = ['q'] & p:(['a'..'z']+ recover ';') & Item* & "xy" & '!'
			""", ["q", "x", "a", "y", ";", "xy", "!", "1"], false, Recovers: true),

		// A turn of which only one alternative recovers can still end on that one's synchronization.
		new("a turn of which one alternative recovers before a keyword", """
			wordboundary = ['a'..'z']
			trivia = none

			Inner = ['x'] & ['a'..'z']+ recover ';'
			Item  = Inner | ['x'] & ['a'..'z']
			Start = Item+ & "xy" & '!'
			""", ["x", "a", "b", ";", "xy", "!", "1"], false, Recovers: true),
	];

	public static TheoryData<string> Names => new(Rows.Select(static row => row.Name));

	public static TheoryData<string> Settled => new(Rows.Where(static row => row.Linear).Select(static row => row.Name));

	/// <summary>
	/// Every input answered by the parser with the proof as by the parser without it — whether, how far,
	/// the value and the message — by methods and by the engine; and, where nothing recovers, accepted
	/// or refused as the reference interpreter says.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_input_is_answered_as_without_the_proof_and_as_the_reference_answers_it(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";
		var graph   = Normalized(grammar);
		var start   = graph.Rules.First(static rule => rule.Name == "Start");
		var differ  = new List<string>();

		foreach (var direct in new[] { true, false })
		{
			var parser = EmittedCode.Compile(Source(grammar, direct, counts: false));
			var plain  = EmittedCode.Compile(Source(grammar, direct, counts: false, behind: false));
			var door   = direct ? "reader" : "engine";

			foreach (var input in Inputs(row))
			{
				var got      = Answer(parser, input);
				var expected = Answer(plain, input);

				if (got != expected && differ.Count < 10)
					differ.Add($"{name}, {door}, \"{input}\": without the proof {expected} | with it {got}");

				if (row.Recovers)
					continue;

				var reference = ReferenceInterpreter.Parses(graph, start, input);

				if (!got.StartsWith(reference ? "True" : "False", StringComparison.Ordinal) && differ.Count < 10)
					differ.Add($"{name}, {door}, \"{input}\": the reference says {reference}, the parser {got}");
			}
		}

		Assert.True(differ.Count == 0, string.Join("\n", differ));
	}

	/// <summary>Everything a publication answers, as one line: whether, how far, the value and the message.</summary>
	static string Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return $"{match.IsSuccess} {match.Position} {match.Value} {match.Error}";
	}

	/// <summary>
	/// A long name refused at its end, after a rule whose own name can be read from every place the
	/// reference before it gives back to: read in as many rule entries as it has characters, where the
	/// character before a give-back is one the keyword refuses after.
	/// </summary>
	[Theory]
	[MemberData(nameof(Settled))]
	public void A_long_reference_refused_at_its_end_is_read_in_steps_linear_in_its_length(string name)
	{
		var row    = Rows.Single(one => one.Name == name);
		var parser = EmittedCode.Compile(Source(row.Grammar + "\nparse Start\n", direct: true, counts: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]);
		var rows   = new List<string>();
		var growth = new List<double>();

		long? last = null;

		foreach (var n in new[] { 128, 256, 512, 1024 })
		{
			var entries = Entries(parser, "a = " + new string('a', n) + " !");

			rows.Add($"n={n}: {entries} entries");

			if (last is { } previous)
				growth.Add((double)entries / previous);

			last = entries;
		}

		TestContext.Current.SendDiagnosticMessage($"{name}: " + string.Join("; ", rows));

		Assert.True(growth.All(static ratio => ratio <= 2.3), $"{name}: entries grew more than linearly: " + string.Join("; ", rows));
	}

	/// <summary>The entries to every rule, reading one input that is refused.</summary>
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

		Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

		return counters.Sum(static one => (long)one.GetValue(null)!);
	}

	/// <summary>Every piece alone and before the end, and random runs of the pieces.</summary>
	static IEnumerable<string> Inputs(Row row)
	{
		var random = new Random(20261202 + row.Name.Length);
		var made   = new HashSet<string>(StringComparer.Ordinal) { "", "a=b", "a on b=c", "aon b=c", "a onb=c", "aon=b", "1on=b", "a1on=b", "on=a", "1on=1", "1on = 1a", "1aon=1", "a1on=1", "xa;xy!", "xa1;xy!", "xa;xb;xy!", "qxa;xy!", "qxa1;xy!", "qa;xy!", "qa1;xy!", "qa1;xa", "xa1;ay!" };

		foreach (var piece in row.Pieces)
		{
			made.Add(piece);
			made.Add(piece + "=a");
			made.Add("a" + piece + "=a");
		}

		for (var i = 0; i < 1500; i++)
		{
			var built = new StringBuilder();

			for (var length = random.Next(1, 9); length > 0; length--)
				built.Append(row.Pieces[random.Next(row.Pieces.Length)]);

			made.Add(built.ToString());
		}

		return made;
	}

	static string Source(string grammar, bool direct, bool counts, bool behind = true)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName         = "Grammar",
			CSharpScanner     = RoslynCSharpScanner.Instance,
			Direct            = direct,
			CountRules        = counts,
			NarrowBehindWords = behind,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return Assert.Single(result.Sources).Text;
	}

	static RecognitionGraph Normalized(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}
}
