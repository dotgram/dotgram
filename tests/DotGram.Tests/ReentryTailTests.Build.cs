using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What the shapes of <see cref="ReentryTailTests"/> are, how a parser of one is built and how it answers: shared with
/// DotGram.Tests.Slow, which reads the shapes over longer inputs and the buffered run at its full length.
/// </summary>
public sealed partial class ReentryTailTests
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

	static IEnumerable<string> Inputs(string alphabet, int longest)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var length = 1; length <= longest; length++)
		{
			level = [.. level.SelectMany(prefix => alphabet.Select(c => prefix + c))];

			foreach (var input in level)
				yield return input;
		}
	}

	/// <summary>
	/// The cut at once, and a rule read as its twin past the recognizer, answer as the parser without either does
	/// wherever that one ends, input for input, in the reader by methods and in the engine, and end wherever it does not;
	/// where a shape is neither, its parser is the one without the check.
	/// </summary>
	/// <param name="longest">How many items the longest input is.</param>
	static void AnswersAsWithoutTheCut(string name, int longest)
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

			foreach (var input in Inputs(alphabet, longest))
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

	/// <summary>
	/// A counted rule over a reader and a stream refuses a run of a million characters none of which it can begin with, in
	/// seconds and without a stack: the engine's entries are in its arena, and the buffer reads on for as many characters as
	/// the depth needs.
	/// </summary>
	/// <param name="length">How many characters the run is.</param>
	static void RefusesALongBufferedRun(bool direct, int length)
	{
		var parser = Build("T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)", direct, unchecked_: false, buffered: true).Parser;
		var input  = new string('b', length);

		foreach (var over in new[] { typeof(TextReader), typeof(Stream) })
		{
			var watch = Stopwatch.StartNew();

			Assert.StartsWith("no@0 NoMatch", Answer(parser, input, over), StringComparison.Ordinal);
			Assert.True(watch.Elapsed.TotalSeconds < 30, $"{over.Name}: {watch.Elapsed}");
		}
	}

	/// <summary>
	/// A cycle that reads something after the call back on every way round, read as it is written, counts its entries
	/// standing at a position: it answers as the parser without the count wherever that one ends, input for input — verdict,
	/// end, outcome and message — by methods and in the engine, and ends wherever that one goes round.
	/// </summary>
	/// <param name="longest">How many items the longest input is.</param>
	static void CountedAnswersAsWithout(string grammar, string alphabet, int longest)
	{
		var (ended, round) = (0, 0);

		foreach (var direct in new[] { true, false })
		{
			var (counted, countedSource) = Build(grammar, direct, unchecked_: false);
			var (without, withoutSource) = Build(grammar, direct, unchecked_: true);

			Assert.NotEqual(withoutSource, countedSource);
			Assert.Contains("reentries", countedSource, StringComparison.Ordinal);

			foreach (var input in Inputs(alphabet, longest))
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
}
