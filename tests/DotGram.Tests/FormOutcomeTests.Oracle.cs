using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The outcome held to a definition that does not come from either reader: a reading refused as
/// <c>NoMatch</c> is a promise that no input that begins with it is accepted (docs/syntax.md §7.5:
/// "input that was there and did not fit"). A reading that ran out and said <c>NoMatch</c> is told
/// by an extension of its input that is accepted — which no comparison of the readers can show where
/// all of them answer alike.
/// </summary>
/// <remarks>
/// <para>
/// Two strengths. The exact one asks that an input that begins with a <c>NoMatch</c> is read the same
/// way and refused at the same place, as <c>NoMatch</c> too, which looks further than the extensions
/// asked: an extension said <c>Starved</c> may be accepted further on. It holds where the reading is
/// read once, to the first item that refuses: the published rule is a sequence of terminals and
/// positive looks, with no choice, repetition or call outside a look, and inside a look anything goes.
/// </para>
/// <para>
/// The promise asks only that no extension is accepted, which is all §7.5 says where the reading
/// decides: a reading that decided on input that ran out is <c>Starved</c> where more input may turn
/// the decision, and may be where it would not (a look whose body wants two things at one place, a
/// negative look refused where a way its body tried and gave back ran out), so an extension of a
/// <c>NoMatch</c> may be <c>Starved</c>, and one refused further on may be refused nearer. Nor is the
/// other direction asked: §7.5 calls a reading that ran out <c>Starved</c> where no extension helps.
/// </para>
/// </remarks>
public sealed partial class FormOutcomeTests
{
	/// <summary>The characters the oracle's grammars read and its inputs are made of.</summary>
	const string OracleAlphabet = "abc";

	/// <summary>The longest input asked, and how many characters each is extended by.</summary>
	const int OracleLongest = 4, OracleExtension = 3;

	/// <summary>
	/// Shapes found before the oracle was written, each of which some reader answered
	/// <c>NoMatch</c> where an extension of the input is read on.
	/// </summary>
	[Theory]
	[InlineData("R0 = 'x' & ?=(['a'..'b'] & \"cd\") & ['a'..'b'] & \"cd\"\npositional parse R0\n", "xac", "abcdx")]
	[InlineData("R0 = 'x' & ?=(['a'..'b'] & 'c') & ['a'..'b'] & 'c'\npositional parse R0\n", "xa", "abcx")]
	[InlineData("Start = R0 & eof\nR0 = ?=(('a' | \"aa\") & 'b')\npositional parse Start\n", "a", "ab")]
	[InlineData("R0 = ?=((\"aa\" | 'a') & 'b')\npositional parse R0\n", "a", "ab")]
	[InlineData("R0 = ?=((\"aa\" | 'a') & 'b') & any\npositional parse R0\n", "a", "ab")]
	public void A_refusal_no_extension_reads_on_is_not_starved_and_one_that_ran_out_is(string grammar, string input, string alphabet)
	{
		var rule = grammar.StartsWith("Start", StringComparison.Ordinal) ? "Start" : "R0";

		foreach (var direct in new[] { true, false })
		{
			var parser = Build(grammar, direct, lexical: false, positionalFollow: false, buffered: true);

			foreach (var form in new[] { "string", "reader", "stream" })
			{
				var failure = OracleCheck(parser, rule, form, [input], alphabet, OracleExtension, exact: true);

				Assert.True(failure is null, $"{(direct ? "direct" : "engine")}, {form}: {failure}\n{grammar}");
			}
		}
	}

	/// <summary>
	/// Random grammars with positive looks, every input up to <see cref="OracleLongest"/> characters
	/// over <see cref="OracleAlphabet"/>, in both readers and over a string, a reader and a stream.
	/// </summary>
	[Fact]
	public void Random_grammars_with_looks_are_refused_as_no_extension_would_read_on()
	{
		var failures = Oracle(20261210, 40, wide: false);

		Assert.True(failures.Count == 0, string.Join("\n", failures));
	}

	/// <summary>
	/// The promise over grammars with choices, atomic groups and looks of both kinds anywhere, the
	/// published rule included: a look decides on what its body read, an atomic group commits on what
	/// its looks decided, and a choice passes over an alternative refused on input that ran out, and
	/// none of it may say <c>NoMatch</c> where an extension is accepted.
	/// </summary>
	[Fact]
	public void Random_grammars_with_every_kind_of_look_and_commit_keep_the_promise()
	{
		var failures = Oracle(20261214, 60, wide: true);

		Assert.True(failures.Count == 0, $"{failures.Count} grammars told apart:\n" + string.Join("\n", failures));
	}

