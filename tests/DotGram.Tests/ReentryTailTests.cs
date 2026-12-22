using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The check at a rule that comes back to itself through a recognizer that does not move (docs/syntax.md §7.2): where
/// nothing is read after the call back, an entry where one already stands is cut at once; elsewhere there is no check,
/// and the rule is written as it is without one.
/// </summary>
/// <remarks>
/// The cut at once is held to the parser without the check on every input up to five items over each shape's alphabet:
/// wherever that one ends, the same verdict, end, outcome and message, and the cut ends wherever it does not. Where the
/// shape is not one the cut applies to, the generated parser is the one without the check, character for character.
/// </remarks>
public sealed class ReentryTailTests
{
	/// <summary>The recognizers, which count their calls: past a cap no answer that ends comes near, the parse went round.</summary>
	const string Host = """
		[System.ThreadStatic] static int calls;
		public static void Reset() { calls = 0; }
		static void Count() { if (++calls > 20000) throw new System.InvalidOperationException("went round"); }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { Count(); return true; }
		static bool Ws(System.ReadOnlySpan<char> input, ref int p) { Count(); while (p < input.Length && input[p] == ' ') p++; return true; }
		static bool Half(System.ReadOnlySpan<char> input, ref int p) { Count(); if (p < input.Length && input[p] == '.') p++; return true; }
		""";

	/// <summary>
	/// The recognizer that never moves, for long input, with no cap: its calls are counted beside the generated code's
	/// own counters, where those are compiled in.
	/// </summary>
	const string LongHost = """
		internal static long CountHost = 0;
		public static void Reset() { }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { CountHost++; return true; }
		""";

	/// <summary>The same over the input view, for a reader and a stream.</summary>
	const string ViewHost = """
		internal static long CountHost = 0;
		public static void Reset() { }
		static bool Still(ParserInput<char> input, ref int p) { CountHost++; return true; }
		static bool Still(ParserInput<byte> input, ref int p) { CountHost++; return true; }
		""";

	/// <summary>
	/// The shapes, each with whether nothing is read after its call back, whether it is read as its twin past the
	/// recognizer instead (GrammarNormalizer.Guarded.cs), and the items its inputs are made of.
	/// </summary>
	static readonly (string Name, string Grammar, bool Tail, bool Taken, string Alphabet)[] Shapes =
	[
		("self",       "T = @Still & T | 'a' & T | eof",                                  true,  false, "ab"),
		("mutual",     "T = @Still & U | 'a'\nU = @Still & T | 'b' & T",                  true,  false, "ab"),
		("half",       "T = @Half & T | eof",                                             true,  false, ".x"),
		("second",     "T = 'a' & T | @Still & T | 'b'",                                  true,  false, "ab"),
		("giveback",   "T = S & 'c'\nS = @Still & S | 'a' | 'a' & 'b'",                   true,  false, "abc"),
		("lookahead",  "T = ?!'b' & @Still & T | 'a' & T | 'b'",                          true,  false, "ab"),
		("list",       "T = S & eof\nS = @Ws & S | Num & ('+' & S)?\nNum = ['0'..'9']+",  true,  false, "1+ "),
		("eof",        "T = A & eof\nA = @Still & A | 'a' & A | 'b'",                     true,  false, "abc"),
		("value",      "T = d: A & when @(d >= 2)\nA : @int = 'a' => @(1) | @Still & i: A => @(i + 1)", false, false, "a"),
		("sum",        "T = Sum & eof\nSum = Num | @Ws & Sum & '+' & Num\nNum = ['0'..'9']+", false, true,  "1+ "),
		("abc",        "T = A & 'c'\nA = 'a' | @Still & A & 'b'",                         false, true,  "abc"),
		("block",      "T = @Still & T & 'e' | 'x'",                                      false, true,  "xe"),
		("mixed",      "T = A & eof\nA = @Still & A | 'a' & A | 'b' | @Still & A & 'z'",  false, true,  "abz"),
	];

