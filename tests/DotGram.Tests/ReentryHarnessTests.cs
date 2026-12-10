using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The check on a rule that comes back to itself through a recognizer that does not move — cut at once where nothing
/// is read after the call back, and nothing elsewhere — held to the parser without it: wherever that parser answers,
/// the checked one answers the same — verdict, position and message — in every reading form; where it goes round for
/// ever, the checked one ends where it cuts, and is the same parser, character for character, where it does not.
/// </summary>
/// <remarks>
/// <para>
/// The oracle is the same grammar compiled with the check off (<see cref="Reentry.Unchecked"/>), its recognizers
/// counting their calls and throwing past a cap no answer that ends comes near: that is what going round for ever is
/// taken to be. The grammars are small and many: one and two recursive alternatives in either order, segments after
/// the call that read something or may read nothing, an operand before it that may read nothing, mutual recursion,
/// recursion in a repetition and in lookaheads of either sign, in the rule and in another rule of the cycle, a
/// recognizer that stands at some positions only, sequential entries, a rule read at a strength. The inputs are every
/// string up to a length over each grammar's alphabet.
/// </para>
/// <para>
/// Run on request (<c>DOTGRAM_REENTRY_HARNESS=1</c>; <c>DOTGRAM_REENTRY_HARNESS_OUT</c> for the report): it compiles
/// thousands of parsers. <c>Fixtures</c> runs the short list on every request too.
/// </para>
/// <para>
/// A rule read past a recognizer that stands, as the left recursion it is without it (GrammarNormalizer.Guarded.cs),
/// takes the most steps what follows accepts; the oracle takes the fewest and leaves the rest to what follows. Where
/// the top reads the same steps after the rule (<see cref="ValuedTop"/>), the two answer one verdict at one end with the
/// text split between the rule and what follows in another place, and that, told apart from the rest by
/// <see cref="Resplit"/>, is the one disagreement the harness allows; anything else is a defect.
/// </para>
/// </remarks>
public sealed partial class ReentryHarnessTests
{
	/// <summary>
	/// A cycle cut at once, or one whose entries at a position are counted, read from a position, in a window and searched
	/// for, answers as without the check wherever that one ends, and ends where it goes round.
	/// </summary>
	[Theory]
	[InlineData(true, "T = A & 'c'\nA = 'a' & A | @Still & A | 'b'")]
	[InlineData(false, "T = A & 'c'\nA = 'a' & A | @Still & A | 'b'")]
	[InlineData(true, "T = A & 'c'\nA = @Half & A | 'a' & A | 'b'")]
	[InlineData(false, "T = A & 'c'\nA = @Half & A | 'a' & A | 'b'")]
	[InlineData(true, "T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)")]
	[InlineData(false, "T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)")]
	[InlineData(true, "T = A & 'c'\nA = @Still & A & 'b' & when @(true) | 'a'")]
	[InlineData(false, "T = A & 'c'\nA = @Still & A & 'b' & when @(true) | 'a'")]
	public void A_cut_reads_from_a_position_and_in_a_search_as_without_the_check(bool direct, string grammar)
	{
		var oracle     = BuildPublished(grammar + "\npositional parse T\nfind T", direct, unchecked_: true);
		var checkedOne = Patient(BuildPublished(grammar + "\npositional parse T\nfind T", direct, unchecked_: false));

		foreach (var input in new[] { "xabc", "abcabbc", "xabbbcy", "abc;abbc" })
		{
			Agrees(Found(oracle, input), Found(checkedOne, input));

			for (var at = 0; at < input.Length; at++)
			{
				Agrees(From(oracle, input, at, null), From(checkedOne, input, at, null));

				for (var length = 0; at + length <= input.Length; length++)
					Agrees(From(oracle, input, at, length), From(checkedOne, input, at, length));
			}
		}
	}

