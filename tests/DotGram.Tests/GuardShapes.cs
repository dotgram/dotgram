using System;
using System.Collections.Generic;

namespace DotGram.Tests;

/// <summary>
/// The texts that put a guard, with or without its message, in front of every kind of thing that may
/// follow it, and every text one character away from them.
/// </summary>
/// <remarks>
/// A guard is the one place where the notation's own grammar reads the same stretch of text in more
/// than one way: a lone C# expression is a test and also a guard with a message, and which one it is
/// depends on what comes after it. The shapes here are the ones where a reading may part from the
/// hand-written parser's, and they include the ones a change of that rule is most likely to get wrong:
/// a message set apart from the guard by a comment or a line break, a word that only begins like
/// `on` or `fail`, and a following rule named after one of the words the guard is made of.
/// </remarks>
internal static class GuardShapes
{
	static readonly string[] Tests =
	[
		"@(x)",
		"N",
		"F(a)",
		"A is B",
		"A is not B",
		"(A is B)",
		"@(x) and A is B",
		"@(x) or @(y)",
	];

	static readonly string[] Messages =
	[
		"",
		" on fail \"m\"",
		" on /*c*/ fail \"m\"",
		" on\n\tfail \"m\"",
		" on // c\n fail \"m\"",
		" /*c*/ on fail \"m\"",
		" on fail",
		" on",
		" onfail \"m\"",
		" on failure \"m\"",
	];

	static readonly (string Open, string Close)[] Contexts =
	[
		("", ""),
		("", " & 'a'"),
		("", " ~ 'a'"),
		("", " | 'a'"),
		("", " => @(v)"),
		("", " << 1"),
		("(", ")"),
		("{", "}"),
		("", "\non = 'b'"),
		("", "\nfail = 'b'"),
		("", "\nis = 'b'"),
		("", "\nand = 'b'"),
		("", "\nor = 'b'"),
		("", "\nonfail = 'b'"),
	];

	static readonly string[] Marks = ["@", "(", "\"", " "];

	/// <summary>Every guard in every context.</summary>
	internal static IEnumerable<string> Whole()
	{
		foreach (var test in Tests)
			foreach (var message in Messages)
				foreach (var (open, close) in Contexts)
					yield return Text(open, test + message, close);
	}

	/// <summary>
	/// Every guard with one character of it taken out, put another in its place or one put in beside it,
	/// in two of the contexts.
	/// </summary>
	internal static IEnumerable<string> OneCharacterAway()
	{
		foreach (var test in Tests)
			foreach (var message in Messages)
				foreach (var (open, close) in Contexts)
				{
					if (close is not ("" or "\non = 'b'"))
						continue;

					var guard = test + message;

					for (var at = 0; at <= guard.Length; at++)
					{
						if (at < guard.Length)
							yield return Text(open, guard.Remove(at, 1), close);

						foreach (var mark in Marks)
						{
							if (at < guard.Length)
								yield return Text(open, guard.Remove(at, 1).Insert(at, mark), close);

							yield return Text(open, guard.Insert(at, mark), close);
						}
					}
				}
	}

	static string Text(string open, string guard, string close)
	{
		return "R = " + open + "'a' & when " + guard + close;
	}
}
