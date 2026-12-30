using System;

namespace DotGram.ModeDiff;

/// <summary>What one reading of one input answered.</summary>
/// <param name="Outcome"><c>Success</c>, <c>NoMatch</c> or <c>Starved</c>; <c>Threw</c> where the reading threw.</param>
/// <param name="Position">Where the refusal is said; 0 for a success.</param>
/// <param name="Message">
/// The message of a refusal; the value read, written out, for a success; the exception with its stack for a throw.
/// </param>
sealed record Answer(string Outcome, long Position, string Message)
{
	/// <summary>A reading not made: the input is in excluded.txt.</summary>
	public static readonly Answer Excluded = new("Excluded", 0, "");

	/// <summary>A reading whose process died, by a stack overflow or for lack of memory.</summary>
	public static readonly Answer Died = new("Died", 0, "");

	public bool IsRead
	{
		get { return Outcome is "Success" or "NoMatch" or "Starved"; }
	}

	public bool IsSuccess
	{
		get { return Outcome == "Success"; }
	}

	/// <summary>A message that names nothing that was wanted.</summary>
	public bool IsWordless
	{
		get
		{
			return Message == "Expected more input." || Message.StartsWith("Input does not match ", StringComparison.Ordinal);
		}
	}
}