	/// <inheritdoc cref="CountAgrees"/>
	/// <remarks>
	/// A quarter of the short grid, each written shape with one of its segments and tops, every combination on some shape;
	/// DotGram.Tests.Slow reads them all.
	/// </remarks>
	[Fact]
	public void The_count_agrees_with_the_reference_with_it_and_without()
	{
		CountAgrees(WrittenGrammars(Requested).Where(static (_, at) => Requested || at % 4 == at / 4 % 4));
	}

	/// <summary>
	/// A counted rule refuses a run four thousand characters long by methods on a stack of a quarter of a megabyte, small
	/// enough that the reading is carried onto stacks of its own: the refusal, not an exception and not a reading that never
	/// ends. DotGram.Tests.Slow reads forty thousand on the test's own stack.
	/// </summary>
	[Fact]
	public void A_deep_refusal_is_carried_across_stacks_and_ends()
	{
		DeepCallGraphs.OnThread(static () => DeepRefusalEnds(4_000), 256 << 10);
	}

	/// <summary>
	/// A grammar cut in two whose tokenizer reads a rule that comes back to itself compiles, and reads as without the check;
	/// one whose counted cycle is no chain (a call back inside a repetition) is refused, and reads so with the chain test
	/// taken away.
	/// </summary>
	[Theory]
	[InlineData("Rest   = @Dot & Rest & 'b' | \"*)\"", "ab (*.*)b", true)]
	[InlineData("Rest   = ([^ '*'] | @Dot & Rest)* & \"*)\"", "ab (**)", false)]
	[InlineData("Rest   = @Dot & Rest | [^ '*'] & Rest | \"*)\"", "ab (*.x.*)", true)]
	public void A_tokenizer_rule_that_comes_back_compiles(string rest, string input, bool chain)
	{
		var grammar = "using Lexical;\ntrivia = { ' '* }\nnamespace Lexical\n{\n\ttrivia = none\n\tName   = ['a'..'z']+\n\tRemark = \"(*\" & Rest\n\t" + rest + "\n}\nT = Name & Remark";

		foreach (var direct in new[] { true, false })
		{
			Assert.Equal(chain, Build(grammar, direct, tape: false, buffered: false, unchecked_: false, lexical: true) is not null);

			var oracle     = Build(grammar, direct, tape: false, buffered: false, unchecked_: true, lexical: true)!;
			var checkedOne = Build(grammar, direct, tape: false, buffered: false, unchecked_: false, lexical: true, chainTest: chain)!;

			Assert.True(checkedOne.Marked);
			Assert.StartsWith("ok@", Answer(Patient(oracle.Assembly), input, typeof(string)), StringComparison.Ordinal);
			Assert.Equal(Answer(oracle.Assembly, input, typeof(string)), Answer(Patient(checkedOne.Assembly), input, typeof(string)));
		}
	}

	[Fact]
	public void Fixtures()
	{
		if (!Requested)
			return;

		// One or some of them, by their places in the list, where a run is to be narrowed.
		var only = Environment.GetEnvironmentVariable("DOTGRAM_REENTRY_HARNESS_ONLY") is { } some
			? some.Split(',').Select(int.Parse).Select(at => Named[at]).ToArray()
			: Named;

		var tally = Run(only, 5, 3, "reentry-harness-fixtures.txt");

		Assert.Equal(only.Length, tally.Grammars);
		Assert.True(tally.Differ == 0, string.Join("\n\n", tally.Problems.Take(10)));

		if (only.Any(static one => one.StartsWith(ValuedTop, StringComparison.Ordinal)))
			Assert.True(tally.Resplit > 0, "no valued fixture was split differently from the oracle: the classifier saw nothing");
	}

