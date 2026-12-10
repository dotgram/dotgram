using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A <c>find</c> that searches for where an occurrence can begin (<see cref="FindStarts"/>) finds what one that
/// tries every position finds: the same occurrences, where they were, as long as they were, with the same values.
/// </summary>
/// <remarks>
/// Each grammar is compiled with the search and without it, in each rendering and over each carrier, and the two
/// are held to each other over random texts, from a string and from a reader that hands over one character a
/// call, so that a window ends between every two. The search is compiled twice, as .NET 8 reads it and as an
/// older target does, since the two are written apart.
/// </remarks>
public sealed class FindStartsTests
{
	/// <summary>
	/// What every search is: one item and a few, a prefix and the shapes that make one, a range, everything but a
	/// few, a set of ASCII and one reaching past it; and the shapes that ask for care at a start — a look behind,
	/// a look ahead, trivia, a binding, a part that may read nothing, occurrences side by side.
	/// </summary>
	public static TheoryData<string, string> Grammars => new()
	{
		{ "one item",           "X = 'a' & 'b'*" },
		{ "prefix",             "X = \"ab\" & ['a'..'c']*" },
		{ "ignoring case",      "X = \"ab\"i & 'c'?" },
		{ "few items",          "X = ['a' | 'b' | 'c' | 'd'] & 'x'" },
		{ "range",              "X = ['a'..'z']+ & '!'" },
		{ "all but few",        "X = [^ 'a' | 'b']+ & 'a'" },
		{ "all but a range",    "X = [^ 'a'..'y']+ & 'z'" },
		{ "ascii set",          "X = ['a'..'c' | 'x'..'z' | '0'..'2'] & 'b'" },
		{ "past ascii",         "X = [\\p{L}]+ & ' '" },
		{ "one past ascii",     "X = 'é' & 'x'" },
		{ "word boundary",      "wordboundary = ['a'..'z']\nX = \"ab\" & 'c'?" },
		{ "look ahead first",   "X = ?!\"ab\" & ['a'..'c']+" },
		{ "may skip first",     "X = 'x'? & 'y'" },
		{ "shared prefix",      "X = \"abc\" | \"abd\"" },
		{ "counted prefix",     "X = '\"'{3,} & 'a'" },
		{ "repeated prefix",    "X = ('a' & 'b'){2} & 'c'?" },
		{ "called",             "X = Y & 'z'\nY = 'p' | 'q'" },
		{ "recursive",          "X = '(' & X* & ')'" },
		{ "binding",            "X = $q: ['a'..'b'] & 'x' & $q" },
		{ "side by side",       "X = \"aa\"" },
		{ "overlapping",        "X = 'a' & 'a'? & 'b'" },
		{ "matches nothing",    "X = 'a'*" },
		{ "trivia",             "trivia = { ' '* }\nX = 'a' & 'b'" },
		{ "built value",        "X : @string = t: ['a'..'z']+ & '.' => @(t.ToUpperInvariant())" },
		{ "guard first",        "X = when @(true) & 'a' & 'b'?" },
	};

	[Theory]
	[MemberData(nameof(Grammars))]
	public void Every_form_finds_what_trying_every_position_finds(string name, string rules)
	{
		var grammar  = rules + "\nfind X\n";
		var alphabet = Alphabet(grammar);
		var random   = new Random(name.Aggregate(17, static (hash, c) => hash * 31 + c));
		var texts    = Enumerable.Range(0, 80).Select(_ => Text(random, alphabet)).ToList();
		var failures = new List<string>();

		var compiled = 0;

		foreach (var (mode, change, modern) in Modes())
		{
			var off = Compiled(grammar, change, starts: false, null);

			if (off is null)
				continue;

			compiled++;

			var builds = new List<(string Name, Assembly Assembly)> { ("searched", Compiled(grammar, change, starts: true, null)!) };

			if (modern)
				builds.Add(("searched, .NET 8", Compiled(grammar, change, starts: true, ["NET8_0_OR_GREATER"])!));

			foreach (var text in texts)
			{
				var expected = Found(off, text, reader: false);

				if (Found(off, text, reader: true) is var streamed && streamed != expected)
					failures.Add($"{mode}: without the search a reader finds {streamed}, a string {expected}; \"{text}\"");

				foreach (var (build, assembly) in builds)
				{
					var found  = Found(assembly, text, reader: false);
					var reader = Found(assembly, text, reader: true);

					if (found != expected)
						failures.Add($"{mode}, {build}: {found}, every position {expected}; \"{text}\"");

					if (reader != expected)
						failures.Add($"{mode}, {build}, reader: {reader}, every position {expected}; \"{text}\"");
				}
			}
		}

		Assert.True(compiled > 0, $"{name}: no rendering compiled the grammar");
		Assert.True(failures.Count == 0, $"{name}:\n" + string.Join("\n", failures.Take(10)));

		// And the search is there to be held to: every grammar here but the one that may match nothing searches.
		var emitted  = GramCompiler.Compile(grammar, Options(static _ => { }, starts: true)).Sources[0].Text;
		var searches = emitted.Contains("Starts_DotGram_X", StringComparison.Ordinal) || emitted.Contains("input.IndexOf(", StringComparison.Ordinal);

		Assert.Equal(name != "matches nothing", searches);
	}