	public static TheoryData<string> Names()
	{
		var names = new TheoryData<string>();

		foreach (var shape in Shapes)
			names.Add(shape.Name);

		return names;
	}

	/// <summary>
	/// Which cycles are cut at once: none where something is read after the call back, or what is read depends on more
	/// than the position; those are found all the same, and told.
	/// </summary>
	[Theory]
	[InlineData("T = @Still & T | 'a' & T | eof", true)]
	[InlineData("T = S & eof\nS = @Ws & S | Num & ('+' & S)?\nNum = ['0'..'9']+", true)]
	[InlineData("T = ?='.' & @Still & T | ?!'.' & 'x'", true)]
	[InlineData("T = x: A\nA : @int = 'a' => @(1) | @Still & i: A => @(i + 1)", true)]
	[InlineData("T = (@Still & T | 'a') & 'b'", false)]
	[InlineData("T = ?=(@Still & T) & 'x' | 'y'", false)]
	[InlineData("T = 'x' | ?!'y' & (@Still & T)+", false)]
	[InlineData("T = { @Still & T } | 'a'", false)]
	[InlineData("T = d: A & when @(d >= 2)\nA : @int = 'a' => @(1) | @Still & i: A => @(i + 1)", false)]
	[InlineData("T = E\nE = @Still & E << 2 | E & '+' & E << 1 | 'x'", false)]
	[InlineData("context : @Ctx\nT = A\nA = when @(context.Depth >= 5) & 'x' | when @(context.Bump() > 0) & @Still & A", false)]
	public void Cut_at_once_where_nothing_is_read_after_the_call_back(string grammar, bool tail)
	{
		var graph = ExponentialRepetitionTests.Graph(grammar + "\nparse T", lexical: false, out _);
		var found = Reentry.FoundRules(graph);

		Assert.NotEmpty(found);

		foreach (var rule in found)
			Assert.Equal(tail, Reentry.Marked(graph, rule));

		Assert.Equal(tail, Reentry.MarkedRules(graph).Count > 0);
	}

	/// <summary>
	/// The cut at once, and a rule read as its twin past the recognizer, answer as the parser without either does
	/// wherever that one ends, input for input, in the reader by methods and in the engine, and end wherever it does not;
	/// where a shape is neither, its parser is the one without the check.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_cut_at_once_answers_as_the_parser_without_it(string name)
	{
		var (_, grammar, tail, taken, alphabet) = Shapes.Single(shape => shape.Name == name);

		var (ended, round) = (0, 0);

		foreach (var direct in new[] { true, false })
		{
			var (cut, cutSource)         = Build(grammar, direct, unchecked_: false);
			var (without, withoutSource) = Build(grammar, direct, unchecked_: true);

			// Every shape is checked now: cut at once, read as its twin, or counted. A counted shape whose levels a value tells
			// apart (class X) may answer otherwise than the parser without the check, and is held to it elsewhere.
			Assert.NotEqual(withoutSource, cutSource);

			if (!tail && !taken)
				continue;

			foreach (var input in Inputs(alphabet, 5))
			{
				var expected = Answer(without, input);
				var got      = Answer(cut, input);

				Assert.True(got != "LOOP", $"{name} {(direct ? "direct" : "engine")} \"{input}\": the cut goes round");

				if (expected == "LOOP")
				{
					round++;

					continue;
				}

				Assert.True(
					expected == got,
					$"{name} {(direct ? "direct" : "engine")} \"{input}\": without the check {expected} | cut {got}");

				ended++;
			}
		}

		TestContext.Current.SendDiagnosticMessage($"{name}: {ended} inputs answered alike, {round} where the parser without the check goes round");
	}

	/// <summary>What a reading may cost for each character of its input, in counted work.</summary>
	const long PerCharacter = 16;

	/// <summary>What a reading may cost besides, whatever its length.</summary>
	const long Besides = 256;

