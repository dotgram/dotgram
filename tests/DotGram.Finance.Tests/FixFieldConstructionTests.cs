using System;
using System.Text;

using DotGram.Finance.Fix;
using DotGram.Finance.Fix.Fix50;

using Xunit;

namespace DotGram.Finance.Tests;

/// <summary>
/// A typed field a program builds from its value, against the same field read from the wire: the value
/// <see cref="FixConvert"/> reads from the text, put into the field's public constructor, is the field the
/// reader makes of that text — valid, of the same class and tag, with the same value — for every kind of
/// typed field, from characters and from octets.
/// </summary>
public sealed class FixFieldConstructionTests
{
	[Theory]
	[InlineData(FixTag.Side,              "1")]
	[InlineData(FixTag.PossDupFlag,       "Y")]
	[InlineData(FixTag.MsgSeqNum,         "100")]
	[InlineData(FixTag.Price,             "100.250")]
	[InlineData(FixTag.SendingTime,       "20261224-10:15:00.000")]
	[InlineData(FixTag.MDEntryTime,       "10:15:30.125")]
	[InlineData(FixTag.MaturityTime,      "13:09+05:30")]
	[InlineData(FixTag.TradeDate,         "20261224")]
	[InlineData(FixTag.MaturityMonthYear, "202612w2")]
	[InlineData(FixTag.ExecInst,          "1 2 G")]
	[InlineData(FixTag.TZTransactTime,    "20261224-10:15:00+01:00")]
	public void A_field_built_from_what_FixConvert_reads_is_the_field_read(int tag, string text)
	{
		var read  = FixParser.ParseFields(tag.ToString(System.Globalization.CultureInfo.InvariantCulture) + "=" + text + "|", Fix50Context.Log);
		var field = Assert.Single(read);

		Assert.True(field.IsValid, text);

		var built = Built(field, text.AsSpan());
		var bytes = Built(field, Encoding.Latin1.GetBytes(text).AsSpan());

		foreach (var one in new[] { built, bytes })
		{
			Assert.IsType(field.GetType(), one);
			Assert.Equal(tag, one.Tag);
			Assert.True(one.IsValid);
			Assert.Equal(Value(field), Value(one));
		}
	}

	/// <summary>A field built from its value is valid and holds that value, whatever a reading would say of it.</summary>
	[Fact]
	public void A_built_field_is_valid_and_holds_its_value()
	{
		var price = new FixField.Decimal(FixTag.Price, 0.5m);
		var data  = new FixField.Data(FixTag.RawData, new byte[] { 1, 0, 2 });

		Assert.True(price.IsValid);
		Assert.Equal(0.5m, price.Value);
		Assert.True(price.TryGetValue(out var held) && held == 0.5m);
		Assert.Equal(new byte[] { 1, 0, 2 }, data.Value.ToArray());
		Assert.Equal((new TimeOnly(13, 9), new TimeSpan(5, 30, 0)), new FixField.ZonedTime(FixTag.MaturityTime, (new TimeOnly(13, 9), new TimeSpan(5, 30, 0))).Value);
	}

