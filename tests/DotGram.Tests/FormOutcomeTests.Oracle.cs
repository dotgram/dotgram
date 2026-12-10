using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The outcome held to a definition that does not come from either reader: a reading refused as
/// <c>NoMatch</c> asked nothing of the input past its end, so an input that begins with it is
/// read the same way and refused at the same place, as <c>NoMatch</c> too (docs/syntax.md §7.5:
/// "input that was there and did not fit"). A reading that ran out and said <c>NoMatch</c> is told
/// by an extension of its input that answers otherwise — which no comparison of the readers can
/// show where all of them answer alike.
/// </summary>
/// <remarks>
/// <para>
/// The definition holds only where the furthest refusal is the reading's one refusal, so the
/// grammars are made for it: the published rule is a sequence of terminals and positive looks,
/// with no choice, repetition or call outside a look, and so it is read once, to the first item
/// that refuses. Inside a look anything goes. Elsewhere §7.5 answers from the furthest place: a
/// look starved where it began is passed over by a refusal further on, on input that was there,
/// and the parse is <c>NoMatch</c> there although an extension that lets the look hold reads on.
/// </para>
/// <para>
/// Positive looks only. A negative look holds where its body ran out, and what that body wanted is
/// the look's business (the rows of <see cref="Rows"/> that say so). Nor is the other direction
/// asked: a reading may run out where no extension helps (a look whose body wants two things at
/// one place), and §7.5 calls that <c>Starved</c>.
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
				var failure = OracleCheck(parser, rule, form, [input], alphabet, OracleExtension);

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
		var random   = new Random(20261210);
		var failures = new List<string>();
		var compiled = 0;
		var inputs   = Inputs(OracleAlphabet, OracleLongest).ToList();

		for (var round = 0; round < 120 && compiled < 40; round++)
		{
			var grammar = new LookGenerator(random).Build();

			Assembly direct, engine;

			try
			{
				direct = Build(grammar, direct: true, lexical: false, positionalFollow: false, buffered: true);
				engine = Build(grammar, direct: false, lexical: false, positionalFollow: false, buffered: true);
			}
			catch (Xunit.Sdk.XunitException)
			{
				// Refused by the compiler, or the emitted source did not compile: not this test's question.
				continue;
			}

			compiled++;

			foreach (var (parser, reader) in new[] { (direct, "direct"), (engine, "engine") })
				foreach (var form in new[] { "string", "reader", "stream" })
					if (OracleCheck(parser, "R0", form, inputs, OracleAlphabet, OracleExtension) is { } failure)
						failures.Add($"round {round}, {reader}, {form}: {failure}\n{grammar}");
		}

		Assert.True(compiled == 40, $"only {compiled} of 40 grammars compiled");
		Assert.True(failures.Count == 0, string.Join("\n", failures));
	}

	/// <summary>
	/// The first input refused as <c>NoMatch</c> that an extension of it, up to
	/// <paramref name="extension"/> characters of <paramref name="alphabet"/>, answers otherwise; null
	/// where there is none.
	/// </summary>
	static string? OracleCheck(Assembly parser, string rule, string form, IEnumerable<string> inputs, string alphabet, int extension)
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

				if (Asked(longer) is { } other && other != answer)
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
	sealed class LookGenerator(Random random)
	{
		int _count;

		public string Build()
		{
			_count = 1 + random.Next(3);

			var text = new StringBuilder();
			var top  = Enumerable.Range(0, 1 + random.Next(4)).Select(_ => random.Next(100) < 40 ? $"?=({Choice(0, 2)})" : Terminal());

			text.Append($"R0 = {string.Join(" & ", top)}\n");

			for (var i = 1; i < _count; i++)
				text.Append($"R{i} = {Choice(i, 2)}\n");

			text.Append("positional parse R0\n");

			return text.ToString();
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
			var roll = random.Next(depth > 0 ? 14 : 8);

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
				_  => $"?=({inner})",
			};
		}
	}
}
