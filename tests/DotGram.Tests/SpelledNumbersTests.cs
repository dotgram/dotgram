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
	public void Each_number_plus_one_is_written_in_base_26_the_highest_digit_first()
	{
		// -1 is '@'; 0 and 24 are 'A' and 'Y'; 25 + 1 is the digits 1 and 0, "a" then "@", and 26 + 1
		// is 1 and 1; 700 + 1 is 26 and 25, "zY", the last of two characters; 701 + 1 is 1, 1 and 0.
		Assert.Equal("\"@AYa@aAzYaa@\"", Spelled([-1, 0, 24, 25, 26, 700, 701], utf8: false));
	}

	[Fact]
	public void Only_letters_and_the_at_sign_are_written()
	{
		var numbers = Enumerable.Range(-1, 20_000).Append(int.MaxValue - 1).ToList();
		var spelled = Spelled(numbers, utf8: false);

		Assert.Equal(52, SpelledNumbers.Alphabet.Length);
		Assert.Equal(SpelledNumbers.Alphabet.Length, SpelledNumbers.Alphabet.Distinct().Count());
		Assert.All(SpelledNumbers.Alphabet, static one => Assert.True(char.IsAsciiLetter(one) || one == '@', one.ToString()));
		Assert.Equal(SpelledNumbers.Alphabet.Order(), spelled.Substring(1, spelled.Length - 2).Distinct().Order());
	}

	[Fact]
	public void A_UTF_8_literal_takes_the_suffix_and_the_same_characters()
	{
		Assert.Equal("\"@ABa@aA\"u8", Spelled([-1, 0, 1, 25, 26], utf8: true));
		Assert.Equal("\"\"u8", Spelled([], utf8: true));
	}

	[Fact]
	public void Every_number_reads_back_as_it_was_written()
	{
		var numbers = new List<int> { -1, 0, 1, 24, 25, 26, 700, 701, 702, 18_276, 18_277, 32767, 566_351, 1_048_575, int.MaxValue - 1 };

		for (var n = -1; n < 5000; n += 7)
			numbers.Add(n);

		var line = new StringBuilder();

		SpelledNumbers.Append(line, numbers, utf8: false);

		Assert.Equal(numbers, Decode(line.ToString().Substring(1, line.Length - 2)));
		Assert.All(numbers, static number => Assert.Equal(Spelled([number], utf8: false).Length - 2, SpelledNumbers.Width(number)));
	}

	static string Spelled(IEnumerable<int> numbers, bool utf8)
	{
		var line = new StringBuilder();

		SpelledNumbers.Append(line, numbers, utf8);

		return line.ToString();
	}

	/// <summary>The decoder the lexer's emitted class carries, over characters.</summary>
	static List<int> Decode(string spelled)
	{
		var decoded = new List<int>();
		var value   = 0;

		foreach (var character in spelled)
		{
			Assert.Contains(character, SpelledNumbers.Alphabet);

			value = value * SpelledNumbers.Radix + (character & 31);

			if (character < SpelledNumbers.More)
			{
				decoded.Add(value - 1);

				value = 0;
			}
		}

		return decoded;
	}
}
