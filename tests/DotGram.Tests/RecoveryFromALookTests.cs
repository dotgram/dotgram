using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule that marks a repetition <c>recover</c> recovers as written wherever it is reached from:
/// called directly, asked by a lookahead, or looked for as a synchronization (§8.2, "a rule plans
/// its own"). Each answer is held to what reading the rule itself decides, over every input up to
/// a length, with the direct reader and without it, as a string and through a reader.
/// </summary>
/// <remarks>
/// Such a rule that records nothing was read by a scanner, which commits to what it reads and so
/// read the marked repetition as a plain one: a lookahead or a synchronization asking for it was
/// told no where the rule itself, and the reader over a <see cref="TextReader"/>, said yes.
/// </remarks>
public sealed class RecoveryFromALookTests
{
	/// <summary>
	/// The rule, reached from a positive and a negative lookahead and directly. <c>Row+</c> wants one
	/// row at least, so a bad row stepped over is the difference between reading <c>Rows</c> and not.
	/// </summary>
	const string Looked =
		"""
		Row    = 'a' & ';'
		Rows   = Row+ recover ';' & '.'
		Ahead  = ?=Rows & any*
		Not    = ?!Rows & any*
		Direct = Rows & any*
		positional parse Rows
		positional parse Ahead
		positional parse Not
		positional parse Direct
		""";

	/// <summary>The same rule as the synchronization of another recovering repetition.</summary>
	const string Synced =
		"""
		Row   = 'a' & ';'
		Rows  = Row+ recover ';' & '.'
		Item  = 'x'
		Outer = Item* recover Rows & 'z'
		positional parse Rows
		positional parse Outer
		""";

	public static TheoryData<bool> Directs => [true, false];

	/// <summary>
	/// What a lookahead answers is what reading <c>Rows</c> where it stands decides, and a call of it
	/// in a sequence reads it the same way: over every input of up to six characters of <c>a;.b</c>.
	/// </summary>
	[Theory]
	[MemberData(nameof(Directs))]
	public void A_look_answers_as_reading_the_rule_itself_decides(bool direct)
	{
		var type = Compiled(Looked, direct);

		foreach (var input in Inputs("a;.b", 6))
		{
			var itself = Reads(type, "TryParseRows", input, 0) >= 0;

			foreach (var reader in new[] { false, true })
			{
				var how = $"\"{input}\" {(reader ? "through a reader" : "as a string")}";

				Assert.True(Whole(type, "TryParseAhead", input, reader) == itself, $"?=Rows on {how}: reading Rows says {itself}");
				Assert.True(Whole(type, "TryParseDirect", input, reader) == itself, $"Rows & any* on {how}: reading Rows says {itself}");
				Assert.True(Whole(type, "TryParseNot", input, reader) == !itself, $"?!Rows on {how}: reading Rows says {itself}");
			}
		}
	}

	/// <summary>
	/// Where a bad element is stepped over to, the synchronization is found as reading <c>Rows</c>
	/// finds it: the first place at or after the bad element where <c>Rows</c> reads, and past what it
	/// read. Held to a model of §8.2 over the rule's own positional reading, over every input of up to
	/// five characters of <c>xa;.bz</c>.
	/// </summary>
	[Theory]
	[MemberData(nameof(Directs))]
	public void A_synchronization_is_found_as_reading_the_rule_itself_finds_it(bool direct)
	{
		var type = Compiled(Synced, direct);

		foreach (var input in Inputs("xa;.bz", 5))
		{
			var expected = Outer(input, at => Reads(type, "TryParseRows", input, at));

			foreach (var reader in new[] { false, true })
				Assert.True(
					Whole(type, "TryParseOuter", input, reader) == expected,
					$"\"{input}\" {(reader ? "through a reader" : "as a string")}: expected {(expected ? "a match" : "a refusal")}");
		}
	}

	/// <summary>
	/// A repetition guarded by a negative lookahead and stopped by the literal it guards against,
	/// `(?!';' & 'a')*` before `';'`, which a scanner reads as one search for the literal: marked
	/// <c>recover</c>, it recovers as written there too, reached as the rule itself, through a rule
	/// that forwards to it, through a rule with a parameter and from another namespace. Over every
	/// input of up to five characters of <c>ab;</c>.
	/// </summary>
	[Theory]
	[MemberData(nameof(GuardedWays))]
	public void A_guarded_repetition_that_recovers_is_read_as_written_from_a_look(string grammar, bool direct)
	{
		var type = Compiled(grammar, direct);

		foreach (var input in Inputs("ab;", 5))
		{
			var itself = Reads(type, "TryParseR", input, 0) >= 0;

			foreach (var reader in new[] { false, true })
				Assert.True(
					Whole(type, "TryParseAhead", input, reader) == itself,
					$"?=R on \"{input}\" {(reader ? "through a reader" : "as a string")}: reading R says {itself}");
		}
	}

	/// <summary>The guarded repetition as the rule, behind a forwarding rule, a parameter and a namespace.</summary>
	public static TheoryData<string, bool> GuardedWays
	{
		get
		{
			const string ahead = "Ahead = ?=R & any*\npositional parse R\npositional parse Ahead\n";

			var data = new TheoryData<string, bool>();

			foreach (var grammar in new[]
			{
				"R = (?!';' & 'a')* recover ';' & ';'\n" + ahead,
				"Inner = (?!';' & 'a')* recover ';' & ';'\nR = Inner\n" + ahead,
				"Guarded(stop) = (?!stop & 'a')* recover stop & stop\nR = Guarded(';')\n" + ahead,
				"namespace N\n{\n\tR = (?!';' & 'a')* recover ';' & ';'\n}\nR = N.R\n" + ahead,
			})
				foreach (var direct in new[] { true, false })
					data.Add(grammar, direct);

			return data;
		}
	}

