using System;
using System.Text;

namespace DotGram.Ir.Prototype;

/// <summary>
/// The words a refusal is said in, as the generated C# parser's <c>Match&lt;T&gt;.Error</c> says them
/// over the sets it kept: the reference the message rendering of every other target is held to.
/// </summary>
/// <remarks>
/// A set is the items it holds, in the generated parser's spelling: a rule's own words marked with
/// U+0000, a guard with U+0002 (its own words after a second U+0000), and a list cut at the cap ending
/// with a set that holds U+0001 alone.
/// </remarks>
static class Messages
{
	public const string Cut = "\u0001";

	/// <summary>The message of a refusal: over the sets in the order they were said, or <paramref name="otherwise"/> where they say nothing.</summary>
	public static string Of(IEnumerable<IReadOnlyList<string>> sets, string otherwise)
	{
		var expected = Unguarded([.. sets.SelectMany(static set => set)]);

		if (expected.Count == 0)
			return otherwise;

		// A rule's own words are the whole answer.
		foreach (var item in expected)
			if (item.Length > 0 && item[0] == '\u0000')
				return item[1..];

		var cut   = expected.Contains(Cut);
		var named = expected.Where(static item => item != Cut).Distinct(StringComparer.Ordinal).ToList();

		if (named.Count == 0)
			return "Expected many alternatives, among others.";

		var among = cut ? ", among others." : ".";

		return named.Count == 1
			? "Expected " + named[0] + among
			: "Expected " + string.Join(", ", named.Take(named.Count - 1)) + " or " + named[^1] + among;
	}

	/// <summary>
	/// What is wanted without the guards that said no, where anything else is; where only guards are, the
	/// words of the first that has its own, or that they said no.
	/// </summary>
	static List<string> Unguarded(List<string> expected)
	{
		var guards = expected.Count(static item => item.Length > 0 && item[0] == '\u0002');
		var others = expected.Count(static item => !(item.Length > 0 && item[0] == '\u0002') && item != Cut);

		if (guards == 0)
			return expected;

		if (others > 0)
			return [.. expected.Where(static item => !(item.Length > 0 && item[0] == '\u0002'))];

		foreach (var item in expected)
			if (item.Length > 1 && item[0] == '\u0002' && item[1] == '\u0000')
				return [item[1..]];

		var said = new StringBuilder("\u0000");
		var seen = new HashSet<string>(StringComparer.Ordinal);

		foreach (var item in expected)
		{
			if (item.Length > 0 && item[0] == '\u0002' && seen.Add(item))
			{
				if (said.Length > 1)
					said.Append(" or ");

				said.Append(item, 1, item.Length - 1);
			}
		}

		return [said.Append(" said no.").ToString()];
	}

	/// <summary>What a refusal that names nothing says: that more input was wanted where it stopped at the end, otherwise that the rule was not matched.</summary>
	public static string Otherwise(string rule, int position, int length)
	{
		return position >= length ? "Expected more input." : "Input does not match '" + rule + "'.";
	}

	/// <summary>The sets an outcome said, by number, as the items each holds.</summary>
	public static IEnumerable<IReadOnlyList<string>> Sets(IrProgram program, IrOutcome outcome)
	{
		return outcome.SaidSets.Select(index => index == IrEvaluator.Truncated ? [Cut] : program.ExpectedItems[index]);
	}
}