	/// <summary>Random grammars over a few items, searched and not, over random texts of those items.</summary>
	[Fact]
	public void Random_grammars_find_what_trying_every_position_finds()
	{
		var random   = new Random(4242);
		var failures = new List<string>();
		var compiled = 0;

		while (compiled < 20 && failures.Count < 10)
		{
			var grammar = RandomGrammar(random) + "find X\n";
			var off     = Compiled(grammar, static _ => { }, starts: false, null);

			if (off is null)
				continue;

			compiled++;

			var on     = Compiled(grammar, static _ => { }, starts: true, ["NET8_0_OR_GREATER"])!;
			var before = Compiled(grammar, static _ => { }, starts: true, null)!;

			for (var round = 0; round < 40; round++)
			{
				var text     = Text(random, "abcxé ");
				var expected = Found(off, text, reader: false);

				foreach (var (build, assembly) in new[] { (".NET 8", on), ("older", before) })
				{
					var found  = Found(assembly, text, reader: false);
					var reader = Found(assembly, text, reader: true);

					if (found != expected || reader != expected)
						failures.Add($"{build}: {found} / reader {reader}, every position {expected}; \"{text}\"\n{grammar}");
				}
			}
		}

		Assert.True(failures.Count == 0, string.Join("\n", failures.Take(10)));
	}

	/// <summary>
	/// A <c>find</c> whose value is the text it matched cuts the text where <c>Value</c> is asked for: the text
	/// that matched, on every ask and through <c>ToString</c>, from a string and from a reader, and from each
	/// reading of a host whose readings share the match type.
	/// </summary>
	[Fact]
	public void A_value_cut_where_it_is_asked_for_is_the_text_that_matched()
	{
		const string code = """
			using DotGram;

			[Gram(@"Word = ['a'..'z']+
			find Word")]
			[GramParserVariant("Tape", Carrier = GramCarrier.Deferred)]
			public static partial class Probe;
			""";

		var probe = GeneratorDriverTests.Build(code).GetType("Probe")!;

		foreach (var host in new[] { probe, probe.GetNestedType("Tape")! })
			foreach (var input in new object[] { "ab, cd e", new StringReader("ab, cd e") })
			{
				var method = host.GetMethods().First(one =>
					one.Name == "FindWord" && one.GetParameters() is [var taken] && taken.ParameterType.IsInstanceOfType(input));
				var found  = new List<string>();

				foreach (var match in (System.Collections.IEnumerable)method.Invoke(null, [input])!)
				{
					var value = (string)match!.GetType().GetProperty("Value")!.GetValue(match)!;

					Assert.Equal(value, match.GetType().GetProperty("Value")!.GetValue(match));
					found.Add(match.ToString()!);
				}

				Assert.Equal(["Success at 0: ab", "Success at 4: cd", "Success at 7: e"], found);
			}
	}

	/// <summary>What the analysis says of the shapes it must refuse, and of the ones it must see through.</summary>
	[Theory]
	[InlineData("X = 'a'*",                                     null)]
	[InlineData("X = 'a' & 'b'",                                "ab")]
	[InlineData("X = ?!'c' & \"ab\" & 'd'",                     "abd")]
	[InlineData("X = \"ab\"i & 'c'",                            "")]
	[InlineData("X = '\"'{3,} & 'a'",                           "\"\"\"")]
	[InlineData("X = (\"ab\" | \"ac\") & 'd'",                  "")]
	[InlineData("X = (\"abc\" | \"abd\") & 'e'",                "ab")]
	[InlineData("X = [^ 'a']* & 'a'",                           null)]
	[InlineData("X = any & 'a'",                                null)]
	[InlineData("X = [@IsA] & 'a'",                             null)]
	[InlineData("X = @Here & 'a'",                              null)]
	[InlineData("X = ?=@Here & 'a'",                            null)]
	[InlineData("X : @int = (n: Empty => @(1)) & 'a'\nEmpty = none", null)]
	public void The_analysis_searches_only_where_a_skipped_reading_would_have_done_nothing(string rules, string? prefix)
	{
		var graph = Graph(rules + "\nfind X\n");
		var start = FindStarts.Of(graph, graph.Rules.First(static rule => rule.Name == "X"));

		Assert.Equal(prefix, start?.Prefix);
	}

	// ── What is compared ─────────────────────────────────────────────────────────

	/// <summary>
	/// The renderings and carriers, and whether the search is compiled as .NET 8 reads it as well: once is enough
	/// for that, since the search is the same text whatever reads the rule.
	/// </summary>
	static IEnumerable<(string Name, Action<GramCompilerOptions> Change, bool Modern)> Modes()
	{
		yield return ("engine",        static one => one.Direct = false,                  false);
		yield return ("methods",       static _ => { },                                   true);
		yield return ("methods, tape", static one => one.Carrier = CarrierKind.Deferred,  false);
	}