	/// <summary>
	/// A positive look that saw nothing refuses the reading where the look began, which is how far
	/// the parse got, whichever way the looked-for rule is read: a rule that recovers, one that
	/// calls itself and one with a guard are read in states rather than scanned, and the refusal
	/// was said at the start of the reading. Whole and from a position, as a string and through a
	/// reader, with the direct reader and without it.
	/// </summary>
	[Theory]
	[MemberData(nameof(RefusedLooks))]
	public void A_look_that_sees_nothing_refuses_where_it_began(string grammar, string input, int at, string outcome, long position, bool direct)
	{
		var type = Compiled(grammar, direct);

		var matches = at < 0
			? new[]
			{
				type.GetMethod("TryParseAhead", [typeof(string)])!.Invoke(null, [input])!,
				type.GetMethod("TryParseAhead", [typeof(TextReader), typeof(int?), typeof(int?)])!.Invoke(null, [new StringReader(input), 1, null])!,
			}
			: [type.GetMethod("TryParseAhead", [typeof(string), typeof(int)])!.Invoke(null, [input, at])!];

		foreach (var match in matches)
			Assert.Equal(
				(outcome, position),
				(match.GetType().GetProperty("Outcome")!.GetValue(match)!.ToString(), Convert.ToInt64(match.GetType().GetProperty("Position")!.GetValue(match))));
	}

	/// <summary>Each refused look: the grammar, the input, where the reading begins (-1 for the whole), and what it answers.</summary>
	public static TheoryData<string, string, int, string, long, bool> RefusedLooks
	{
		get
		{
			const string rows    = "Row = 'a' & ';'\nRows = Row+ recover ';' & '.'\nAhead = 'b' & ?=Rows & any*\npositional parse Ahead\n";
			const string nested  = "R = '(' & R & ')' | 'x'\nAhead = ?=R & any*\npositional parse Ahead\n";
			const string guarded = "R = 'x'+ & when @(true)\nAhead = 'y' & ?=R & any*\npositional parse Ahead\n";

			var data = new TheoryData<string, string, int, string, long, bool>();

			foreach (var direct in new[] { true, false })
			{
				// The look's body ran out where it began (`b`) or further on — the recovery stepped over
				// to the end and `'.'` was wanted there, `R` wanted its `x` or `(` after the `(` — so the
				// look is starved where it began (§7.5); only a refusal on input that was there is NoMatch.
				data.Add(rows, "b", -1, "Incomplete", 1, direct);
				data.Add(rows, "bq", -1, "Incomplete", 1, direct);
				data.Add(rows, "xb;", 1, "Incomplete", 2, direct);
				data.Add(nested, "x(", 1, "Incomplete", 1, direct);
				data.Add(guarded, "yq", -1, "NoMatch", 1, direct);
			}

			return data;
		}
	}

	// ── Helpers ─────────────────────────────────────────────────────────────────

	/// <summary>
	/// <c>Item* recover Rows &amp; 'z'</c> read whole, as §8.2 says it: at each boundary the rest of
	/// the parse is tried first; then an element; an element that fails where input remains is a bad
	/// one, stepped over past the first place from it where <c>Rows</c> reads, or to the end where
	/// there is none.
	/// </summary>
	/// <param name="rows">Where reading <c>Rows</c> from a place stops, or -1 where it refuses.</param>
	static bool Outer(string input, Func<int, int> rows)
	{
		var at = 0;

		while (true)
		{
			if (input.Substring(at) == "z")
				return true;

			if (at < input.Length && input[at] == 'x')
			{
				at++;

				continue;
			}

			if (at >= input.Length)
				return false;

			var resumed = input.Length;

			for (var from = at; from < input.Length; from++)
			{
				var end = rows(from);

				if (end >= 0)
				{
					resumed = end;

					break;
				}
			}

			at = resumed;
		}
	}

	/// <summary>Every text of up to <paramref name="length"/> characters of <paramref name="alphabet"/>, the empty one first.</summary>
	static IEnumerable<string> Inputs(string alphabet, int length)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var size = 1; size <= length; size++)
		{
			level = [.. level.SelectMany(prefix => alphabet.Select(one => prefix + one))];

			foreach (var input in level)
				yield return input;
		}
	}

	/// <summary>Where reading the rule from <paramref name="at"/> stops, or -1 where it is refused there.</summary>
	static int Reads(Type type, string method, string input, int at)
	{
		var found = type.GetMethods().Single(one =>
			one.Name == method &&
			one.GetParameters() is { Length: 3 } taken &&
			taken[1].ParameterType.IsByRef && !taken[1].IsOut);

		var parameters = new object?[] { input, at, null };

		return (bool)found.Invoke(null, parameters)! ? (int)parameters[1]! : -1;
	}

	/// <summary>Whether a whole parse reads the input, as a string or through a reader.</summary>
	static bool Whole(Type type, string method, string input, bool reader)
	{
		var match = reader
			? type.GetMethod(method, [typeof(TextReader), typeof(int?), typeof(int?)])!.Invoke(null, [new StringReader(input), 1, null])!
			: type.GetMethod(method, [typeof(string)])!.Invoke(null, [input])!;

		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!;
	}

	static Type Compiled(string grammar, bool direct)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Direct        = direct,
			BufferedInput = true,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var assembly = EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		return assembly.GetType("Grammar")!;
	}
}
