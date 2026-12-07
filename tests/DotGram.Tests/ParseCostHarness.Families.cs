using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

namespace DotGram.Tests;

/// <summary>
/// The families of grammars the cost harness reads that are written here: repetitions that read a run in two ways, a
/// choice whose alternatives share a recursive prefix, and random grammars whose rules may stand still and call one
/// another. The grammars of the re-entry grid are the grid's own (<c>ReentryHarnessTests</c>).
/// </summary>
static class ParseCostFamilies
{
	/// <summary>A pump of one side: <paramref name="before"/>, the unit, and <paramref name="after"/>.</summary>
	static CostPump Run(string before, string unit, string after)
	{
		return new CostPump(before, unit, "", "", after);
	}

	/// <summary>A nest: its openings pumped, the middle, and its closings pumped as many times.</summary>
	static CostPump Nest(string opening, string middle, string closing)
	{
		return new CostPump("", opening, middle, closing, "");
	}

	/// <summary>
	/// Repetitions that read a run in two ways, which a refusal reads again for every way of cutting the run: without
	/// braces they are exponential (GRAM4052 warns of them, and they are on the list of shapes tolerated as such), and in
	/// braces, where only the first reading is kept, they are not.
	/// </summary>
	public static IReadOnlyList<CostSubject> Ambiguous(bool direct)
	{
		return
		[
			new("ambiguous repetition", "a choice of one unit and two, in braces", "T = { ('a' | 'a' & 'a')+ } & 'b'\nparse T\n", Direct: direct, Pumps: [Run("", "a", "b")]),
			new("ambiguous repetition", "a run in a repetition, the whole in braces", "T = { ('a'+)* } & 'b'\nparse T\n", Direct: direct, Pumps: [Run("", "a", "b")]),
		];
	}

