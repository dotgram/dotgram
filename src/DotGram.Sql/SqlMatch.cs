using System;
using System.Globalization;

namespace DotGram.Sql;

/// <summary>
/// What kind of answer a reading of an <see cref="ISqlParser"/> gave.
/// </summary>
public enum SqlOutcome
{
	/// <summary>The text was there and did not fit.</summary>
	NoMatch = 0,

	/// <summary>The text was read, and <see cref="SqlMatch{T}.Value"/> holds what it built.</summary>
	Success,

	/// <summary>The text ran out where more was needed.</summary>
	Incomplete,
}

/// <summary>
/// What a reading of an <see cref="ISqlParser"/> answers with: the value, or where and why there is none.
/// </summary>
/// <typeparam name="T">What the entry builds.</typeparam>
/// <remarks>
/// A refusal says why only when asked: <see cref="Error"/> is built from what the reading held where it stopped, anew
/// on every read of it and never before the first, so a caller that only asks whether the text was read pays for no
/// text.
/// </remarks>
public readonly struct SqlMatch<T>
{
	/// <summary>What the reading held where it stopped: an object whose text is the refusal's, made only when asked.</summary>
	readonly object? _refusal;

	/// <summary>Where the reading stopped looking, or -1 where the reading does not say.</summary>
	readonly int _readingEnd;

	SqlMatch(SqlOutcome outcome, T value, int position, int length, object? refusal, int readingEnd)
	{
		Outcome     = outcome;
		Value       = value;
		Position    = position;
		Length      = length;
		_refusal    = refusal;
		_readingEnd = readingEnd;
	}

	/// <summary>
	/// Which kind of answer this is: the value, text that did not fit, or text that ran out.
	/// </summary>
	public SqlOutcome Outcome { get; }

	/// <summary>
	/// Whether there is a value.
	/// </summary>
	public bool IsSuccess => Outcome == SqlOutcome.Success;

	/// <summary>
	/// What was read; the type's default unless <see cref="IsSuccess"/>.
	/// </summary>
	public T Value { get; }

	/// <summary>
	/// Why nothing was read, or null where something was.
	/// </summary>
	/// <remarks>
	/// Not built where the reading stopped: built from what the reading held each time this is read, so every read
	/// builds the text anew; a caller that reads it more than once keeps the first.
	/// </remarks>
	public string? Error => IsSuccess ? null : _refusal?.ToString();

	/// <summary>
	/// Where the value begins in the text, or, for a refusal, how far the text could be followed before it failed.
	/// </summary>
	public int Position { get; }

	/// <summary>
	/// How much of the text the value was read from; zero for a refusal.
	/// </summary>
	public int Length { get; }

	/// <summary>
	/// Where the reading stopped looking, where the reading says so; null where it does not.
	/// </summary>
	/// <remarks>
	/// What lies between the end of the value and this is the reading's own trailing text: spacing and comments, and
	/// nothing else. Known for T-SQL; not reckoned from <see cref="Position"/> and <see cref="Length"/> elsewhere, since
	/// that would claim trailing text the reading never looked at.
	/// </remarks>
	internal int? ReadingEnd => _readingEnd < 0 ? null : _readingEnd;

	/// <summary>
	/// The outcome, where it was said as <c>at</c> and the <see cref="Position"/>, then the value or why there is none:
	/// <c>Success at 0: …</c>, <c>NoMatch at 7: Expected …</c>.
	/// </summary>
	/// <remarks>
	/// The whole of it is written without regard to the culture: the position as an offset into the text, and a value
	/// that formats itself, as the invariant culture formats it. A value's own <c>ToString</c> is called as it is, and
	/// what it throws is thrown here. A refusal's <see cref="Error"/> is built here, as it is wherever it is asked for.
	/// </remarks>
	public override string ToString()
	{
		var said = Outcome.ToString() + " at " + Position.ToString(CultureInfo.InvariantCulture);

		if (IsSuccess)
		{
			object? value = Value;

			return said + ": " + (
				value == null ? "null" :
				value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) :
				value.ToString());
		}

		var error = Error;

		return error == null ? said : said + ": " + error;
	}

	/// <summary>A value read, from <paramref name="position"/> for <paramref name="length"/>; <paramref name="readingEnd"/> is where the reading stopped looking, or -1 where it does not say.</summary>
	internal static SqlMatch<T> Matched(T value, int position, int length, int readingEnd)
	{
		return new SqlMatch<T>(SqlOutcome.Success, value, position, length, null, readingEnd);
	}

	/// <summary>A refusal, which says why when asked by its <paramref name="refusal"/>'s text.</summary>
	internal static SqlMatch<T> Refused(SqlOutcome outcome, int position, object? refusal)
	{
		return new SqlMatch<T>(outcome, default!, position, 0, refusal, -1);
	}

	/// <summary>The same refusal at another position: a reading of a part of the text answered for the whole.</summary>
	internal SqlMatch<TOther> Moved<TOther>(int position)
	{
		return SqlMatch<TOther>.Refused(Outcome, position, _refusal);
	}
}