	/// <summary>
	/// A cycle cut at once reads long input in work linear in it, valid or not, by methods and in the engine, over a
	/// string, a reader and a stream: where the parser without the check goes round on the invalid input, and had the
	/// every entry up the calls been looked at, it would go round about the square of the input with a deep stack.
	/// </summary>
	/// <remarks>
	/// The work is counted, not timed: the rules' entries, the engine's calls and failures, the characters the runs
	/// stepped over and the recognizer's calls, held to <see cref="PerCharacter"/> a character and <see cref="Besides"/>.
	/// The milliseconds are in the message only.
	/// </remarks>
	[Theory]
	[InlineData("T = @Still & T | 'a' & T | eof", "", "b", true)]
	[InlineData("T = @Still & T | 'a' & T | eof", "", "b", false)]
	[InlineData("T = A & eof\nA = @Still & A | 'a' & A | 'b'", "b", "c", true)]
	[InlineData("T = A & eof\nA = @Still & A | 'a' & A | 'b'", "b", "c", false)]
	public void A_cut_at_once_reads_long_input_in_linear_time(string grammar, string end, string wrong, bool direct)
	{
		var span = Build(grammar, direct, unchecked_: false, host: LongHost, counts: true).Parser;
		var view = Build(grammar, direct, unchecked_: false, buffered: true, counts: true).Parser;

		var said = new List<string>();

		// The bound is a count a character, so one length tells linear from quadratic work: at push depth only the
		// shortest is read (TestDepth), the longer two at full depth.
		int[] lengths = [4096, 16384, 65536];

		var read = lengths.Take(TestDepth.Count($"{nameof(ReentryTailTests)}.{nameof(A_cut_at_once_reads_long_input_in_linear_time)}", lengths.Length, push: 1, "lengths")).ToArray();

		foreach (var over in new[] { typeof(string), typeof(TextReader), typeof(Stream) })
		{
			var parser = over == typeof(string) ? span : view;

			foreach (var length in read)
			{
				var valid   = new string('a', length) + end;
				var invalid = new string('a', length) + wrong;
				var watch   = Stopwatch.StartNew();

				var (answer, accepted) = Counted(parser, valid, over);

				Assert.Equal($"ok@{valid.Length}", answer);

				var acceptedTime = watch.Elapsed;

				watch.Restart();

				(answer, var refused) = Counted(parser, invalid, over);

				Assert.StartsWith($"no@{length} ", answer, StringComparison.Ordinal);

				var refusedTime = watch.Elapsed;

				said.Add($"{over.Name} {length}: {accepted:N0} / {refused:N0} counted ({acceptedTime.TotalMilliseconds:F1} / {refusedTime.TotalMilliseconds:F1} ms)");

				Assert.True(
					accepted <= PerCharacter * valid.Length + Besides && refused <= PerCharacter * invalid.Length + Besides,
					$"{over.Name} {length}: {accepted:N0} / {refused:N0} counted, against {PerCharacter} a character and {Besides} " +
					$"({acceptedTime.TotalMilliseconds:F1} / {refusedTime.TotalMilliseconds:F1} ms)");
			}

			// Short invalid input, where a count of the entries standing at a position would have multiplied.
			for (var length = 1; length <= 12; length++)
				Assert.StartsWith($"no@{length - 1} ", Answer(parser, new string('a', length - 1) + wrong, over), StringComparison.Ordinal);
		}

		TestContext.Current.SendDiagnosticMessage($"{(direct ? "direct" : "engine")}, valid / invalid: " + string.Join("; ", said));
	}

