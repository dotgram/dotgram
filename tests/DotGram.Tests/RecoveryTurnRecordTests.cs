using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A repetition marked <c>recover</c> in a rule that calls itself keeps a record of each turn on the arena, and that
/// record keeps in its call field how many ties stood when the turn began, not a call. Giving back a reading that a
/// <c>when</c> guard had built values over takes those records off again, and the engine used to look each one up in
/// the links of the call its call field named: past the end of the link table it threw
/// <see cref="IndexOutOfRangeException"/> where the parser should have answered.
/// </summary>
/// <remarks>
/// Only the kinds of entry the value walk links are looked up now, by the same test the walk links them by. The grammar
/// here gives the turn records more ties than the arena has entries: forty alternatives each refused one character in,
/// before the rule with the repetition is read from the start. Every row is read with the methods and in the engine,
/// over a string and over a reader buffered one character at a time; a stream of bytes is not, since a recovery reports
/// lines and columns, which need characters.
/// </remarks>
public sealed class RecoveryTurnRecordTests
{
	/// <summary>Forty alternatives, each refused at the second character with its own expectation.</summary>
	static readonly string Wide =
		"Wide = " + string.Join(" | ", Enumerable.Range(0, 40).Select(static i => "B" + i)) + "\n" +
		string.Concat(Enumerable.Range(0, 40).Select(static i => $"B{i} = 'b' & \"q{i}\"\n"));

	/// <summary>The rule with the repetition, written plain and optional.</summary>
	static string Grammar(bool optional)
	{
		var turns = optional ? "(('c')+ recover 'c')?" : "('c')+ recover 'c'";

		return "T : @int = Wide => @(0) | d: A & 'c' => @(d)\n" + Wide +
			$"A : @int = 'a' => @(1) | 'b' & i: A & {turns} & when @(i != 2) => @(i + 1)";
	}

	const string Host = "public static void Reset() { }";

	/// <summary>
	/// The parsers of <see cref="Grammar"/>, plain and optional, by methods and in the engine, over a string and a reader:
	/// built once each and read by every row, which built its four again.
	/// </summary>
	static readonly ConcurrentDictionary<(bool Optional, bool Direct, bool Buffered), Assembly> Parsers = new();

	static Assembly Built(bool optional, bool direct, bool buffered)
	{
		return Parsers.GetOrAdd((optional, direct, buffered), static key => Build(Grammar(key.Optional), key.Direct, key.Buffered, Host));
	}

	/// <summary>
	/// Readings given back after a guard built values over them, where a turn record stood among what is given back:
	/// each answers, accepting or refusing, as the grammar says.
	/// </summary>
	[Theory]
	[InlineData(false, "bacc", "ok@4 2")]
	[InlineData(false, "baccc", "ok@5 2")]
	[InlineData(false, "bac", "no@3 Starved Expected 'c'.")]
	[InlineData(false, "baa", "no@3 Starved Expected 'c'.")]
	[InlineData(false, "bbaccc", "no@6 Starved Expected 'c'.")]
	[InlineData(false, "bbacccc", "no@7 Starved Expected 'c'.")]
	[InlineData(false, "bq7", "ok@3 0")]
	[InlineData(true, "bac", "ok@3 2")]
	[InlineData(true, "bacc", "ok@4 2")]
	[InlineData(true, "baa", "no@3 Starved Expected 'c'.")]
	[InlineData(true, "bbacc", "no@5 Starved Expected 'c'.")]
	[InlineData(true, "bbaccc", "no@6 Starved Expected 'c'.")]
	public void A_turn_record_given_back_is_not_read_as_a_call(bool optional, string input, string expected)
	{
		foreach (var direct in new[] { true, false })
		{
			var span = Built(optional, direct, buffered: false);
			var view = Built(optional, direct, buffered: true);

			Assert.Equal(expected, Answer(span, input, typeof(string)));
			Assert.Equal(expected, Answer(view, input, typeof(TextReader)));
		}
	}

	/// <summary>The recognizer that never moves, counting its calls: past the cap the parse went round.</summary>
	const string CountedHost = """
		static int calls;
		public static void Reset() { calls = 0; }
		static void Count() { if (++calls > 50) throw new System.InvalidOperationException("went round"); }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { Count(); return true; }
		""";

	/// <summary>
	/// The same record reached through a recognizer that stands, where the rule comes back to itself at the same place:
	/// its cycle is no chain (the turns read a run of <c>'c'</c> two ways, or may read nothing), so the build refuses it
	/// (docs/syntax.md §7.2); with the chain test taken away the parse refuses or goes round, and throws nothing else.
	/// </summary>
	[Theory]
	[InlineData("('c')+ recover 'c'")]
	[InlineData("(('c')+ recover 'c')?")]
	public void Through_a_recognizer_that_stands_it_refuses_or_goes_round(string turns)
	{
		var grammar =
			"T : @int = d: A & 'c' => @(d)\n" +
			$"A : @int = B => @(5) | @Still & i: A & {turns} & when @(i != 2) => @(i + 1)\n" +
			"B = 'a' | 'b'";

		Assert.Contains(
			GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
			{
				ClassName      = "Probe",
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			}).Diagnostics,
			static one => one.Id == Reentry.Reenters && one.Severity == GramSeverity.Error);

		foreach (var direct in new[] { true, false })
		{
			var was = Reentry.ChainTestDisabledForTesting;

			Assembly parser;

			try
			{
				Reentry.ChainTestDisabledForTesting = true;

				parser = Build(grammar, direct, buffered: false, host: CountedHost);
			}
			finally
			{
				Reentry.ChainTestDisabledForTesting = was;
			}

			foreach (var input in new[] { "aa", "ab", "ba" })
			{
				var answer = Answer(parser, input, typeof(string));

				Assert.True(
					answer == "LOOP" || answer.StartsWith("no@", StringComparison.Ordinal),
					$"{(direct ? "direct" : "engine")} \"{input}\": {answer}");
			}
		}
	}

	static Assembly Build(string grammar, bool direct, bool buffered, string host)
	{
		var result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = direct,
			BufferedInput  = buffered,
			SymbolResolver = buffered ? StandingTurnTests.ViewResolver.Instance : PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(
			result.Sources[0].Text, className: "Probe", declarationMembers: host,
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	/// <summary>
	/// Where it ended and the value, or where it refused, its outcome and message; <c>LOOP</c> where the recognizer went
	/// past its cap.
	/// </summary>
	static string Answer(Assembly parser, string input, Type over)
	{
		var type = parser.GetType("Probe")!;

		type.GetMethod("Reset")!.Invoke(null, null);

		object match;

		try
		{
			match = over == typeof(string)
				? type.GetMethod("TryParseT", [typeof(string)])!.Invoke(null, [input])!
				: type.GetMethod("TryParseT", [over, typeof(int?), typeof(int?)])!.Invoke(null,
				[
					new StringReader(input),
					1,
					null,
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
			? $"ok@{(long)Read("Position")! + (int)Read("Length")!} {Read("Value")}"
			: $"no@{Read("Position")} {Read("Outcome")} {Read("Error")}";
	}
}
