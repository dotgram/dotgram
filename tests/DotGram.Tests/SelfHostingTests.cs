using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

using DotGram.Examples.Languages;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The hand-written parser and the generated one, on the same corpus.
/// </summary>
/// <remarks>
/// <para>
/// Two implementations of the notation exist: <see cref="GramParser"/>, written by hand
/// and used by the compiler, and <c>GramGrammar</c>, generated from the grammar of the
/// notation written in itself. They must agree on what is a grammar. This holds them to
/// it over every <c>.gram</c> in the repository — the differential the self-hosting work
/// was started for.
/// </para>
/// <para>
/// The comparison also carries the one honest performance figure the benchmarks project
/// cannot: it deliberately references the generator as an analyzer and nothing else, so
/// the compiler's own front end is not measurable there, and this is where the two sides
/// meet. Round-robin and in-process, the <c>--against</c> discipline: whatever the
/// machine does to one side it does to the other, so the ratio survives what the
/// absolute numbers do not. The work differs in kind — the hand parser builds the
/// compiler's own tree with positions and diagnostics, the generated one builds the
/// example's records — so the ratio is a scale, not a verdict.
/// </para>
/// </remarks>
public sealed class SelfHostingTests(Xunit.ITestOutputHelper output)
{
	[Theory]
	[InlineData("parse R : @object")]
	[InlineData("find R : @object")]
	[InlineData("parse R as Read : @object stream bytes")]
	[InlineData("parse R yield : @object")]
	public void Both_implementations_accept_publication_contracts(string publication)
	{
		var text = "R = 'a'\n" + publication;
		Assert.False(GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).HasErrors);
		Assert.True(GramGrammar.TryParseFile(text).IsSuccess);
	}

	[Fact]
	public void Both_implementations_agree_on_the_corpus()
	{
		foreach (var (name, text) in Corpus())
		{
			var handed    = GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance));
			var generated = GramGrammar.TryParseFile(text);

			Assert.True(
				!handed.HasErrors == generated.IsSuccess,
				$"{name}: the hand-written parser says {(handed.HasErrors ? "no" : "yes")}, " +
				$"the generated one says {(generated.IsSuccess ? "yes" : "no")}.");
		}
	}

	/// <summary>
	/// The two readings of `when` — a C# guard and a condition about the grammar — held
	/// against each other on the shapes where they could part.
	/// </summary>
	/// <remarks>
	/// The corpus has conditions in it, but only ones that are right. Whether the two
	/// parsers read one language is decided by what they do with the ones that are not: a
	/// bracket where a left side would be, a name with no `is` after it in a chain of them,
	/// C# on either side of `is`.
	/// </remarks>
	[Theory]
	[InlineData("R = 'a' & when V is \"x\"")]
	[InlineData("R = 'a' & when V is not \"x\"")]
	[InlineData("R = 'a' & when V is \"x\" or V is \"y\"")]
	[InlineData("R = 'a' & when V is \"x\" and W is (\"y\" | \"z\")")]
	[InlineData("R = 'a' & when (V is \"x\" or V is \"y\") and W is not \"z\"")]
	[InlineData("R = 'a' & when V is \"x\" and @(true)")]
	[InlineData("R = 'a' & when @(true) and @(false)")]
	[InlineData("R = 'a' & when @(true)")]
	[InlineData("R = 'a' & when V")]
	[InlineData("R = 'a' & when (\"x\" | \"y\") is V")]
	[InlineData("R = 'a' & when V and W")]
	[InlineData("R = 'a' & when @(true) is V")]
	[InlineData("R = 'a' & when V is @(true)")]
	[InlineData("R = 'a' & when (V)")]
	public void Both_implementations_agree_on_a_condition(string text)
	{
		var handed    = GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance));
		var generated = GramGrammar.TryParseFile(text);

		Assert.True(
			!handed.HasErrors == generated.IsSuccess,
			$"{text}: the hand-written parser says {(handed.HasErrors ? "no" : "yes")}, " +
			$"the generated one says {(generated.IsSuccess ? "yes" : "no")}.");
	}

	/// <summary>
	/// A bound text, a reference to it and a count by its length, held against each other
	/// where the two parsers could part: the sigil glued to the name or not, the colon spaced
	/// or not, a length outside a count.
	/// </summary>
	[Theory]
	[InlineData("R = '[' & $eq: '='* & '[' & ?!$eq & $eq", true)]
	[InlineData("R = $q : 'a' & $q", true)]
	[InlineData("R = { $q: '`'{3,} } & (?!$q & any)* & $q & ?!'`'", true)]
	[InlineData("R = $o: ('='?) & close: $o", true)]
	[InlineData("R = ('<' & $t: W & '>' | $t: W) & $t\nW = ['a'..'z']+", true)]
	[InlineData("R = $x: ?='x' & $x", true)]
	[InlineData("R = $d: '$'+ & '{'{#d}", true)]
	[InlineData("R = $d: '$'+ & '{'{ #d , }", true)]
	[InlineData("R = $d: '$'+ & '{'{2,#d}", true)]
	[InlineData("R = $d: '$'+ & '{'{#d,5}", true)]
	[InlineData("R = $d: '$'+ & $e: 'a' & '{'{#d,#e}", true)]
	[InlineData("R = $ q", false)]
	[InlineData("R = $q: 'a' & $ q", false)]
	[InlineData("R = $1", false)]
	[InlineData("R = #q", false)]
	[InlineData("R = 'a' & #q", false)]
	[InlineData("R = 'a'{#}", false)]
	[InlineData("R = 'a'{# q}", false)]
	[InlineData("R = $q: ", false)]
	public void Both_implementations_agree_on_bound_text(string text, bool accepted)
	{
		var handed    = GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance));
		var generated = GramGrammar.TryParseFile(text);

		Assert.True(!handed.HasErrors == accepted, $"{text}: the hand-written parser says {(handed.HasErrors ? "no" : "yes")}.");
		Assert.True(generated.IsSuccess == accepted, $"{text}: the generated parser says {(generated.IsSuccess ? "yes" : "no")}.");
	}

	[Fact]
	public void And_this_is_what_each_costs()
	{
		const int Parses = 60;

		var corpus = Corpus();

		// Warm both sides thoroughly first. The generated engine is one enormous method,
		// and tiered compilation re-jits it tens of calls in, for tens of milliseconds; a
		// mean over a window holding that spike reported the generated side at 140 times
		// the hand-written one, when the parses themselves were at five. Medians of
		// individual parses are what survive it — the same lesson as the layout lottery,
		// relearned against the JIT.
		foreach (var (_, text) in corpus)
			for (var i = 0; i < 50; i++)
			{
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance));
				GramGrammar.TryParseFile(text);
			}

		foreach (var (name, text) in corpus)
		{
			var hand      = new double[Parses];
			var generated = new double[Parses];
			var watch     = new Stopwatch();

			for (var i = 0; i < Parses; i++)
			{
				watch.Restart();
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance));
				hand[i] = watch.Elapsed.TotalMilliseconds;

				watch.Restart();
				GramGrammar.TryParseFile(text);
				generated[i] = watch.Elapsed.TotalMilliseconds;
			}

			Array.Sort(hand);
			Array.Sort(generated);

			var handMedian      = hand[Parses / 2];
			var generatedMedian = generated[Parses / 2];

			output.WriteLine(
				$"{name,-14} hand {handMedian,7:F3} ms   generated {generatedMedian,7:F3} ms   " +
				$"ratio {generatedMedian / handMedian,5:F2}");
		}
	}

	/// <summary>
	/// A keyword does not match inside a word, in either implementation.
	/// </summary>
	/// <remarks>
	/// This used to pin a divergence: §11's backtracking let the generated parser read
	/// `parse Xas y` as `parse X as y`, handing the identifier's tail to the keyword,
	/// because §4.6 guarded only what follows a keyword. The ruling made `Xas` one
	/// lexeme; §4.6 became symmetric — a woven lookbehind refuses a word literal whose
	/// preceding character continues a word — and the two implementations agree again.
	/// </remarks>
	[Fact]
	public void A_keyword_does_not_match_inside_a_word()
	{
		var text = "X = 'x'" + '\n' + "parse Xas y" + '\n';

		Assert.False(GramGrammar.TryParseFile(text).IsSuccess, "generated: Xas is one lexeme");
		Assert.True(
			GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).HasErrors,
			"hand-written: Xas is one token");
	}

	/// <summary>
	/// Both implementations read the two declarations of §7.7 and §7.8, and both still read
	/// a rule that happens to be called by either name.
	/// </summary>
	/// <remarks>
	/// A word and a colon and a type, with nothing after it: what makes `context = 'x'` a
	/// rule rather than a declaration is the `=`, and both halves have to agree about that
	/// or the notation has two meanings.
	/// </remarks>
	[Theory]
	[InlineData("context : @Names\nStart = 'x'\n")]
	[InlineData("state : @Overflow\nStart = 'x'\n")]
	[InlineData("context : @Names\nstate : @Overflow\nStart = 'x'\n")]
	[InlineData("context = 'c'\nstate = 's'\nStart = context & state\n")]
	[InlineData("state : @int\nStart = ('a' & 'b') with state @(1) & 'c'\n")]
	[InlineData("state : @int\nStart = x: 'a'+ with state @(Overflow.Checked)\n")]
	[InlineData("state : @int\nA = 'a'\nStart = A with (A = 'b') with state @(1)\n")]
	// §4.5's `~`, which binds tighter than `&`: both halves have to read it that way, or
	// the same grammar means two things.
	[InlineData("Start = 'a' ~ 'b'\n")]
	[InlineData("Start = 'a' & 'b' ~ 'c' & 'd'\n")]
	[InlineData("Shift = left: Shift & '>' ~ '>' & right: Shift | 'x'\n")]
	public void Both_implementations_read_the_supplied_declarations(string text)
	{
		Assert.True(GramGrammar.TryParseFile(text).IsSuccess, "generated");
		Assert.False(
			GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).HasErrors,
			"hand-written");
	}

	/// <summary>
	/// Every guard, with a message or without, before everything that may follow it, held against the
	/// hand-written parser, as is each of them with one character changed.
	/// </summary>
	/// <remarks>
	/// The guard's rule reads the same text for a test and for a guard with a message and tells them apart
	/// by what follows, so a change that makes its alternatives end in different places can part from the
	/// hand-written parser only in the places this lists: a message after a comment or a line break, a
	/// word that merely begins like one of the two, a rule after it with the name of one of them.
	/// </remarks>
	[Fact]
	public void Both_implementations_agree_on_every_shape_of_a_guard()
	{
		var texts  = 0;
		var parted = new List<string>();

		foreach (var text in GuardShapes.Whole().Concat(GuardShapes.OneCharacterAway()))
		{
			var handed    = GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance));
			var generated = GramGrammar.TryParseFile(text);

			texts++;

			if (!handed.HasErrors != generated.IsSuccess)
			{
				parted.Add($"{text.Replace("\n", "\\n")}: the hand-written parser says {(handed.HasErrors ? "no" : "yes")}.");

				continue;
			}

			if (generated.IsSuccess && Tests(handed.File) is var handedTests && Tests(generated.Value) is var generatedTests && handedTests != generatedTests)
				parted.Add($"{text.Replace("\n", "\\n")}: the hand-written parser reads {handedTests}, the generated one {generatedTests}.");
		}

		Assert.True(texts > 10_000, $"Only {texts} texts were made.");
		Assert.True(parted.Count == 0, $"{parted.Count} of {texts} texts are read differently:\n" + string.Join("\n", parted.Take(20)));
	}

	/// <summary>
	/// What a tree says of its tests and guards, in the order written and in words both parsers' trees have
	/// in common: a C# guard and the message it carries, a question about two recognizers and whether it is
	/// negated, and the `and` and `or` that join them.
	/// </summary>
	static string Tests(object? tree)
	{
		var into = new StringBuilder();

		Tests(tree, into, 0);

		return into.ToString();
	}

	static void Tests(object? node, StringBuilder into, int depth)
	{
		if (node is null or string or Enum || node.GetType().IsPrimitive || depth > 200)
			return;

		var type = node.GetType();

		switch (type.Name)
		{
			case "Guard" or "GramGuard":
				// The generated tree keeps the quotes of the message, the hand-written one does not.
				into.Append("G(").Append(((string?)type.GetProperty("OnFail")!.GetValue(node))?.Trim('"')).Append(')');

				return;
			case "Runs":
				into.Append("G()");

				return;
			case "Meets" or "GramCondition":
				into.Append("M(").Append(type.GetProperty("Negated")!.GetValue(node)).Append(')');

				return;
			case "All" or "GramAll":
				into.Append("A[");

				break;
			case "Any" or "GramAny":
				into.Append("O[");

				break;
		}

		foreach (var property in type.GetProperties())
		{
			if (property.GetIndexParameters().Length > 0 || property.Name is "EqualityContract" or "At")
				continue;

			var value = property.GetValue(node);

			if (value is IEnumerable items and not string)
			{
				foreach (var item in items)
					Tests(item, into, depth + 1);
			}
			else
			{
				Tests(value, into, depth + 1);
			}
		}

		if (type.Name is "All" or "GramAll" or "Any" or "GramAny")
			into.Append(']');
	}

	/// <summary>The checked-in grammars, the same way the corpus test finds them.</summary>
	static (string Name, string Text)[] Corpus()
	{
		return [.. Directory
			.GetFiles(Snapshots, "*.gram")
			.Select(path => (Path.GetFileName(path), File.ReadAllText(path)))];
	}

	static string Snapshots =>
		Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(ThisFile)!)!, "Snapshots");

	static string ThisFile { get; } = FilePath();

	static string FilePath([CallerFilePath] string path = "")
	{
		return path;
	}
}
