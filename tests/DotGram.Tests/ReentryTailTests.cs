using System;
using System.Collections.Generic;
using System.Diagnostics;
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
/// The check at a rule that comes back to itself through a recognizer that does not move (docs/syntax.md §7.2): where
/// nothing is read after the call back, an entry where one already stands is cut at once; elsewhere there is no check,
/// and the rule is written as it is without one.
/// </summary>
/// <remarks>
/// The cut at once is held to the parser without the check on every input up to five items over each shape's alphabet:
/// wherever that one ends, the same verdict, end, outcome and message, and the cut ends wherever it does not. Where the
/// shape is not one the cut applies to, the generated parser is the one without the check, character for character.
/// </remarks>
public sealed partial class ReentryTailTests
{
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

	/// <inheritdoc cref="AnswersAsWithoutTheCut"/>
	/// <remarks>Every input up to four items; DotGram.Tests.Slow reads them up to five.</remarks>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_cut_at_once_answers_as_the_parser_without_it(string name)
	{
		AnswersAsWithoutTheCut(name, longest: 4);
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

		foreach (var over in new[] { typeof(string), typeof(TextReader), typeof(Stream) })
		{
			var parser = over == typeof(string) ? span : view;

			foreach (var length in new[] { 4096, 16384, 65536 })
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

	/// <inheritdoc cref="RefusesALongBufferedRun"/>
	/// <remarks>A run of fifty thousand; DotGram.Tests.Slow reads a million.</remarks>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_counted_rule_refuses_a_long_buffered_run(bool direct)
	{
		RefusesALongBufferedRun(direct, length: 50_000);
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

	/// <inheritdoc cref="CountedAnswersAsWithout"/>
	/// <remarks>Every input up to three items; DotGram.Tests.Slow reads them up to four.</remarks>
	[Theory]
	[InlineData("T = @Still & n: T & 'b' | 'x'+", "xb")]
	[InlineData("T = P('a', 'b')\nP(x, y) = @Still & P(y, x) & x | y", "ab")]
	[InlineData("T = (@Still & T | 'a') & 'b'", "ab")]
	[InlineData("T = d: A & when @(d >= 1) & eof\nA : @int = 'a' => @(1) | @Still & i: A & 'b' => @(i + 1)", "ab")]
	[InlineData("T = A & 'c'\nA = 'a' | @Still & B\nB = A & 'b'", "abc")]
	public void A_cycle_with_something_read_after_the_call_back_is_counted(string grammar, string alphabet)
	{
		CountedAnswersAsWithout(grammar, alphabet, longest: 3);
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
}
