using System;
using System.Text;

namespace DotGram.Tests;

/// <summary>The grammars <see cref="ReferenceDifferentialTests"/> writes, which the refusal-parity sweep reads as well.</summary>
public sealed partial class ReferenceDifferentialTests
{
	/// <summary>
	/// A small grammar inside the interpreter's fence: rules call only later rules, so
	/// nothing recurses; nothing guards, nothing is external, nothing constructs.
	/// </summary>
	internal static string Generate(Random random)
	{
		var rules = random.Next(1, 4);
		var text  = new StringBuilder();

		// Most grammars are spaced, because the seam machinery is where the newest
		// proofs live — the standing exits, the peel, the pair — and a third of those
		// wear atomic braces with a comment form, which is what routes their seams
		// through the scanner compilation.
		switch (random.Next(4))
		{
			case 0:
				text.AppendLine("trivia = [' ']*");

				break;

			case 1:
				text.AppendLine("trivia = { (' ' | \"//\" & [^ 'c' | ' ']*)* }");

				break;
		}

		for (var i = 0; i < rules; i++)
		{
			text.Append(i == 0 ? "Start = " : $"R{i} = ");
			text.AppendLine(Body(random, depth: 0, callableFrom: i + 1, ruleCount: rules));
		}

		text.AppendLine("parse Start");

		return text.ToString();
	}

	static string Body(Random random, int depth, int callableFrom, int ruleCount)
	{
		// Leaves only, once deep enough.
		var pick = depth >= 3 ? random.Next(3) : random.Next(10);

		switch (pick)
		{
			case 0:
				return random.Next(3) switch
				{
					0 => $"'{Letter(random)}'",
					1 => $"\"{Letter(random)}{Letter(random)}\"",
					_ => $"\"{Letter(random)}\"i",
				};

			case 1:
				return random.Next(3) switch
				{
					0 => "['a'..'b']",
					1 => "[^ 'a' | 'c']",
					_ => "['b'..'c' | 'x']",
				};

			case 2:
				// A call, where there is a later rule to call; a leaf otherwise.
				return callableFrom < ruleCount
					? $"R{random.Next(callableFrom, ruleCount)}"
					: $"'{Letter(random)}'";

			case 3:
			case 4:
			{
				var parts = new string[random.Next(2, 4)];

				for (var i = 0; i < parts.Length; i++)
					parts[i] = Body(random, depth + 1, callableFrom, ruleCount);

				return "(" + string.Join(" & ", parts) + ")";
			}

			case 5:
			case 6:
			{
				var alternatives = new string[random.Next(2, 4)];

				for (var i = 0; i < alternatives.Length; i++)
					alternatives[i] = Body(random, depth + 1, callableFrom, ruleCount);

				return "(" + string.Join(" | ", alternatives) + ")";
			}

			case 7:
			{
				var quantifier = random.Next(5) switch
				{
					0 => "?",
					1 => "*",
					2 => "+",
					3 => "{2}",
					_ => "{1,3}",
				};

				return Body(random, depth + 1, callableFrom, ruleCount) + quantifier;
			}

			case 8:
				return "{ " + Body(random, depth + 1, callableFrom, ruleCount) + " }";

			default:
				return (random.Next(2) == 0 ? "?= " : "?! ") +
					Body(random, depth + 1, callableFrom, ruleCount);
		}
	}

	static char Letter(Random random)
	{
		return (char)('a' + random.Next(3));
	}
}
