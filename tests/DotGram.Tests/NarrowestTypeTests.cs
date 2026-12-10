using System;

using DotGram.Grammar.Emit;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The element type a generated table is declared with: the narrowest that holds every number in
/// it, so each boundary is pinned from both sides.
/// </summary>
public sealed class NarrowestTypeTests
{
	[Theory]
	[InlineData(0, 0, "byte")]
	[InlineData(0, 255, "byte")]
	[InlineData(0, 256, "ushort")]
	[InlineData(0, 65535, "ushort")]
	[InlineData(0, 65536, "int")]
	[InlineData(0, int.MaxValue, "int")]
	[InlineData(0, (long)int.MaxValue + 1, "uint")]
	[InlineData(0, uint.MaxValue, "uint")]
	[InlineData(0, (long)uint.MaxValue + 1, "long")]
	public void Numbers_none_of_them_negative_take_an_unsigned_type_below_four_bytes(long least, long greatest, string type)
	{
		Assert.Equal(type, NarrowestType.Of(least, greatest));
	}

	[Theory]
	[InlineData(-1, 0, "sbyte")]
	[InlineData(-1, 127, "sbyte")]
	[InlineData(-1, 128, "short")]
	[InlineData(-128, 127, "sbyte")]
	[InlineData(-129, 0, "short")]
	[InlineData(-1, 32767, "short")]
	[InlineData(-1, 32768, "int")]
	[InlineData(-32768, 0, "short")]
	[InlineData(-32769, 0, "int")]
	[InlineData(int.MinValue, int.MaxValue, "int")]
	[InlineData((long)int.MinValue - 1, 0, "long")]
	[InlineData(-1, (long)int.MaxValue + 1, "long")]
	public void Numbers_with_a_negative_one_among_them_take_a_signed_type(long least, long greatest, string type)
	{
		Assert.Equal(type, NarrowestType.Of(least, greatest));
	}

	[Theory]
	[InlineData(0, 255)]
	[InlineData(-1, 127)]
	[InlineData(-1, 32767)]
	[InlineData(0, 65535)]
	public void An_operand_of_a_hot_loop_is_never_narrower_than_int(long least, long greatest)
	{
		Assert.Equal("int", NarrowestType.Of(least, greatest, operand: true));
	}

	[Fact]
	public void An_operand_past_int_is_still_as_wide_as_its_numbers()
	{
		Assert.Equal("uint", NarrowestType.Of(0, (long)int.MaxValue + 1, operand: true));
		Assert.Equal("long", NarrowestType.Of(-1, (long)int.MaxValue + 1, operand: true));
	}

	[Fact]
	public void A_table_is_typed_by_its_least_and_greatest_number()
	{
		Assert.Equal("byte", NarrowestType.Of([]));
		Assert.Equal("byte", NarrowestType.Of([3, 255, 7]));
		Assert.Equal("ushort", NarrowestType.Of([3, 256]));
		Assert.Equal("sbyte", NarrowestType.Of([-1, 127]));
		Assert.Equal("short", NarrowestType.Of([-1, 128]));
		Assert.Equal("int", NarrowestType.Of([-1, 32768]));
		Assert.Equal("int", NarrowestType.Of([65536]));
	}

	[Fact]
	public void A_range_upside_down_is_refused()
	{
		Assert.Throws<ArgumentOutOfRangeException>(static () => NarrowestType.Of(1, 0));
	}
}
