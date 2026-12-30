using System;
using System.Collections.Generic;

namespace DotGram.ModeDiff;

/// <summary>What is said of one input: the class its two modes fall in, and the counters beside it.</summary>
static class Classes
{
	public const string Same      = "same";
	public const string Words     = "words";
	public const string Position  = "position";
	public const string Kind      = "kind";
	public const string Different = "different language";
	public const string NotRead   = "not read in time";

	public const string MachineNotModel = "machine ≠ model";

	public static readonly string[] All = [Same, Words, Position, Kind, Different, NotRead];

	/// <summary>
	/// The one class of a pair of readings. An input one mode accepts and the other refuses, or both accept with other
	/// values, is read as two different languages and is never a parity target; the other classes compare two refusals,
	/// the kind first, then the position, then the words.
	/// </summary>
	public static string Of(Answer tokens, Answer characters)
	{
		if (!tokens.IsRead || !characters.IsRead)
			return NotRead;

		if (tokens.IsSuccess || characters.IsSuccess)
			return tokens == characters ? Same : Different;

		if (tokens.Outcome != characters.Outcome)
			return Kind;

		if (tokens.Position != characters.Position)
			return Position;

		return tokens.Message == characters.Message ? Same : Words;
	}

	/// <summary>Whether the model reads the input and answers otherwise than the reading over characters.</summary>
	/// <param name="model">The model's answer, or null where it cannot read the input.</param>
	public static bool Disagrees(Answer characters, Answer? model)
	{
		if (model is null || !characters.IsRead)
			return false;

		if (characters.IsSuccess || model.IsSuccess)
			return characters.IsSuccess != model.IsSuccess;

		return characters != model;
	}

	/// <summary>Whether reading over characters says nothing where reading over tokens says what was wanted.</summary>
	public static bool LosesWords(Answer tokens, Answer characters)
	{
		return Refusals(tokens, characters) && characters.IsWordless && !tokens.IsWordless;
	}

	/// <summary>Whether reading over characters refuses earlier than reading over tokens.</summary>
	public static bool MovesEarlier(Answer tokens, Answer characters)
	{
		return Refusals(tokens, characters) && characters.Position < tokens.Position;
	}

	/// <summary>Whether the model reads the input and agrees with the reading over characters.</summary>
	public static bool Agrees(Answer characters, Answer? model)
	{
		return model is not null && !Disagrees(characters, model);
	}

	static bool Refusals(Answer tokens, Answer characters)
	{
		return tokens.IsRead && characters.IsRead && !tokens.IsSuccess && !characters.IsSuccess;
	}
}