	/// <summary>
	/// The grammars a check on the position answers otherwise: found, told and counted in every reading; every input up to
	/// four items ends; and some input the parser without the check accepted is refused, so each is a change and not a
	/// grammar that merely looks like one.
	/// </summary>
	[Fact]
	public void Known_disagreements_are_counted()
	{
		foreach (var (grammar, why) in Known)
		{
			var changed = 0;

			foreach (var direct in new[] { true, false })
				foreach (var tape in new[] { false, true })
					foreach (var buffered in new[] { false, true })
					{
						var checkedOne = Build(grammar, direct, tape, buffered, unchecked_: false)!;
						var oracle     = Build(grammar, direct, tape, buffered, unchecked_: true)!;

						Assert.True(checkedOne.Marked, why);
						Assert.Contains("reentries", checkedOne.Source, StringComparison.Ordinal);

						if (buffered)
							continue;

						foreach (var input in Inputs(Alphabet(grammar), 4))
						{
							var got      = Answer(Patient(checkedOne.Assembly), input, typeof(string));
							var expected = Answer(oracle.Assembly, input, typeof(string));

							Assert.True(got != "LOOP" && !got.StartsWith("EXC", StringComparison.Ordinal), $"\"{input}\": {got}\n{grammar}");

							if (expected.StartsWith("ok@", StringComparison.Ordinal) && !got.StartsWith("ok@", StringComparison.Ordinal))
								changed++;
						}
					}

			Assert.True(changed > 0, $"no input the parser without the check accepted is refused: {why}\n{grammar}");
		}
	}

	/// <summary>
	/// The changes the release notes name, answer by answer, by methods and in the engine: what the parser without the count
	/// answered, and what the counted one answers. A grammar whose counted cycle is no chain is refused by the build, and
	/// answers so with the chain test taken away.
	/// </summary>
	[Theory]
	[InlineData("T : @int = x: F & when @(x >= 5) => @(x)\nF : @int = eof => @(0) | @Still & g: F => @(g + 1)", "", "ok@0 5", "no@0", true)]
	[InlineData("T : @int = x: G & when @(x >= 5) => @(x)\nG : @int = 'a' => @(1) | @Still & g: G & 'b'? => @(g + 1)", "a", "ok@1 5", "no@", false)]
	[InlineData("context : @Ctx\nT = A & eof\nA = @Still & when @(context.Bump() < 10) & A & 'b' | when @(context.Depth >= 5) & 'a'", "a", "ok@1", "no@", true)]
	[InlineData("context : @Ctx\nT = A & eof\nA = @Still & when @(context.Bump() < 10) & A & 'b' | when @(context.Depth >= 5) & 'a'", "ab", "ok@2", "no@", true)]
	[InlineData("context : @Ctx\nT = A & 'x' | when @(context.Depth >= 5) & 'a'\nA = 'a' | @Still & when @(context.Bump() < 10) & A & 'b'", "a", "ok@1", "no@", true)]
	[InlineData("context : @Ctx\nT = A\nA = when @(context.Depth >= 5) & 'x' | when @(context.Bump() > 0) & @Still & A", "x", "ok@1", "no@", true)]
	public void The_changed_answers_are_the_ones_the_notes_name(string grammar, string input, string before, string after, bool chain)
	{
		foreach (var direct in new[] { true, false })
		{
			Assert.Equal(chain, Build(grammar, direct, tape: false, buffered: false, unchecked_: false) is not null);

			var oracle     = Build(grammar, direct, tape: false, buffered: false, unchecked_: true)!;
			var checkedOne = Build(grammar, direct, tape: false, buffered: false, unchecked_: false, chainTest: chain)!;

			Assert.StartsWith(before, Answer(Patient(oracle.Assembly), input, typeof(string)), StringComparison.Ordinal);
			Assert.StartsWith(after, Answer(Patient(checkedOne.Assembly), input, typeof(string)), StringComparison.Ordinal);
		}
	}

	[Fact]
	public void Enumeration()
	{
		if (!Requested)
			return;

		var tally = Run(Enumerated(), Wide ? 4 : 3, 2, Wide ? "reentry-harness-wide.txt" : "reentry-harness-enumeration.txt");

		Assert.True(tally.Marked > 0);
		Assert.True(tally.Valued > 0 && tally.Resplit > 0, "no valued top was built and split differently from the oracle: the classifier saw nothing");
		Assert.True(tally.Differ == 0, string.Join("\n\n", tally.Problems.Take(10)));
	}
}