	static GramCompilerOptions Options(Action<GramCompilerOptions> change, bool starts)
	{
		var options = new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, FindStarts = starts };

		change(options);

		return options;
	}

	/// <summary>The grammar compiled, or null where this mode refuses it.</summary>
	static Assembly? Compiled(string grammar, Action<GramCompilerOptions> change, bool starts, string[]? symbols)
	{
		var result = GramCompiler.Compile(grammar, Options(change, starts));

		if (result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error))
			return null;

		return EmittedCode.Compile(
			result.Sources[0].Text, declarationMembers: Hosts, sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: symbols);
	}

	/// <summary>What the grammars of the analysis's test name of the host's.</summary>
	const string Hosts =
		"static bool Here(System.ReadOnlySpan<char> input, ref int pos) { return true; } static bool IsA(char c) { return c == 'a'; }";

	/// <summary>
	/// Every occurrence, as position, length and value, or what the call threw. From a reader, where the grammar
	/// can be read from one (§6.3), and what the string answers otherwise.
	/// </summary>
	static string Found(Assembly assembly, string text, bool reader)
	{
		var type   = assembly.GetType("Grammar")!;
		var method = type.GetMethods().FirstOrDefault(one =>
			one.Name == "FindX" && one.GetParameters() is [var taken] &&
			taken.ParameterType == (reader ? typeof(TextReader) : typeof(string)));
		var found  = new StringBuilder();

		if (method is null)
			return Found(assembly, text, reader: false);

		try
		{
			foreach (var match in (System.Collections.IEnumerable)method.Invoke(null, [reader ? new Trickle(text) : text])!)
			{
				var kind = match!.GetType();

				found.Append(kind.GetProperty("Position")!.GetValue(match)).Append('+')
					.Append(kind.GetProperty("Length")!.GetValue(match)).Append('=')
					.Append(kind.GetProperty("Value")!.GetValue(match)).Append(' ');
			}
		}
		catch (TargetInvocationException thrown)
		{
			found.Append("threw ").Append(thrown.GetBaseException().GetType().Name).Append(": ").Append(thrown.GetBaseException().Message);
		}

		return found.ToString();
	}

	static RecognitionGraph Graph(string grammar)
	{
		return GrammarNormalizer.Normalize(GrammarBinder.Bind(GramParser.Parse(GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance)).File));
	}

	/// <summary>The items a grammar names, and a few it does not.</summary>
	static string Alphabet(string grammar)
	{
		var items = new HashSet<char>("aZ \né");

		foreach (var c in grammar)
			if (c is >= ' ' and <= '~' and not ('\'' or '\\' or '[' or ']' or '|' or '&' or '=' or '^' or '{' or '}' or '@') || c > 127)
				items.Add(c);

		return new string([.. items]);
	}

	static string Text(Random random, string alphabet)
	{
		var length = random.Next(0, 24);
		var text   = new StringBuilder();

		for (var i = 0; i < length; i++)
			text.Append(alphabet[random.Next(alphabet.Length)]);

		return text.ToString();
	}

	// ── Random grammars ──────────────────────────────────────────────────────────

	static string RandomGrammar(Random random)
	{
		var text = new StringBuilder();

		if (random.Next(4) == 0)
			text.AppendLine("trivia = { ' '* }");

		text.AppendLine("X = " + Body(random, 0));
		text.AppendLine("Y = " + Body(random, 1));

		return text.ToString();
	}

	static string Body(Random random, int depth)
	{
		var pick = depth >= 3 ? random.Next(4) : random.Next(11);

		return pick switch
		{
			0  => $"'{"abcx"[random.Next(4)]}'",
			1  => $"\"{"ab"[random.Next(2)]}{"bc"[random.Next(2)]}\"",
			2  => random.Next(2) == 0 ? "['a'..'b']" : "[^ 'a' | ' ']",
			3  => "'é'",
			4  => $"({Body(random, depth + 1)} & {Body(random, depth + 1)})",
			5  => $"({Body(random, depth + 1)} | {Body(random, depth + 1)})",
			6  => $"{Atom(random, depth)}?",
			7  => $"{Atom(random, depth)}+",
			8  => $"{Atom(random, depth)}*",
			9  => $"?!{Atom(random, depth)}",
			_  => depth == 0 ? "Y" : $"\"{"abcx"[random.Next(4)]}\"i",
		};
	}

	static string Atom(Random random, int depth)
	{
		return $"({Body(random, depth + 1)})";
	}

	/// <summary>A reader that hands over one character a call, so every buffer refills.</summary>
	sealed class Trickle(string text) : TextReader
	{
		int _at;

		public override int Peek()
		{
			return _at < text.Length ? text[_at] : -1;
		}

		public override int Read()
		{
			return _at < text.Length ? text[_at++] : -1;
		}

		public override int Read(char[] buffer, int index, int count)
		{
			if (_at >= text.Length || count == 0)
				return 0;

			buffer[index] = text[_at++];

			return 1;
		}
	}
}