	/// <summary>
	/// The promise where it is broken most easily: choices between short alternatives with looks in
	/// them, committed and not, followed by what refuses on input that was there.
	/// </summary>
	[Fact]
	public void Random_choices_over_looks_keep_the_promise()
	{
		var failures = Oracle(20261212, 120, wide: true, commits: true);

		Assert.True(failures.Count == 0, $"{failures.Count} grammars told apart:\n" + string.Join("\n", failures));
	}

	/// <summary>
	/// The same over tokens, where every rule's answer stands where it returns (§4) and so commits as
	/// a group does. Tokens of one character only: where a longer token is cut short at the end the
	/// lexer takes a shorter one and says nothing of it, a gap of its own (<see cref="Rows"/>).
	/// </summary>
	[Fact]
	public void Random_choices_over_looks_over_tokens_keep_the_promise()
	{
		var failures = Oracle(20261213, 60, wide: true, commits: true, lexical: true);

		Assert.True(failures.Count == 0, $"{failures.Count} grammars told apart:\n" + string.Join("\n", failures));
	}

	/// <summary>The oracle over <paramref name="count"/> random grammars, one failure a grammar at most.</summary>
	/// <remarks><paramref name="wide"/>, <paramref name="commits"/>: the grammars of <see cref="LookGenerator"/>'s kinds, held to the promise.</remarks>
	/// <remarks><paramref name="lexical"/>: over tokens of one character, the grammar's rules called from the published one.</remarks>
	static List<string> Oracle(int seed, int count, bool wide, bool commits = false, bool lexical = false)
	{
		var random   = new Random(seed);
		var failures = new List<string>();
		var compiled = 0;
		var inputs   = Inputs(OracleAlphabet, OracleLongest).ToList();

		for (var round = 0; round < count * 3 && compiled < count; round++)
		{
			var grammar = (lexical ? Spaced : "") + new LookGenerator(random, wide || commits, commits, lexical).Build();

			Assembly direct, engine;

			try
			{
				direct = Build(grammar, direct: true, lexical, positionalFollow: false, buffered: !lexical);
				engine = Build(grammar, direct: false, lexical, positionalFollow: false, buffered: !lexical);
			}
			catch (Xunit.Sdk.XunitException refused) when (!refused.Message.Contains("Emitted source did not compile", StringComparison.Ordinal))
			{
				// Refused by the compiler: not this test's question. Emitted source that does not compile is.
				continue;
			}

			compiled++;

			var told = new[] { (direct, "direct"), (engine, "engine") }
				.SelectMany(static one => new[] { "string", "reader", "stream" }.Select(form => (one.Item1, one.Item2, form)))
				.Select(one => (one.Item2, one.form, failure: OracleCheck(one.Item1, "R0", one.form, inputs, OracleAlphabet, OracleExtension, exact: !wide && !commits)))
				.Where(static one => one.failure is not null)
				.ToList();

			if (told.Count > 0)
				failures.Add($"round {round}, {string.Join(", ", told.Select(static one => one.Item1 + " " + one.form))}: {told[0].failure}\n{grammar}");
		}

		Assert.True(compiled == count, $"only {compiled} of {count} grammars compiled");

		return failures;
	}

	/// <summary>
	/// The first input refused as <c>NoMatch</c> that an extension of it, up to
	/// <paramref name="extension"/> characters of <paramref name="alphabet"/>, answers otherwise —
	/// where <paramref name="exact"/>, any other answer, and otherwise an acceptance; null where there
	/// is none.
	/// </summary>
	static string? OracleCheck(Assembly parser, string rule, string form, IEnumerable<string> inputs, string alphabet, int extension, bool exact)
	{
		var answers = new Dictionary<string, string?>(StringComparer.Ordinal);

		string? Asked(string input)
		{
			if (!answers.TryGetValue(input, out var answer))
				answers[input] = answer = Answer(parser, rule, form, input, 0);

			return answer;
		}

		foreach (var input in inputs)
		{
			if (Asked(input) is not { } answer || !answer.StartsWith("NoMatch@", StringComparison.Ordinal))
				continue;

			foreach (var tail in Inputs(alphabet, extension).Skip(1))
			{
				var longer = input + tail;

				if (Asked(longer) is { } other && (exact ? other != answer : other.StartsWith("Success@", StringComparison.Ordinal)))
					return $"\"{input}\" is {answer}, but \"{longer}\" is {other}";
			}
		}

		return null;
	}