	/// <summary>
	/// A counted rule over a reader and a stream refuses a run of a million characters none of which it can begin with, in
	/// seconds and without a stack: the engine's entries are in its arena, and the buffer reads on for as many characters as
	/// the depth needs.
	/// </summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_counted_rule_refuses_a_long_buffered_run(bool direct)
	{
		var parser = Build("T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)", direct, unchecked_: false, buffered: true).Parser;
		var input  = new string('b', 1_000_000);

		foreach (var over in new[] { typeof(TextReader), typeof(Stream) })
		{
			var mark = OwnClock.Start();

			Assert.StartsWith("no@0 NoMatch", Answer(parser, input, over), StringComparison.Ordinal);

			var spent = OwnClock.Since(mark);

			Assert.True(spent.Own.TotalSeconds < 30, $"{over.Name}: {spent}");
		}
	}

	/// <summary>
	/// A cycle that may come back with nothing read after the call back, whose call back something besides the rest of
	/// its alternative sees (here a repetition marked recover), whose reading depends on a value it builds or on the
	/// context, or that a strength reads, is not cut at once but counted, in every reading form: every input it is given
	/// ends, refused where it needed the rule entered at one position more often than the input left plus one.
	/// </summary>
	[Theory]
	[InlineData("T = A & 'c'\nA = (@Still & A)? & @Still & A | 'b' & A", true)]
	[InlineData("T = A & eof\nA = 'a' & A | @Still & A | 'b' | B & 'z'\nB = @Still & A", true)]
	[InlineData("T = d: A & when @(d >= 5)\nA : @int = 'a' => @(1) | @Still & i: A => @(i + 1)", false)]
	[InlineData("T = E\nE = @Still & E << 2 | E & '+' & E << 1 | 'x'", true)]
	[InlineData("T = ((@Still & T & 'b' | 'x')* recover ',' & ';')* recover ';' & eof", true)]
	public void A_cycle_the_cut_cannot_take_is_counted(string grammar, bool unchained)
	{
		// A cycle that is no chain is refused by the build; with the chain test taken away it compiles, counted.
		var was = Reentry.ChainTestDisabledForTesting;

		Reentry.ChainTestDisabledForTesting = unchained;

		try
		{
			Counted(grammar);
		}
		finally
		{
			Reentry.ChainTestDisabledForTesting = was;
		}
	}

	static void Counted(string grammar)
	{
		var graph = ExponentialRepetitionTests.Graph(grammar + "\nparse T", lexical: false, out _);

		Assert.NotEmpty(Reentry.FoundRules(graph));
		Assert.All(Reentry.FoundRules(graph), rule => Assert.True(Reentry.Marked(graph, rule) || Reentry.Bounded(graph, rule), rule.Name));
		Assert.Contains(Reentry.FoundRules(graph), rule => Reentry.Bounded(graph, rule));

		foreach (var direct in new[] { true, false })
		{
			foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Deferred })
				foreach (var buffered in new[] { false, true })
				{
					var with = Generated(grammar, direct, carrier, buffered, unchecked_: false);

					Assert.Contains(with.Sources, static one => one.Contains("reentries", StringComparison.Ordinal));
					Assert.Contains(with.Told, static one => one.Id == Reentry.Reenters);
				}

			var (parser, _) = Build(grammar, direct, unchecked_: false);

