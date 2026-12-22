using System;
using System.Globalization;

namespace DotGram.Sql;

/// <summary>
/// The refusal of a <c>Parse</c> method of <see cref="SqlParserExtensions"/>: the text is not read, and the message says
/// where and why. The <c>TryParse</c> methods answer the same refusal as a <see cref="SqlMatch{T}"/> instead.
/// </summary>
internal sealed class SqlParseException : FormatException
{
	SqlParseException(string message, int position)
		: base(message)
	{
		Position = position;
	}

	/// <summary>
	/// How far the text could be followed before it failed: <see cref="SqlMatch{T}.Position"/> of the refusal.
	/// </summary>
	public int Position { get; }

	/// <summary>The value of a reading, or its refusal thrown; what the refusal says is built once, for the message.</summary>
	internal static T Parsed<T>(SqlMatch<T> match)
	{
		if (match.IsSuccess)
			return match.Value;

		var error = match.Error ?? "Input does not match.";
		var said  = error.EndsWith(".", StringComparison.Ordinal) ? error.Substring(0, error.Length - 1) : error;

		throw new SqlParseException(said + " at " + match.Position.ToString(CultureInfo.InvariantCulture) + ".", match.Position);
	}
}