	/// <summary>
	/// The field a program builds of the class the reader made, from the value <see cref="FixConvert"/> reads
	/// from <paramref name="raw"/> through its public <c>out</c> form.
	/// </summary>
	static FixField Built(FixField read, ReadOnlySpan<char> raw)
	{
		return read switch
		{
			FixField.Character => FixConvert.ToCharacter(raw, out var value) ? new FixField.Character(read.Tag, value) : Failed(raw),
			FixField.Boolean   => FixConvert.ToBoolean(raw, out var value)   ? new FixField.Boolean(read.Tag, value)   : Failed(raw),
			FixField.Integer   => FixConvert.ToInteger(raw, out var value)   ? new FixField.Integer(read.Tag, value)   : Failed(raw),
			FixField.Decimal   => FixConvert.ToDecimal(raw, out var value)   ? new FixField.Decimal(read.Tag, value)   : Failed(raw),
			FixField.Time      => FixConvert.ToTime(raw, out var value)      ? new FixField.Time(read.Tag, value)      : Failed(raw),
			FixField.ZonedTime => FixConvert.ToZonedTime(raw, out var value) ? new FixField.ZonedTime(read.Tag, value) : Failed(raw),
			FixField.Date      => FixConvert.ToDate(raw, out var value)      ? new FixField.Date(read.Tag, value)      : Failed(raw),
			FixField.MonthYear => FixConvert.ToMonthYear(raw, out var value) ? new FixField.MonthYear(read.Tag, value) : Failed(raw),
			FixField.Multiple  => FixConvert.ToMultiple(raw, out var value)  ? new FixField.Multiple(read.Tag, value)  : Failed(raw),
			FixField.Data      => FixConvert.ToData(raw, out var value)      ? new FixField.Data(read.Tag, value)      : Failed(raw),
			FixField.Timestamp when FixConvert.ToTimestamp(raw, out var value)      => new FixField.Timestamp(read.Tag, value),
			FixField.Timestamp when FixConvert.ToZonedTimestamp(raw, out var value) => new FixField.Timestamp(read.Tag, value),
			_                  => throw new InvalidOperationException("No kind of typed field is " + read.GetType().Name + "."),
		};
	}

	/// <inheritdoc cref="Built(FixField, ReadOnlySpan{char})"/>
	static FixField Built(FixField read, ReadOnlySpan<byte> raw)
	{
		return read switch
		{
			FixField.Character => FixConvert.ToCharacter(raw, out var value) ? new FixField.Character(read.Tag, value) : Failed(raw),
			FixField.Boolean   => FixConvert.ToBoolean(raw, out var value)   ? new FixField.Boolean(read.Tag, value)   : Failed(raw),
			FixField.Integer   => FixConvert.ToInteger(raw, out var value)   ? new FixField.Integer(read.Tag, value)   : Failed(raw),
			FixField.Decimal   => FixConvert.ToDecimal(raw, out var value)   ? new FixField.Decimal(read.Tag, value)   : Failed(raw),
			FixField.Time      => FixConvert.ToTime(raw, out var value)      ? new FixField.Time(read.Tag, value)      : Failed(raw),
			FixField.ZonedTime => FixConvert.ToZonedTime(raw, out var value) ? new FixField.ZonedTime(read.Tag, value) : Failed(raw),
			FixField.Date      => FixConvert.ToDate(raw, out var value)      ? new FixField.Date(read.Tag, value)      : Failed(raw),
			FixField.MonthYear => FixConvert.ToMonthYear(raw, out var value) ? new FixField.MonthYear(read.Tag, value) : Failed(raw),
			FixField.Multiple  => FixConvert.ToMultiple(raw, out var value)  ? new FixField.Multiple(read.Tag, value)  : Failed(raw),
			FixField.Data      => FixConvert.ToData(raw, out var value)      ? new FixField.Data(read.Tag, value)      : Failed(raw),
			FixField.Timestamp when FixConvert.ToTimestamp(raw, out var value)      => new FixField.Timestamp(read.Tag, value),
			FixField.Timestamp when FixConvert.ToZonedTimestamp(raw, out var value) => new FixField.Timestamp(read.Tag, value),
			_                  => throw new InvalidOperationException("No kind of typed field is " + read.GetType().Name + "."),
		};
	}

	static FixField Failed(ReadOnlySpan<char> raw)
	{
		throw new InvalidOperationException("FixConvert refused '" + raw.ToString() + "', which the reader read as valid.");
	}

	static FixField Failed(ReadOnlySpan<byte> raw)
	{
		throw new InvalidOperationException("FixConvert refused '" + Encoding.Latin1.GetString(raw) + "', which the reader read as valid.");
	}

	/// <summary>The value a typed field holds, as an object to compare: octets and lists by their items.</summary>
	static object? Value(FixField field)
	{
		return field switch
		{
			FixField.Data     data     => Convert.ToBase64String(data.Value.ToArray()),
			FixField.Multiple multiple => string.Join(" ", multiple.Value),
			_                          => field.GetType().GetProperty("Value")!.GetValue(field),
		};
	}
}