			foreach (var input in Inputs("abx+;,", 3))
				Assert.True(Answer(parser, input) != "LOOP", $"{(direct ? "direct" : "engine")} \"{input}\" goes round\n{grammar}");
		}
	}

	/// <summary>
	/// A cycle that reads something after the call back on every way round, read as it is written, counts its entries
	/// standing at a position: it answers as the parser without the count wherever that one ends, input for input — verdict,
	/// end, outcome and message — by methods and in the engine, and ends wherever that one goes round.
	/// </summary>
	[Theory]
	[InlineData("T = @Still & n: T & 'b' | 'x'+", "xb")]
	[InlineData("T = P('a', 'b')\nP(x, y) = @Still & P(y, x) & x | y", "ab")]
	[InlineData("T = (@Still & T | 'a') & 'b'", "ab")]
	[InlineData("T = d: A & when @(d >= 1) & eof\nA : @int = 'a' => @(1) | @Still & i: A & 'b' => @(i + 1)", "ab")]
	[InlineData("T = A & 'c'\nA = 'a' | @Still & B\nB = A & 'b'", "abc")]
	public void A_cycle_with_something_read_after_the_call_back_is_counted(string grammar, string alphabet)
	{
		var (ended, round) = (0, 0);

		foreach (var direct in new[] { true, false })
		{
			var (counted, countedSource) = Build(grammar, direct, unchecked_: false);
			var (without, withoutSource) = Build(grammar, direct, unchecked_: true);

			Assert.NotEqual(withoutSource, countedSource);
			Assert.Contains("reentries", countedSource, StringComparison.Ordinal);

			foreach (var input in Inputs(alphabet, 4))
			{
				var expected = Answer(without, input);
				var got      = Answer(counted, input);

				Assert.True(got != "LOOP", $"{(direct ? "direct" : "engine")} \"{input}\": the count goes round");

				if (expected == "LOOP")
				{
					round++;

					continue;
				}

				Assert.True(
					expected == got,
					$"{(direct ? "direct" : "engine")} \"{input}\": without the count {expected} | counted {got}");

				ended++;
			}
		}

		Assert.True(round > 0, "no input the parser without the count goes round on: the grammar shows nothing");

		TestContext.Current.SendDiagnosticMessage($"{ended} inputs answered alike, {round} where the parser without the count goes round");
	}

	/// <summary>
	/// A cycle with something read after the call back, past a recognizer and nothing that reads a value or the context,
	/// is not checked at all: where the recognizer stands the rule is read as the left recursion it is without it, so no
	/// rule comes back to itself where it stands, and the build says how the rule is read.
	/// </summary>
	[Theory]
	[InlineData("T = Sum & eof\nSum = Num | @Ws & Sum & '+' & Num\nNum = ['0'..'9']+")]
	[InlineData("T = Sum & eof\nSum = Num | @Ws & Sum & '+' & Num | @Ws & Sum & '-' & Num\nNum = ['0'..'9']+")]
	[InlineData("T = A & eof\nA = B | @Ws & A & '+' & B\nB = Num | @Ws & B & '*' & Num\nNum = ['0'..'9']+")]
	[InlineData("T = Z* & eof\nZ = Sum & ';' | '1' | '+'\nSum = Num | @Ws & Sum & '+' & Num\nNum = ['0'..'9']+")]
	[InlineData("T = A & eof\nA = @Still & A | 'a' & A | 'b' | @Still & A & 'z'")]
	[InlineData("T = X & '#' & {Sum & '!'} & ';' | 'a'+ & '#' & {Sum & '!'} & eof\nX = 'a'* & 'a'* & 'a'* & 'a'* & 'a'* & 'a'* & 'a'* & 'a'*\nSum = Num | @Ws & Sum & '+' & Num\nNum = ['0'..'9']+")]
	[InlineData("T = @Still & T & 'e' | 'x'")]
	public void A_cycle_past_a_recognizer_that_stands_is_read_as_its_twin(string grammar)
	{
		var graph = ExponentialRepetitionTests.Graph(grammar + "\nparse T", lexical: false, out _);

		Assert.Empty(Reentry.FoundRules(graph));
		Assert.False(Reentry.Any(graph));

		foreach (var direct in new[] { true, false })
		{
			var with    = Generated(grammar, direct, CarrierKind.Auto, buffered: false, unchecked_: false);
			var without = Generated(grammar, direct, CarrierKind.Auto, buffered: false, unchecked_: true);

			Assert.NotEqual(without.Sources, with.Sources);
			Assert.Contains(with.Told, static one => one.Id == Reentry.Reenters && one.Message.Contains("is read as the left recursion", StringComparison.Ordinal));
		}
	}

	static (IReadOnlyList<string> Sources, IReadOnlyList<GramDiagnostic> Told) Generated(
		string grammar, bool direct, CarrierKind carrier, bool buffered, bool unchecked_)
	{
		var was = Reentry.Unchecked;

		try
		{
			Reentry.Unchecked = unchecked_;

			var result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = direct,
				Carrier        = carrier,
				BufferedInput  = buffered,
				BufferedBytes  = buffered,
				SymbolResolver = buffered ? StandingTurnTests.ViewResolver.Instance : PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});

			return ([.. result.Sources.Select(static one => one.Text)], result.Diagnostics);
		}
		finally
		{
			Reentry.Unchecked = was;
		}
	}

	/// <summary>The answer of one reading, and the work it counted from a fresh zero: every counter the parser was compiled with.</summary>
	static (string Answer, long Work) Counted(Assembly parser, string input, Type over)
	{
		var counters = ParseCostHarness.Counters(parser.GetType("Probe")!);

		Assert.True(counters.Count > 1, "the counters of the generated code were not compiled in");

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		var answer = Answer(parser, input, over);

		return (answer, counters.Sum(static counter => (long)counter.GetValue(null)!));
	}

	static (Assembly Parser, string Source) Build(string grammar, bool direct, bool unchecked_, bool buffered = false, string? host = null, bool counts = false)
	{
		GramCompilation result;

		var was = Reentry.Unchecked;

		Reentry.Unchecked = unchecked_;

		try
		{
			result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = direct,
				BufferedInput  = buffered,
				BufferedBytes  = buffered,
				CountRules     = counts,
				SymbolResolver = buffered ? StandingTurnTests.ViewResolver.Instance : PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});
		}
		finally
		{
			Reentry.Unchecked = was;
		}

		EmittedCode.Quiet(result.Diagnostics.Where(static one => one.Id != GramCompiler.BufferedUnsupported));

		var parser = EmittedCode.Compile(
			result.Sources[0].Text, className: "Probe", declarationMembers: host ?? (buffered ? ViewHost : Host),
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: counts ? ["DOTGRAM_COUNTS"] : null);

		return (parser, result.Sources[0].Text);
	}

	/// <summary>The verdict, where it ended, and for a refusal its outcome and message; <c>LOOP</c> where the recognizers went past their cap.</summary>
	static string Answer(Assembly parser, string input, Type? over = null)
	{
		over ??= typeof(string);

		var type = parser.GetType("Probe")!;

		type.GetMethod("Reset")!.Invoke(null, null);

		object match;

		try
		{
			match = over == typeof(string)
				? type.GetMethod("TryParseT", [typeof(string)])!.Invoke(null, [input])!
				: type.GetMethod("TryParseT", [over, typeof(int?), typeof(int?)])!.Invoke(null,
				[
					over == typeof(Stream) ? new MemoryStream(Encoding.ASCII.GetBytes(input)) : new StringReader(input),
					null,
					1 << 20,
				])!;
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException?.Message == "went round" || thrown.InnerException is InsufficientExecutionStackException)
		{
			return "LOOP";
		}

		object? Read(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return (bool)Read("IsSuccess")!
			? $"ok@{(long)Read("Position")! + (int)Read("Length")!}"
			: $"no@{Read("Position")} {Read("Outcome")} {Read("Error")}";
	}

	/// <summary>
	/// Every string over <paramref name="alphabet"/> no longer than <paramref name="longest"/>; at push depth one character
	/// shorter, where that leaves three or more (<see cref="TestDepth"/>).
	/// </summary>
	static IEnumerable<string> Inputs(string alphabet, int longest, [CallerMemberName] string test = "")
	{
		var level   = new List<string> { "" };
		var reached = TestDepth.Count($"{nameof(ReentryTailTests)}.{test}/{alphabet}", longest, longest >= 4 ? longest - 1 : longest, "characters at most");

		yield return "";

		for (var length = 1; length <= reached; length++)
		{
			level = [.. level.SelectMany(prefix => alphabet.Select(c => prefix + c))];

			foreach (var input in level)
				yield return input;
		}
	}
}
