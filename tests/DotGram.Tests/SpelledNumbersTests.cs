using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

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
	public void Each_number_plus_one_is_written_in_groups_of_five_bits_the_highest_first()
	{
		// -1 is '@'; 0 and 1 are 'A' and 'B'; 31 + 1 is the groups 1 and 0, "a" then "@"; 32 + 1 is 1 and 1.
		Assert.Equal("\"@ABa@aA\"", Spelled([-1, 0, 1, 31, 32], utf8: false));
	}

	[Fact]
	public void The_bytes_that_are_punctuation_are_written_as_digits()
	{
		// 26 + 1 ends in the byte 0x5B, which is '[', and 30 + 1 in 0x5F, '_'; 31 + 1 starts with
		// 0x61, 'a', and 991 + 1 with 0x7F, DEL. '[' and DEL are digits, '_' and 'a' themselves.
		Assert.Equal("\"0_a@9@\"", Spelled([26, 30, 31, 991], utf8: false));
	}

	[Fact]
	public void Every_byte_is_written_as_a_letter_a_digit_an_at_sign_or_an_underscore()
	{
		// Every last group and every group before it: 0 to 31 alone, and 1 to 31 ahead of another.
		var numbers = Enumerable.Range(-1, 32).Concat(Enumerable.Range(1, 31).Select(static group => group * 32 + 30)).ToList();
		var spelled = Spelled(numbers, utf8: false);

		Assert.Equal(SpelledNumbers.Alphabet.Length, SpelledNumbers.Alphabet.Distinct().Count());
		Assert.Equal(64, SpelledNumbers.Alphabet.Length);
		Assert.All(SpelledNumbers.Alphabet, static one => Assert.True(char.IsAsciiLetterOrDigit(one) || one is '@' or '_', one.ToString()));
		Assert.All(spelled.Substring(1, spelled.Length - 2), static one => Assert.Contains(one, SpelledNumbers.Alphabet));
		Assert.Equal(SpelledNumbers.Lowest, SpelledNumbers.Alphabet.Min());
		Assert.Equal(SpelledNumbers.Highest, SpelledNumbers.Alphabet.Max());

		for (var at = 0; at < 64; at++)
			Assert.Equal(0x40 + at, SpelledNumbers.Byte(SpelledNumbers.Alphabet[at]));
	}

	[Fact]
	public void The_table_a_decoder_reads_holds_the_byte_of_each_character()
	{
		var table = new StringBuilder();

		SpelledNumbers.AppendTable(table);

		var bytes = Unescape(table.ToString().Substring(0, table.Length - 2));

		Assert.Equal(SpelledNumbers.Highest - SpelledNumbers.Lowest + 1, bytes.Length);

		foreach (var one in SpelledNumbers.Alphabet)
			Assert.Equal(SpelledNumbers.Byte(one), bytes[one - SpelledNumbers.Lowest]);

		// Only the ten bytes the digits stand for are escapes.
		Assert.Equal(10, Regex.Matches(table.ToString(), @"\\u[0-9A-F]{4}").Count);
	}

	[Fact]
	public void The_alphabet_a_decoder_searches_is_the_same_characters_in_either_form()
	{
		var utf8  = new StringBuilder();
		var array = new StringBuilder();

		SpelledNumbers.AppendAlphabet(utf8, utf8: true);
		SpelledNumbers.AppendAlphabet(array, utf8: false);

		var values = array.ToString().Substring("new byte[] { ".Length, array.Length - "new byte[] { ".Length - " }".Length).Split(", ").Select(int.Parse);

		Assert.Equal("\"" + SpelledNumbers.Alphabet + "\"u8", utf8.ToString());
		Assert.Equal(SpelledNumbers.Alphabet.Select(static one => (int)one), values);
	}

	[Fact]
	public void A_UTF_8_literal_takes_the_suffix_and_the_same_characters()
	{
		Assert.Equal("\"@ABa@aA\"u8", Spelled([-1, 0, 1, 31, 32], utf8: true));
		Assert.Equal("\"\"u8", Spelled([], utf8: true));
	}

	[Fact]
	public void Every_number_reads_back_as_it_was_written()
	{
		var numbers = new List<int> { -1, 0, 1, 31, 32, 1023, 1024, 32767, 32768, 566_351, 1_048_575, int.MaxValue - 1 };

		for (var n = -1; n < 5000; n += 7)
			numbers.Add(n);

		var line = new StringBuilder();

		SpelledNumbers.Append(line, numbers, utf8: false);

		Assert.Equal(numbers, Decode(Unescape(line.ToString())));
	}

	static string Spelled(IEnumerable<int> numbers, bool utf8)
	{
		var line = new StringBuilder();

		SpelledNumbers.Append(line, numbers, utf8);

		return line.ToString();
	}

	/// <summary>The characters a literal holds, its escapes read.</summary>
	static string Unescape(string literal)
	{
		var text = new StringBuilder();

		for (var at = 1; at < literal.Length - 1; at++)
		{
			if (literal[at] == '\\')
			{
				text.Append((char)Convert.ToInt32(literal.Substring(at + 2, 4), 16));

				at += 5;
			}
			else
			{
				text.Append(literal[at]);
			}
		}

		return text.ToString();
	}

	/// <summary>The decoder the lexer's emitted class carries, over characters.</summary>
	static List<int> Decode(string spelled)
	{
		var decoded = new List<int>();
		var value   = 0;

		foreach (var character in spelled)
		{
			var one = SpelledNumbers.Byte(character);

			Assert.True(one >= 0, $"'{character}' is not a character of the alphabet.");

			value = value << SpelledNumbers.Bits | one & ((1 << SpelledNumbers.Bits) - 1);

			if (one < SpelledNumbers.More)
			{
				decoded.Add(value - 1);

				value = 0;
			}
		}

		return decoded;
	}
}
