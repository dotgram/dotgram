using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A refusal names at most so many of the things that would have fit, and then how many more there
/// were; what the match keeps of them stays whole.
/// </summary>
/// <remarks>
/// Where every keyword of a language could have stood, the list is the whole vocabulary — T-SQL's
/// was nineteen thousand characters — and says less than its beginning and its count do. The
/// bound sits above every list an ordinary refusal of the repository names, so that none of
/// those changes.
/// </remarks>
public sealed class RefusalTextTests
{
	/// <summary>How many things a refusal names before it counts the rest (the generator's RefusalText.ListedExpectations).</summary>
	const int Listed = 100;

	static string Word(int at)
	{
		return "w" + at.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>A publication whose body is a choice of <paramref name="count"/> words, each a literal of its own.</summary>
	static string Words(int count)
	{
		return "Start = " + string.Join(" | ", Enumerable.Range(0, count).Select(static at => "\"" + Word(at) + "\"")) + "\nparse Start\n";
	}

	static string Named(int from, int count)
	{
		return string.Join(", ", Enumerable.Range(from, count).Select(static at => "\"" + Word(at) + "\""));
	}

	static object Refused(Type grammar, string input)
	{
		var match = grammar.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;

		Assert.False((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);

		return match;
	}

	static string Error(object match)
	{
		return (string)match.GetType().GetProperty("Error")!.GetValue(match)!;
	}

	/// <summary>Every thing the match keeps as wanted, each once: its own set and the sets that tied with it.</summary>
	static HashSet<string> Kept(object match)
	{
		var type     = match.GetType();
		var expected = (string[]?)type.GetField("_expected", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match);
		var tied     = (string[][]?)type.GetField("_tied", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match);

		return [.. (expected ?? []).Concat((tied ?? []).SelectMany(static one => one))];
	}

	[Fact]
	public void A_list_as_long_as_the_bound_is_named_whole()
	{
		foreach (var (name, direct, carrier) in TieShapes.Renderings)
		{
			var match = Refused(TieShapes.Grammar(Words(Listed), direct, carrier), "x");

			Assert.Equal($"Expected {Named(0, Listed - 1)} or \"{Word(Listed - 1)}\".", Error(match));
		}
	}

	[Fact]
	public void A_longer_list_names_the_first_and_counts_the_rest()
	{
		foreach (var (name, direct, carrier) in TieShapes.Renderings)
		{
			var match = Refused(TieShapes.Grammar(Words(Listed + 7), direct, carrier), "x");

			Assert.Equal($"Expected {Named(0, Listed)}, \u2026 and 7 more.", Error(match));
		}
	}

	/// <summary>Only the text is bounded: the match still holds every word, and its position.</summary>
	[Fact]
	public void The_match_keeps_every_thing_wanted()
	{
		foreach (var (name, direct, carrier) in TieShapes.Renderings)
		{
			var match = Refused(TieShapes.Grammar(Words(Listed + 7), direct, carrier), "x");

			Assert.True(Kept(match).SetEquals(Enumerable.Range(0, Listed + 7).Select(static at => "\"" + Word(at) + "\"")), name);
			Assert.Equal(0L, Convert.ToInt64(match.GetType().GetProperty("Position")!.GetValue(match)));
		}
	}

	/// <summary>
	/// What a recovering repetition hands the host for an element it stepped over is worded by the same
	/// rule, and so is bounded the same way.
	/// </summary>
	[Fact]
	public void What_a_recovery_hands_over_is_bounded_alike()
	{
		var grammar =
			"Row : @string = 'r' & (" + string.Join(" | ", Enumerable.Range(0, Listed + 3).Select(static at => "\"" + Word(at) + "\"")) + ") & ';' => @(\"r\")\n" +
			"Start : @string[] = Row* recover ';' => @(parserMessage)\nparse Start\n";

		foreach (var (name, direct, carrier) in TieShapes.Renderings)
		{
			var said = TieShapes.Ask(TieShapes.Grammar(grammar, direct, carrier), "TryParseStart", "rx;").Said;

			Assert.Equal($"[Expected {Named(0, Listed)}, \u2026 and 3 more at 1:2.]", said);
		}
	}

	/// <summary>Guards that said no, where nothing else was wanted, are named the same way: the first of them, and how many more.</summary>
	[Fact]
	public void Guards_that_said_no_are_bounded_alike()
	{
		var grammar = "Start = " + string.Join(" | ", Enumerable.Range(0, Listed + 2).Select(static at => $"when @(No({at})) & 'a'")) + "\nparse Start\n";
		var named   = string.Join(" or ", Enumerable.Range(0, Listed).Select(static at => $"when @(No({at}))"));

		foreach (var (name, direct, carrier) in TieShapes.Renderings)
		{
			var match = Refused(TieShapes.Grammar(grammar, direct, carrier, members: "static bool No(int at) { return at < 0; }"), "a");

			Assert.Equal($"{named}, \u2026 and 2 more said no.", Error(match));
		}
	}
}
