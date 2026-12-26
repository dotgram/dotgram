using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Grammar.Emit;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Numbers written as the characters of a string literal: the spelling is what a lexer's table
/// is decoded from, so it is pinned here, and it reads back to the numbers it was made from.
/// </summary>
public sealed class SpelledNumbersTests
{
	[Fact]
	public void Each_number_plus_one_is_written_in_letters_the_highest_digit_first()
	{
		// -1 is 'A'; 0 and 1 are 'B' and 'C'; 24 + 1 is 'Z'; 25 + 1 is the digits 1 and 0, "b" then "A";
		// 675 + 1 is 1, 0 and 0.
		Assert.Equal("\"ABCZbAbBzZbaA\"", Spelled([-1, 0, 1, 24, 25, 26, 674, 675], utf8: false));
	}

	[Fact]
	public void Nothing_but_letters_is_written()
	{
		// No punctuation, no space and no escape, whatever the numbers: the size estimates read the emitted
		// text, and an escape is six characters for one.
		var numbers = Enumerable.Range(-1, 20_000).Concat([32767, 32768, 1_048_575, int.MaxValue - 1]).ToList();
		var plain   = Spelled(numbers, utf8: false);
		var runs    = Runs(numbers.Concat(Enumerable.Repeat(7, 300)).ToList(), utf8: false);

		Assert.All(plain.Trim('"'), static one => Assert.True(one is >= 'A' and <= 'Z' or >= 'a' and <= 'z', $"'{one}'"));
		Assert.All(runs.Trim('"'), static one => Assert.True(one is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9', $"'{one}'"));
	}

	[Fact]
	public void A_UTF_8_literal_takes_the_suffix_and_the_same_characters()
	{
		Assert.Equal("\"ABCbA\"u8", Spelled([-1, 0, 1, 25], utf8: true));
		Assert.Equal("\"\"u8", Spelled([], utf8: true));
		Assert.Equal("\"4AB\"u8", Runs([-1, -1, -1, -1, 0], utf8: true));
		Assert.Equal("\"\"u8", Runs([], utf8: true));
	}

	[Fact]
	public void A_run_is_written_once_behind_its_length_where_that_is_shorter()
	{
		// Two of a one-letter number are as short as they stand, and stand; three go behind their count, and so
		// do two of a two-letter number. A run of twelve takes two digits.
		Assert.Equal("\"AA3B2bA12A\"", Runs([-1, -1, 0, 0, 0, 25, 25, .. Enumerable.Repeat(-1, 12)], utf8: false));
	}

	[Fact]
	public void The_width_is_the_letters_a_number_is_written_in()
	{
		foreach (var number in new[] { -1, 0, 24, 25, 674, 675, 17_574, 17_575, 456_974, 456_975, int.MaxValue - 1 })
			Assert.Equal(Spelled([number], utf8: false).Length - 2, SpelledNumbers.Width(number));
	}

	[Fact]
	public void Every_number_reads_back_as_it_was_written()
	{
		var numbers = new List<int> { -1, 0, 1, 24, 25, 26, 674, 675, 676, 17_574, 17_575, 32767, 32768, 566_351, 1_048_575, int.MaxValue - 1 };

		for (var n = -1; n < 5000; n += 7)
			numbers.Add(n);

		Assert.Equal(numbers, Decode(Spelled(numbers, utf8: false).Trim('"')));
	}

	[Fact]
	public void Runs_read_back_as_the_numbers_they_were_made_from()
	{
		var random  = new Random(20261209);
		var numbers = new List<int>();

		// A lexer's table in small: long runs of nothing, runs of one state, single cells between them.
		for (var row = 0; row < 400; row++)
		{
			numbers.AddRange(Enumerable.Repeat(-1, random.Next(0, 40)));
			numbers.AddRange(Enumerable.Repeat(random.Next(0, 9000), random.Next(1, 30)));
			numbers.Add(random.Next(0, 40_000));
			numbers.AddRange(Enumerable.Repeat(random.Next(0, 30), random.Next(1, 4)));
		}

		var spelled = Runs(numbers, utf8: false).Trim('"');

		Assert.Equal(numbers, Decode(spelled));
		Assert.True(spelled.Length < Spelled(numbers, utf8: false).Length / 3, "runs are worth writing");
	}

	static string Spelled(IEnumerable<int> numbers, bool utf8)
	{
		var line = new StringBuilder();

		SpelledNumbers.Append(line, numbers, utf8);

		return line.ToString();
	}

	static string Runs(IReadOnlyList<int> numbers, bool utf8)
	{
		var line = new StringBuilder();

		SpelledNumbers.AppendRuns(line, numbers, utf8);

		return line.ToString();
	}

	/// <summary>The decoder the lexer's emitted class carries, over characters.</summary>
	static List<int> Decode(string spelled)
	{
		var decoded = new List<int>();
		var value   = 0;
		var times   = 0;

		foreach (var one in spelled)
		{
			if (one < SpelledNumbers.Letter)
			{
				times = times * 10 + one - '0';

				continue;
			}

			value = value * SpelledNumbers.Radix + (one & 31) - 1;

			if (one < SpelledNumbers.More)
			{
				decoded.Add(value - 1);

				for (; times > 1; times--)
					decoded.Add(value - 1);

				value = 0;
				times = 0;
			}
		}

		return decoded;
	}
}
