using System;

namespace DotGram.Sql;

/// <summary>
/// What a reading of an <see cref="ISqlParser"/> may take of untrusted text: an immutable value, changed by making
/// another with a <c>With</c> method and handing it to a parser in its <see cref="SqlParserOptions"/>.
/// </summary>
/// <remarks>
/// A parser's limits are its own and go into each of its readings: no setting shared by the process is read, so two
/// parsers with different limits may read side by side.
/// </remarks>
public sealed class SqlParserLimits
{
	/// <summary>
	/// The limits a parser has unless it is given others: any number of extra stacks.
	/// </summary>
	public static SqlParserLimits Default { get; } = new SqlParserLimits(int.MaxValue);

	SqlParserLimits(int maxExtraStacks)
	{
		MaxExtraStacks = maxExtraStacks;
	}

	/// <summary>
	/// How many stacks one reading may take beyond the one it began on, on deep nesting; past that many it throws
	/// <see cref="InsufficientExecutionStackException"/>. Zero is none at all; <see cref="int.MaxValue"/> is no limit.
	/// </summary>
	public int MaxExtraStacks { get; }

	/// <summary>
	/// These limits with <see cref="MaxExtraStacks"/> changed.
	/// </summary>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative.</exception>
	public SqlParserLimits WithMaxExtraStacks(int value)
	{
		if (value < 0)
			throw new ArgumentOutOfRangeException(nameof(value));

		return new SqlParserLimits(value);
	}
}
