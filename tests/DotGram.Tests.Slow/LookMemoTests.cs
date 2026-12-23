using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a reader over tokens remembers of a rule read inside a look (<c>Machine.Memo.cs</c>, the class
/// "while looking"): where it failed there, and where it succeeded and what it left. Held two ways:
/// the nests that cost two to their depth without it cost their depth with it, to 4,096 levels; and
/// the parser with it answers every text as the parser with no memo does — the outcome, the place,
/// the message and the value.
/// </summary>
/// <remarks>
/// <para>
/// <b>The shapes.</b> A nest that fails inside a look, tried two ways a level, the token that tells
/// the ways apart after the nest. A look and the text it looked at read again after it, at every
/// level. A look at a rule whose own guard reads a value the rule built, and the rule that value is
/// of read after the look.
/// </para>
/// <para>
/// <b>The tape.</b> There a value is built by the guard that asks for it, from the records under the
/// rule, and a reading answered from the memo wrote none: a rule a guard's value is built from is
/// read again inside a look, as it was, and the third shape stays as costly on the tape as it was.
/// </para>
/// </remarks>
public sealed class LookMemoTests(ITestOutputHelper output)
{
	const string Lexical =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'c']+\n" +
		"}\n";

	/// <summary>A nest tried two ways a level, behind a negative look: it fails at its innermost level, and the text is read by what follows the look.</summary>
	const string NestRefused =
		Lexical +
		"Start : @string = ?!Y & Rest & eof => @(\"ok\")\n" +
		"Y = '(' & Y & '+' | '(' & Y & '-' | Lexical.Name\n" +
		"Rest = ('(' | '=' | '+' | '-' | '!' | '.' | Lexical.Name)*\n" +
		"parse Start\n";

	/// <summary>The same nest behind a positive look, read again after it where the look held; and behind a negative one first, so that one token is asked under both.</summary>
	const string NestLooked =
		Lexical +
		"Start : @string = ?!(Y & '.') & ?=(Y & '!') & Y & '!' => @(\"y\") | ?!(Y & '.') & Y & eof => @(\"e\") | Rest & eof => @(\"ok\")\n" +
		"Y = '(' & Y & '+' | '(' & Y & '-' | Lexical.Name\n" +
		"Rest = ('(' | '=' | '+' | '-' | '!' | '.' | Lexical.Name)*\n" +
		"parse Start\n";

	/// <summary>A look at a bracket and the bracket read again after it, at every level: no rule read whole by the look, so no choice the analysis names keeps it.</summary>
	const string Pair =
		Lexical +
		"Start : @string = c: Condition & eof => @(c)\n" +
		"Condition : @string = l: Sum & '=' & r: Sum => @(l + \"=\" + r)\n" +
		"Sum : @string = l: Sum & '+' & r: Value => @(\"{\" + l + \"+\" + r + \"}\") | v: Value => @(v)\n" +
		"Value : @string = n: Lexical.Name => @(n) | ?=('(' & Sum & ')') & b: Bracket => @(b) | ?!('(' & Sum & ',') & b: BracketC => @(b) | '(' & v: Sum & ',' & w: Sum & ')' => @(\"<\" + v + \",\" + w + \">\") | '-' & v: Value => @(\"-\" + v)\n" +
		"Bracket : @string = '(' & v: Sum & ')' => @(\"(\" + v + \")\")\n" +
		"BracketC : @string = '(' & c: Condition & ')' => @(\"[\" + c + \"]\")\n" +
		"parse Start\n";

	/// <summary>A look at a rule whose guard reads the value it built, false of some values, and the rule that value is of read after the look.</summary>
	const string Guarded =
		Lexical +
		"Start : @string = v: Value & eof => @(v)\n" +
		"Value : @string = n: Lexical.Name => @(n) | '(' & ?=Probe & v: Value & ')' => @(\"(\" + v + \")\") | '(' & v: Value & ',' & w: Value & ')' => @(v + \",\" + w)\n" +
		"Probe = x: Value & when @(x.Length % 4 != 0)\n" +
		"parse Start\n";

	/// <summary>A line of the run, and of the file LOOKMEMO_OUT names: the ladders and what was compared, for a report.</summary>
	void Said(string line)
	{
		output.WriteLine(line);

		if (Environment.GetEnvironmentVariable("LOOKMEMO_OUT") is { Length: > 0 } file)
			lock (_compiled)
				System.IO.File.AppendAllText(file, line + "\n");
	}

	static string Grammar(string name)
	{
		return name switch
		{
			nameof(NestRefused) => NestRefused,
			nameof(NestLooked)  => NestLooked,
			nameof(Pair)        => Pair,
			_                   => Guarded,
		};
	}

	/// <summary>A text of each shape at a depth: the nest that costs two to it with nothing remembered.</summary>
	static string Nest(string name, int depth)
	{
		var open = string.Join(" ", Enumerable.Repeat("(", depth));

		return name switch
		{
			nameof(NestRefused) => open + " =",
			nameof(NestLooked)  => open + " =",
			nameof(Pair)        => open + " a " + string.Join(" ", Enumerable.Repeat(")", depth)) + " = a",
			_                   => open + " a " + string.Join(" ", Enumerable.Repeat(")", depth)),
		};
	}

	public static TheoryData<string, string> Ladders()
	{
		return new TheoryData<string, string>
		{
			{ nameof(NestRefused), "deferred" },
			{ nameof(NestRefused), "immediate" },
			{ nameof(NestRefused), "immediate, may throw" },
			{ nameof(NestLooked), "deferred" },
			{ nameof(NestLooked), "immediate" },
			{ nameof(NestLooked), "immediate, may throw" },
			{ nameof(Pair), "deferred" },
			{ nameof(Pair), "immediate" },
			{ nameof(Guarded), "immediate" },
		};
	}

	/// <summary>
	/// The entries of a shape's rules, a reading, from 256 levels to 4,096: each doubling of the depth no more than
	/// doubles them, give or take; and with nothing remembered the same shape multiplies them at every few levels.
	/// </summary>
	[Theory]
	[MemberData(nameof(Ladders))]
	public void A_nest_behind_a_look_costs_its_depth(string name, string carrier)
	{
		var with    = Compiled(Grammar(name), carrier, memo: true, counts: true);
		var without = Compiled(Grammar(name), carrier, memo: false, counts: true);

		long[] remembered = [.. new[] { 256, 512, 1024, 2048, 4096 }.Select(depth => Entries(with, Nest(name, depth)))];
		long[] forgotten  = [.. new[] { 6, 10, 14 }.Select(depth => Entries(without, Nest(name, depth)))];

		Said($"{name}, {carrier}: {string.Join(", ", remembered)} entries at 256 to 4,096 levels; with nothing remembered {string.Join(", ", forgotten)} at 6, 10 and 14.");

		for (var i = 1; i < remembered.Length; i++)
			Assert.True(remembered[i] <= 2.2 * remembered[i - 1], $"{name}, {carrier}: {string.Join(", ", remembered)} rule entries at 256, 512, 1,024, 2,048 and 4,096 levels.");

		Assert.True(
			forgotten[1] > 6 * forgotten[0] && forgotten[2] > 6 * forgotten[1],
			$"{name}, {carrier}, with nothing remembered: {string.Join(", ", forgotten)} rule entries at 6, 10 and 14 levels.");
	}

	/// <summary>
	/// On the tape the rule a guard's value is built from is read again inside a look: the third shape is not
	/// answered there, and this says so until it is.
	/// </summary>
	[Fact]
	public void A_look_at_a_guarded_rule_is_not_answered_on_the_tape()
	{
		var with    = Compiled(Grammar(nameof(Guarded)), "deferred", memo: true, counts: true);
		var without = Compiled(Grammar(nameof(Guarded)), "deferred", memo: false, counts: true);

		long[] entries   = [.. new[] { 6, 10, 14 }.Select(depth => Entries(with, Nest(nameof(Guarded), depth)))];
		long[] forgotten = [.. new[] { 6, 10, 14 }.Select(depth => Entries(without, Nest(nameof(Guarded), depth)))];

		Said($"Guarded, deferred: {string.Join(", ", entries)} entries at 6, 10 and 14 levels; with nothing remembered {string.Join(", ", forgotten)}.");

		Assert.True(entries[1] > 6 * entries[0] && entries[2] > 6 * entries[1], $"Guarded, deferred: {string.Join(", ", entries)} rule entries at 6, 10 and 14 levels.");
	}

	public static TheoryData<string, string> Shapes()
	{
		var shapes = new TheoryData<string, string>();

		foreach (var name in new[] { nameof(NestRefused), nameof(NestLooked), nameof(Pair), nameof(Guarded) })
			foreach (var carrier in new[] { "deferred", "immediate", "immediate, may throw" })
				shapes.Add(name, carrier);

		return shapes;
	}

	/// <summary>
	/// Random tokens, and nests of each shape with a token or two changed, dropped, doubled or cut away: fifty
	/// thousand texts a grammar and a carrier, each answered as the parser with no memo answers it.
	/// </summary>
	[Theory]
	[MemberData(nameof(Shapes))]
	public void A_shape_reads_random_tokens_as_the_parser_with_no_memo_does(string name, string carrier)
	{
		var with    = Compiled(Grammar(name), carrier, memo: true, counts: false);
		var without = Compiled(Grammar(name), carrier, memo: false, counts: false);
		var random  = new Random(name.Length * 131 + carrier.Length);

		string[] tokens = ["(", ")", "+", "-", "a", "b", "abc", "!", "=", ",", "."];

		var count = 0;
		var wrong = new List<string>();

		for (var i = 0; i < 50_000; i++)
		{
			var text = (i % 4) switch
			{
				0 => string.Join(" ", Enumerable.Range(0, random.Next(13)).Select(_ => tokens[random.Next(tokens.Length)])),
				1 => MemoUnitEqualityTests.Changed(Nest(name, random.Next(1, 9)), tokens, random),
				_ => MemoUnitEqualityTests.Changed(Drawn(name, random, random.Next(1, 6)), tokens, random),
			};

			var one   = MemoUnitEqualityTests.Answered(with, "TryParseStart", text);
			var other = MemoUnitEqualityTests.Answered(without, "TryParseStart", text);

			count++;

			if (one != other && wrong.Count < 20)
				wrong.Add($"'{text}':\n  with    {one}\n  without {other}");
		}

		Said($"{name}, {carrier}: {count:N0} answers compared, {wrong.Count} different.");

		Assert.True(wrong.Count == 0, $"{name}, {carrier}: of {count} answers, these differ:\n" + string.Join("\n", wrong));
	}

	/// <summary>
	/// The shipped parsers whose looks reach their recursion, on the carrier they ship on, where a cell holds a
	/// value: their corpora as <see cref="FailureMemoEqualityTests"/> reads them on the tape, answered as the parser
	/// with no memo answers them. T-SQL's is one pair of <see cref="TSqlMemoEqualityTests"/>.
	/// </summary>
	[Theory]
	[InlineData(SqlVariants.Standard)]
	public void A_shipped_parser_reads_its_corpus_as_with_no_memo_on_the_immediate_carrier(string grammar)
	{
		var with    = SqlVariants.Parser(grammar, "off", memo: true, counts: false, immediate: true, looking: true);
		var without = SqlVariants.Parser(grammar, "off", memo: false, counts: false, immediate: true);
		var plan    = MemoUnitEqualityTests.Planned(grammar, FailureMemoEqualityTests.Publications(with), new Random(grammar.Length * 104729));

		var (count, wrong) = FailureMemoEqualityTests.Read(with, without, plan);

		Said($"{grammar}, immediate: {count:N0} answers compared, {wrong.Count} different.");

		Assert.True(count >= 20_000, $"{grammar}: only {count} answers were compared.");
		Assert.True(wrong.Count == 0, $"{grammar}: of {count} answers, these differ:\n" + string.Join("\n", wrong.Take(20)));
	}

	/// <summary>A text of a shape's own language, its levels drawn at random.</summary>
	static string Drawn(string name, Random random, int depth)
	{
		if (depth == 0)
			return random.Next(3) switch { 0 => "a", 1 => "b", _ => "abc" };

		var inner = Drawn(name, random, depth - 1);

		switch (name)
		{
			case nameof(Pair):
			{
				var value = random.Next(5) switch
				{
					0 => $"( {inner} )",
					1 => $"( {inner} = {Drawn(name, random, random.Next(depth))} )",
					2 => $"( {inner} , {Drawn(name, random, random.Next(depth))} )",
					3 => $"- {inner}",
					_ => $"{inner} + {Drawn(name, random, random.Next(depth))}",
				};

				return depth > 1 || random.Next(2) == 0 ? value : value + " = " + Drawn(name, random, 0);
			}

			case nameof(Guarded):
				return random.Next(2) == 0 ? $"( {inner} )" : $"( {inner} , {Drawn(name, random, random.Next(depth))} )";

			default:
				return $"( {inner} {(random.Next(2) == 0 ? "+" : "-")}" + (random.Next(4) == 0 ? " !" : "");
		}
	}

	/// <summary>Rule entries of one reading, from a fresh zero.</summary>
	static long Entries(Type parser, string input)
	{
		var counters = parser.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.SelectMany(static type => type.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.Name.StartsWith("CountEntered_", StringComparison.Ordinal))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		parser.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input]);

		return counters.Sum(static counter => (long)counter.GetValue(null)!);
	}

	static readonly ConcurrentDictionary<(string Grammar, string Carrier, bool Memo, bool Counts), Lazy<Type>> _compiled = new();

	static Type Compiled(string grammar, string carrier, bool memo, bool counts)
	{
		return _compiled.GetOrAdd(
			(grammar, carrier, memo, counts),
			static key => new Lazy<Type>(() =>
			{
				var source = MemoUnitEqualityTests.Compile(key.Grammar, key.Carrier, units: null, key.Memo, reported: false, key.Counts, looking: key.Memo).Sources[0].Text;

				// The parsers as written, for a reading of them: LOOKMEMO_DUMP names the directory.
				if (Environment.GetEnvironmentVariable("LOOKMEMO_DUMP") is { Length: > 0 } dump)
				{
					System.IO.Directory.CreateDirectory(dump);
					System.IO.File.WriteAllText(
						System.IO.Path.Combine(dump, $"{Math.Abs(string.GetHashCode(key.Grammar, StringComparison.Ordinal) % 1000)}-{key.Carrier.Replace(", ", "-")}{(key.Memo ? "" : "-nomemo")}{(key.Counts ? "-counts" : "")}.cs"),
						"// " + key.Grammar.Replace("\n", "\n// ") + "\n" + source);
				}

				return EmittedCode.Compile(source, "Grammar", symbols: key.Counts ? ["DOTGRAM_COUNTS"] : null).GetType("Grammar")!;
			})).Value;
	}
}
