using System;

namespace DotGram.Finance.Fix;

/// <summary>The type of a field's value, which is the class the field is built as.</summary>
enum FixValueType : byte
{
	/// <summary>Nothing defines the tag: the field is a <see cref="FixField.Invalid"/>.</summary>
	None,
	Text,
	Character,
	Boolean,
	Integer,
	Decimal,
	Timestamp,
	Time,
	Date,
	MonthYear,
	Multiple,
	Data,
	ZonedTimestamp,
	ZonedTime,
	MultipleString,
}

static class FixFieldBuilder
{
	public static FixField Value(int tag, FixValueType type, ReadOnlySpan<char> value)
	{
		return type switch
		{
			FixValueType.Text           => new FixField.Text     (tag, (true, FixConvert.ToText(value))),
			FixValueType.Character      => new FixField.Character(tag, FixConvert.ToCharacter(value)),
			FixValueType.Boolean        => new FixField.Boolean  (tag, FixConvert.ToBoolean(value)),
			FixValueType.Integer        => new FixField.Integer  (tag, FixConvert.ToInteger(value)),
			FixValueType.Decimal        => new FixField.Decimal  (tag, FixConvert.ToDecimal(value)),
			FixValueType.Timestamp      => new FixField.Timestamp(tag, FixConvert.ToTimestamp(value)),
			FixValueType.Time           => new FixField.Time     (tag, FixConvert.ToTime(value)),
			FixValueType.ZonedTimestamp => new FixField.Timestamp(tag, FixConvert.ToZonedTimestamp(value)),
			FixValueType.ZonedTime      => new FixField.ZonedTime(tag, FixConvert.ToZonedTime(value)),
			FixValueType.Date           => new FixField.Date     (tag, FixConvert.ToDate(value)),
			FixValueType.MonthYear      => new FixField.MonthYear(tag, FixConvert.ToMonthYear(value)),
			FixValueType.Multiple       => new FixField.Multiple (tag, FixConvert.ToMultiple(value)),
			FixValueType.MultipleString => new FixField.Multiple (tag, FixConvert.ToMultipleString(value)),
			FixValueType.Data           => new FixField.Data     (tag, FixConvert.ToData(value)),
			_                           => new FixField.Invalid  (tag, value),
		};
	}

	public static FixField Value(int tag, FixValueType type, ReadOnlySpan<byte> value)
	{
		return type switch
		{
			FixValueType.Text           => new FixField.Text     (tag, (true, FixConvert.ToText(value))),
			FixValueType.Character      => new FixField.Character(tag, FixConvert.ToCharacter(value)),
			FixValueType.Boolean        => new FixField.Boolean  (tag, FixConvert.ToBoolean(value)),
			FixValueType.Integer        => new FixField.Integer  (tag, FixConvert.ToInteger(value)),
			FixValueType.Decimal        => new FixField.Decimal  (tag, FixConvert.ToDecimal(value)),
			FixValueType.Timestamp      => new FixField.Timestamp(tag, FixConvert.ToTimestamp(value)),
			FixValueType.Time           => new FixField.Time     (tag, FixConvert.ToTime(value)),
			FixValueType.ZonedTimestamp => new FixField.Timestamp(tag, FixConvert.ToZonedTimestamp(value)),
			FixValueType.ZonedTime      => new FixField.ZonedTime(tag, FixConvert.ToZonedTime(value)),
			FixValueType.Date           => new FixField.Date     (tag, FixConvert.ToDate(value)),
			FixValueType.MonthYear      => new FixField.MonthYear(tag, FixConvert.ToMonthYear(value)),
			FixValueType.Multiple       => new FixField.Multiple (tag, FixConvert.ToMultiple(value)),
			FixValueType.MultipleString => new FixField.Multiple (tag, FixConvert.ToMultipleString(value)),
			FixValueType.Data           => new FixField.Data     (tag, FixConvert.ToData(value)),
			_                           => new FixField.Invalid  (tag, value),
		};
	}
}