	/// <summary>A grammar split into tokens, whose names are read by a lexer: the memo of a shared prefix is for a reader over tokens.</summary>
	const string Tokens =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'z']+\n" +
		"}\n";

	/// <summary>Two alternatives that read a bracketed nest of the rule and are told apart only by the sign after it.</summary>
	const string Signed =
		"Start = A & eof\n" +
		"A = B | C | {Name}\n" +
		"B = '(' & A & ')' & '+'\n" +
		"C = '(' & A & ')' & '-'\n" +
		"parse Start\n";

	/// <summary>A cast-like pair: the same opening, the same recursion, and one alternative that reads one word more after it.</summary>
	const string Cast =
		"Start = A & eof\n" +
		"A = '[' & A & ']' & 'x' | '[' & A & ']' | {Name}\n" +
		"parse Start\n";

	/// <summary>
	/// A choice whose alternatives share a prefix that reads a recursion: over tokens the memos answer the second
	/// alternative from the first, and it is polynomial; with the memos off it is exponential, which is the control; over
	/// characters there is no memo, and it is on the list of shapes tolerated as exponential.
	/// </summary>
	public static IReadOnlyList<CostSubject> SharedPrefix(bool direct)
	{
		return
		[
			new("shared prefix", "signs after a nest, over tokens", Tokens + Signed.Replace("{Name}", "Lexical.Name", StringComparison.Ordinal),
				Entry: "Start", Direct: direct, Lexical: true, Pumps: [Nest("(", "a", ")-")]),
			new("shared prefix", "a cast-like pair, over tokens", Tokens + Cast.Replace("{Name}", "Lexical.Name", StringComparison.Ordinal),
				Entry: "Start", Direct: direct, Lexical: true, Pumps: [Nest("[", "a", "]")]),
		];
	}

	/// <summary>The controls of the shared prefix: the grammars over tokens with the memos off, which must be flagged.</summary>
	public static IReadOnlyList<CostSubject> SharedPrefixControls(bool direct)
	{
		return [.. SharedPrefix(direct).Select(static one => one with { Name = one.Name + ", memos off", Memo = false, Exponential = true })];
	}

	/// <summary>The signed nest and the cast-like pair over characters, which the list of tolerated shapes names.</summary>
	public static string SignedOverCharacters => Signed.Replace("{Name}", "['a'..'z']+", StringComparison.Ordinal);

	/// <inheritdoc cref="SignedOverCharacters"/>
	public static string CastOverCharacters => Cast.Replace("{Name}", "['a'..'z']+", StringComparison.Ordinal);

	/// <summary>
	/// The control of the random family: a rule that comes back to itself where it stands and reads itself again after
	/// an operator, so that every span is read in as many ways as it can be cut — exponential however the cycle is counted.
	/// </summary>
	public static CostSubject StandingControl(bool direct)
	{
		return new CostSubject(
			"random standing", "a counted rule read on both sides of an operator", "T = G & eof\nG = 'a' | @Still & G & '+' & G\nparse T\n",
			Direct: direct, Pumps: [Run("a", "+a", "")], Exponential: true);
	}

	/// <summary>
	/// One random grammar of the family: three to eight rules, each of one to four alternatives, where a rule's leading
	/// calls go only to later rules, calls back to any rule come after a letter, some alternatives read nothing, and some
	/// stand still past a recognizer of the host and call any rule — one that comes back to itself there.
	/// </summary>
	public static string Standing(Random random)
	{
		var count = random.Next(3, 9);
		var text  = new StringBuilder();

		for (var rule = 0; rule < count; rule++)
		{
			var alternatives = new string[random.Next(1, 5)];

			for (var at = 0; at < alternatives.Length; at++)
				alternatives[at] = Alternative(random, rule, count);

			// A rule of which every alternative calls before it reads would read nothing ever: give it a letter.
			text.Append(CultureInfo.InvariantCulture, $"R{rule} = {string.Join(" | ", alternatives)} | {Letter(random)}\n");
		}

		text.Append("parse R0\n");

		return text.ToString();
	}

	static string Alternative(Random random, int rule, int count)
	{
		var later = rule + 1 < count;
		var pick  = random.NextDouble();

		// Calls into later rules, some of them optional.
		if (later && pick < 0.25)
			return string.Join(" & ", Enumerable.Range(0, random.Next(1, 3)).Select(_ => Later(random, rule, count) + (random.Next(4) == 0 ? "?" : "")));

		// A letter, then calls back into any rule.
		if (pick < 0.5)
			return Letter(random) + " & " + string.Join(" & ", Enumerable.Range(0, random.Next(1, 3)).Select(_ => $"R{random.Next(count)}" + (random.Next(10) < 3 ? "?" : "")));

		// Standing still past the host, and calling any rule: what follows the call may be nothing, or a letter.
		if (pick < 0.8)
			return (random.Next(2) == 0 ? "@Still" : "@Ws") + $" & R{random.Next(count)}" + (random.Next(2) == 0 ? "" : " & " + Letter(random));

		// Something that may read nothing.
		return random.Next(3) switch
		{
			0 => "'b'*",
			1 => "'c'?",
			_ => "'x' & 'b'?",
		};
	}

	static string Later(Random random, int rule, int count)
	{
		return $"R{random.Next(rule + 1, count)}";
	}

	static string Letter(Random random)
	{
		return random.Next(4) switch
		{
			0 => "'a'",
			1 => "'b'",
			2 => "'c'",
			_ => "'x'",
		};
	}

	/// <summary>
	/// Whether a random grammar is one the harness holds to a polynomial: none of its rules is counted (a rule that comes
	/// back to itself where it stands with something read after), and neither of the shapes tolerated as exponential is
	/// told of it (GRAM4052, GRAM4054). Null where it is; otherwise why not.
	/// </summary>
	public static string? Excluded(string grammar)
	{
		var parsed = GramCompiler.Read(grammar, RoslynCSharpScanner.Instance);

		if (parsed.Diagnostics.Any(static one => one.Severity == GramSeverity.Error))
			return "not read";

		var model = GrammarBinder.Bind(parsed.File, PermissiveSymbolResolver.Instance, grammar.Length);
		var graph = GrammarNormalizer.Normalize(model, PermissiveSymbolResolver.Instance, RoslynCSharpScanner.Instance);

		if (graph.Diagnostics.Any(static one => one.Severity == GramSeverity.Error))
			return "not normalized";

		if (Reentry.FoundRules(graph).Any(rule => !Reentry.Marked(graph, rule)))
			return "counted";

		var told = GramCompiler.Compile(grammar, new GramCompilerOptions { ClassName = "Probe", SymbolResolver = PermissiveSymbolResolver.Instance, CSharpScanner = RoslynCSharpScanner.Instance }).Diagnostics;

		if (told.Any(static one => one.Severity == GramSeverity.Error))
			return "refused";

		if (told.Any(static one => one.Id is GramCompiler.ExponentialRepetitions or GramCompiler.SharedRecursions))
			return "tolerated shape";

		return null;
	}

	/// <summary>
	/// Whether a random grammar that is flagged is flagged without standing still too: the same grammar with its
	/// recognizers taken out, or, where that does not compile (a rule left calling itself first), without the
	/// alternatives that stand still, reads only characters and grows as fast. That growth is the older one over
	/// characters (a choice that reads a recursive prefix again for every alternative, a span read in several ways),
	/// which is tolerated until the memo over characters, and not what standing still adds. Every rule keeps its letter,
	/// so none is left empty.
	/// </summary>
	public static bool ExponentialWithoutStanding(CostSubject subject)
	{
		// The recognizers taken out, and an alternative that then calls its own rule first, which stood still to come back
		// to itself, left out.
		var bare = subject.Grammar
			.Split('\n')
			.Select(static line =>
			{
				if (!line.Contains(" = ", StringComparison.Ordinal))
					return line;

				var name = line[..line.IndexOf(" = ", StringComparison.Ordinal)];
				var kept = line[(name.Length + 3)..]
					.Split(" | ")
					.Select(static one => one.Replace("@Still & ", "", StringComparison.Ordinal).Replace("@Ws & ", "", StringComparison.Ordinal))
					.Where(one => one != name && !one.StartsWith(name + " ", StringComparison.Ordinal));

				return name + " = " + string.Join(" | ", kept);
			});

		if (ParseCostHarness.Read(subject with { Name = subject.Name + ", without the recognizers", Grammar = string.Join("\n", bare) }) is { Refusal: null } read)
			return read.Flagged;

		var rules = subject.Grammar
			.Split('\n')
			.Select(static line => line.Contains(" = ", StringComparison.Ordinal)
				? line[..(line.IndexOf(" = ", StringComparison.Ordinal) + 3)] + string.Join(" | ",
					line[(line.IndexOf(" = ", StringComparison.Ordinal) + 3)..].Split(" | ").Where(static one => !one.Contains('@', StringComparison.Ordinal)))
				: line);

		return ParseCostHarness.Read(subject with { Name = subject.Name + ", without standing still", Grammar = string.Join("\n", rules) }) is { Refusal: null, Flagged: true };
	}

	/// <summary>
	/// The shapes tolerated as exponential until the memo over characters, read from the list beside this file: each
	/// with its grammar, its pump and the reason, every one held to still being exponential.
	/// </summary>
	public static IReadOnlyList<(CostSubject Subject, string Reason)> Tolerated(bool direct)
	{
		var path    = Path.Combine(SourceRoot.Directory, "tests", "DotGram.Tests", "ParseCostHarness.Exponential.txt");
		var entries = new List<(CostSubject, string)>();
		var fields  = new Dictionary<string, string>(StringComparer.Ordinal);

		void Flush()
		{
			if (fields.Count == 0)
				return;

			var pump    = fields["pump"].Split('|');
			var grammar = fields["grammar"] switch
			{
				"(signed nest over characters)"  => SignedOverCharacters,
				"(cast-like pair over characters)" => CastOverCharacters,
				var written                      => written.Replace("\\n", "\n", StringComparison.Ordinal) + "\n",
			};

			entries.Add((
				new CostSubject(
					fields["family"], fields["name"], grammar, Entry: fields["entry"], Direct: direct,
					Pumps: [new CostPump(pump[0], pump[1], pump[2], pump[3], pump[4])], Exponential: true),
				fields["reason"]));

			fields.Clear();
		}

		foreach (var line in File.ReadLines(path))
		{
			if (line.StartsWith('#'))
				continue;

			if (line.Trim().Length == 0)
			{
				Flush();

				continue;
			}

			var colon = line.IndexOf(':', StringComparison.Ordinal);

			fields[line[..colon].Trim()] = line[(colon + 1)..].Trim();
		}

		Flush();

		return entries;
	}
}