	/// <summary>
	/// Random grammars of up to three rules over <see cref="OracleAlphabet"/>: the first a sequence of
	/// terminals and positive looks, read once (above); the looks, and the rules they call, made of
	/// anything but negative looks.
	/// </summary>
	/// <remarks>
	/// <paramref name="wide"/>: choices, atomic groups and negative looks too, in the published rule
	/// as well, held to the promise. <paramref name="commits"/>: the published rule made mostly of
	/// choices, inside atomic groups and out, between short alternatives with looks in them, which is
	/// where a decision on input that ran out is passed over.
	/// </remarks>
	sealed class LookGenerator(Random random, bool wide = false, bool commits = false, bool single = false)
	{
		int _count;

		public string Build()
		{
			_count = commits ? single ? 2 : 1 : 1 + random.Next(3);

			var text = new StringBuilder();
			var top  = Enumerable.Range(0, 1 + random.Next(4)).Select(_ => Top());

			text.Append($"R0 = {string.Join(" & ", top)}\n");

			for (var i = 1; i < _count; i++)
				text.Append(commits ? $"R{i} = {Alternative()} | {Alternative()}\n" : $"R{i} = {Choice(i, 2)}\n");

			text.Append("positional parse R0\n");

			return text.ToString();
		}

		string Top()
		{
			if (commits)
			{
				return random.Next(100) switch
				{
					< 40 when single => "R1",
					< 40 => $"{{ {Alternative()} | {Alternative()} }}",
					< 60 => $"({Alternative()} | {Alternative()})",
					_    => Terminal(),
				};
			}

			return random.Next(100) switch
			{
				< 40          => $"?=({Choice(0, 2)})",
				< 50 when wide => $"?!({Choice(0, 2)})",
				< 65 when wide => $"{{ {Choice(0, 2)} }}",
				_             => Terminal(),
			};
		}

		/// <summary>An alternative of the commits kind: one or two terminals, short looks, a short group.</summary>
		string Alternative()
		{
			return string.Join(" & ", Enumerable.Range(0, 1 + random.Next(2)).Select(_ => random.Next(10) switch
			{
				< 5 => Terminal(),
				< 7 => $"?=({Short()})",
				< 9 => $"?!({Short()})",
				_   => $"{{ {Short()} | {Short()} }}",
			}));
		}

		/// <summary>One or two terminals, or a choice of two, and now and then a look among them.</summary>
		string Short()
		{
			return random.Next(10) switch
			{
				< 4 => Terminal(),
				< 7 => $"{Terminal()} & {Terminal()}",
				< 9 => $"{Terminal()} | {Terminal()}",
				_   => $"{Terminal()} & {(random.Next(2) == 0 ? "?=" : "?!")}({Terminal()})",
			};
		}

		string Choice(int index, int depth)
		{
			return random.Next(100) < 30 ? $"{Sequence(index, depth)} | {Sequence(index, depth)}" : Sequence(index, depth);
		}

		string Sequence(int index, int depth)
		{
			var length = 1 + random.Next(3);

			return string.Join(" & ", Enumerable.Range(0, length).Select(_ => Operand(index, depth)));
		}

		string Terminal()
		{
			if (single)
				return random.Next(3) switch { 0 => "'a'", 1 => "'b'", _ => "'c'" };

			return random.Next(8) switch
			{
				0 => "'a'",
				1 => "'b'",
				2 => "\"ab\"",
				3 => "\"bc\"",
				4 => "\"abc\"",
				5 => "['a'..'b']",
				6 => "any",
				_ => "'c'",
			};
		}

		string Operand(int index, int depth)
		{
			var roll = random.Next(depth > 0 ? wide ? 17 : 14 : 8);

			if (roll == 7 && index + 1 < _count)
				return $"R{index + 1 + random.Next(_count - index - 1)}";

			if (roll < 8)
				return Terminal();

			var inner = Choice(index, depth - 1);

			return roll switch
			{
				8  => $"({inner})?",
				9  => $"({inner} & 'c')*",
				10 => $"({inner} & 'c'){{1,2}}",
				11 => $"({inner})",
				14 => $"{{ {inner} }}",
				15 => $"?!({inner})",
				16 => $"?!({inner})",
				_  => $"?=({inner})",
			};
		}
	}
}
