using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace DotGram.QueryLanguage;

/// <summary>
/// What a value passed with a text may be, for the type its parameter has: a value of that type, or, for a number,
/// one C# converts to it implicitly — rounding where C#'s conversion rounds, a <c>long</c> to a <c>double</c> past
/// 2^53 — and nothing C# would only convert explicitly: no narrowing, no <c>decimal</c> to <c>double</c> or back.
/// Without a culture: a string is never a number, a number never a string, a <c>bool</c> never a number; an enum
/// and a <c>char</c> are neither, though C# converts a <c>char</c> to a number.
/// </summary>
/// <remarks>
/// Strict now is loose later without breaking anyone; the other way round breaks every caller who relied on it.
/// </remarks>
static class Coercion
{
	/// <summary>The value as <paramref name="type"/>, or the reason it is not one.</summary>
	public static bool TryConvert(object value, ScalarType type, out object result)
	{
		result = value;

		switch (type.Type)
		{
			case QueryValueType.Bool:
				return value is bool;

			case QueryValueType.Int:
				return value switch
				{
					sbyte or byte or short or ushort or int => Set(out result, System.Convert.ToInt32(value, CultureInfo.InvariantCulture)),
					_                                       => false,
				};

			case QueryValueType.Long:
				return value switch
				{
					sbyte or byte or short or ushort or int or uint or long => Set(out result, System.Convert.ToInt64(value, CultureInfo.InvariantCulture)),
					_                                                       => false,
				};

			case QueryValueType.Decimal:
				return ToDecimal(value, out var exact) && Set(out result, exact);

			case QueryValueType.Double:
				return ToDouble(value, out var real) && Set(out result, real);

			case QueryValueType.String:
				return value is string;

			case QueryValueType.Timestamp:
				if (value is DateTime)
					return true;

				return value is string text && TryTimestamp(text, out var timestamp) && Set(out result, timestamp);

			case QueryValueType.TimestampTz:
				if (value is DateTimeOffset)
					return true;

				if (value is DateTime { Kind: DateTimeKind.Utc } utc)
					return Set(out result, new DateTimeOffset(utc));

				return value is string zoned && TryTimestampTz(zoned, out var offset) && Set(out result, offset);

			case QueryValueType.Guid:
				if (value is Guid)
					return true;

				return value is string id && Guid.TryParseExact(id, "D", out var guid) && Set(out result, guid);

			default:
				// A type outside the language: a value of that type and nothing else, since nothing here knows how
				// to make one from anything else without loss or a culture. The host converts it itself.
				return type.Core.IsInstanceOfType(value);
		}
	}

	static bool Set(out object result, object value)
	{
		result = value;

		return true;
	}

	static bool ToDecimal(object value, out decimal result)
	{
		result = 0;

		switch (value)
		{
			case decimal exact:
				result = exact;
				return true;

			case sbyte or byte or short or ushort or int or uint or long:
				result = System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
				return true;

			case ulong unsigned:
				result = unsigned;
				return true;

			default:
				return false;
		}
	}

	/// <summary>Any integer, rounded past 2^53 as C# rounds it; a <c>float</c>; a finite <c>double</c>. Not a <c>decimal</c>.</summary>
	static bool ToDouble(object value, out double result)
	{
		result = 0;

		switch (value)
		{
			case double real:
				result = real;

				return !double.IsNaN(real) && !double.IsInfinity(real);

			case float single:
				result = single;

				return !float.IsNaN(single) && !float.IsInfinity(single);

			case sbyte or byte or short or ushort or int or uint or long:
				result = System.Convert.ToInt64(value, CultureInfo.InvariantCulture);
				return true;

			case ulong unsigned:
				result = unsigned;
				return true;

			default:
				return false;
		}
	}

	static readonly string[] Unzoned =
	[
		"yyyy'-'MM'-'dd",
		"yyyy'-'MM'-'dd'T'HH':'mm",
		"yyyy'-'MM'-'dd'T'HH':'mm':'ss",
		"yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'FFFFFFF",
		"yyyy'-'MM'-'dd' 'HH':'mm",
		"yyyy'-'MM'-'dd' 'HH':'mm':'ss",
		"yyyy'-'MM'-'dd' 'HH':'mm':'ss'.'FFFFFFF",
	];

	static readonly string[] Utc   = Suffixed("'Z'");
	static readonly string[] Zoned = Suffixed("zzz");

	static string[] Suffixed(string suffix)
	{
		var formats = new string[Unzoned.Length - 1];

		for (var i = 1; i < Unzoned.Length; i++)
			formats[i - 1] = Unzoned[i] + suffix;

		return formats;
	}

	/// <summary>An ISO 8601 date and time without an offset (kind unspecified) or with <c>Z</c> (UTC). One with an offset is refused: it would be read in the server's zone.</summary>
	public static bool TryTimestamp(string text, out DateTime value)
	{
		if (DateTime.TryParseExact(text, Unzoned, CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
			return true;

		return DateTime.TryParseExact(text, Utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
	}

	/// <summary>An ISO 8601 date and time with an offset or <c>Z</c>; one without is refused, having no offset to keep.</summary>
	public static bool TryTimestampTz(string text, out DateTimeOffset value)
	{
		if (DateTimeOffset.TryParseExact(text, Zoned, CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
			return true;

		return DateTimeOffset.TryParseExact(text, Utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value);
	}

	/// <summary>
	/// The items of a list value, enumerated once and no further than one item past <paramref name="max"/>, so that a
	/// long or endless sequence is refused for its length without being read to its end; null where the value is not
	/// a list (a string and a byte array are not).
	/// </summary>
	public static List<object?>? Items(object value, int max)
	{
		if (value is string or byte[] || value is not IEnumerable items)
			return null;

		var list = new List<object?>();

		foreach (var item in items)
		{
			list.Add(item);

			if (list.Count > max)
				break;
		}

		return list;
	}

	/// <summary>
	/// What a value weighs against <see cref="QueryOptions.MaxParameterBytes"/>: a string as UTF-16, a value of the
	/// language's types as its size in memory, a byte array by its length and a char array as UTF-16, any other array
	/// as 16 bytes an item, and any other value of a type outside the language as 16 bytes.
	/// </summary>
	public static long Bytes(object? value)
	{
		return value switch
		{
			null                                   => 0,
			string text                            => 2L * text.Length,
			byte[] bytes                           => bytes.LongLength,
			char[] chars                           => 2L * chars.LongLength,
			Array array                            => 16L * array.LongLength,
			bool                                   => 1,
			int                                    => 4,
			long or double or DateTime             => 8,
			decimal or Guid or DateTimeOffset      => 16,
			_                                      => 16,
		};
	}
}
