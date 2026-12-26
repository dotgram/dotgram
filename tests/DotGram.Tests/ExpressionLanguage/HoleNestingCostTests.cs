extern alias counted;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

using CountedParser = counted::DotGram.ExpressionLanguage.ExpressionParser;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// Interpolated strings nested in each other's holes, with a string in each hole that never closes or closes
/// late, cost what their length costs: each level of the nest about what the one before it did, where every
/// level once doubled the work and more.
/// </summary>
/// <remarks>
/// <para>
/// A hole is read by the lexer's own rules, and it is read more than one way: a raw string in it that never
/// closes is read to the end of the text by every way of reading the holes around it, and each way the hole
/// can end is tried by every way the string around it can go on. Nested, every level multiplied what the one
/// inside it cost, by two to nine. The lexer's engine now remembers, within one reading, every ending each
/// call of a recursive rule came to (<c>Machine.CallEnds.cs</c>), and a second call of the same rule at the
/// same place is handed them rather than read again.
/// </para>
/// <para>
/// Steps and not time: the language is compiled again with its counters (the fixture
/// <c>DotGram.ExpressionLanguage.Counted</c>), and its lexer's steps need no quiet machine and say directly
/// whether a text four times as long costs four times as much. The same fixture lets a test say after how
/// many calls taken back a reading begins again remembering, so the answers are held alike with the endings
/// remembered from the first, from a few, from the default, and never.
/// </para>
/// <para>
/// Four of the shapes stay quadratic, and are held to that: a raw string inside a raw one can close at every
/// quote of the hole, and each of those is an ending the call hands on to a reading after it.
/// </para>
/// </remarks>
public sealed class HoleNestingCostTests
{
	static string Repeated(string piece, int count)
	{
		var text = new StringBuilder(piece.Length * count);

		for (var i = 0; i < count; i++)
			text.Append(piece);

		return text.ToString();
	}

	static string Nest(string open, string middle, string close, int levels)
	{
		return "(int x) => " + Repeated(open, levels) + middle + Repeated(close, levels);
	}

	/// <summary>The shapes, each a level's opening, what the innermost hole holds, and a level's closing.</summary>
	static readonly Dictionary<string, (string Open, string Middle, string Close)> Shapes = new()
	{
		// A raw string that never closes in every hole, opened the ways a string opens.
		["raw in plain"]       = ("$\"a{$\"\"\"a\" + ", "x", "}\""),
		["raw in verbatim"]    = ("$@\"a{$\"\"\"a\"\" + ", "x", "}\""),
		["four quotes"]        = ("$\"a{$\"\"\"\"a\" + ", "x", "}\""),
		["five quotes"]        = ("$\"a{$\"\"\"\"\"a\" + ", "x", "}\""),
		["two dollars"]        = ("$\"a{$$\"\"\"a{{\" + ", "x", "}\""),
		["verbatim and raw"]   = ("$\"a{@$\"a\"\"\" + $\"\"\"a\" + ", "x", "}\""),
		["in brackets"]        = ("$\"a{($\"\"\"a\" + ", "x", ")}\""),
		["with a format"]      = ("$\"a{$\"\"\"a\" + ", "x", ":D}\""),

		// A raw string inside a raw one, which closes at every quote of the hole: quadratic.
		["raw in raw"]         = ("$\"\"\"a{$\"\"\"a\" + ", "x", "}b\"\"\""),
		["five in five"]       = ("$\"\"\"\"\"a{$\"\"\"\"\"a\" + ", "x", "}b\"\"\"\"\""),
		["two dollars in raw"] = ("$$\"\"\"a{{$$\"\"\"a\" + ", "x", "}}b\"\"\""),
		["two raw in a hole"]  = ("$\"a{$\"\"\"a\" + $\"\"\"a\" + ", "x", "}\""),

		// And strings that close, read once.
		["plain"]              = ("$\"a{", "x", "}b\""),
		["raw"]                = ("$\"\"\"a{", "x", "}b\"\"\""),
		["concatenated"]       = ("$\"a{\"s\" + ", "x", " + \"t\"}b\""),
	};

	/// <summary>The shapes whose cost grows with the square of their length.</summary>
	static readonly HashSet<string> Quadratic = ["raw in raw", "five in five", "two dollars in raw", "two raw in a hole"];

	/// <summary>The text of a shape about <paramref name="length"/> characters long.</summary>
	static string Text(string shape, int length)
	{
		var (open, middle, close) = Shapes[shape];

		var levels = Math.Max(1, (length - 12) / (open.Length + close.Length));

		return Nest(open, middle, close, levels);
	}

	[Theory]
	[InlineData("raw in plain")]
	[InlineData("raw in verbatim")]
	[InlineData("four quotes")]
	[InlineData("five quotes")]
	[InlineData("two dollars")]
	[InlineData("verbatim and raw")]
	[InlineData("in brackets")]
	[InlineData("with a format")]
	[InlineData("plain")]
	[InlineData("raw")]
	[InlineData("concatenated")]
	[InlineData("raw in raw")]
	[InlineData("five in five")]
	[InlineData("two dollars in raw")]
	[InlineData("two raw in a hole")]
	public void A_nest_four_times_as_long_costs_at_most_what_its_shape_says(string shape)
	{
		var shorter = Steps(Text(shape, 400), after: null);
		var longer  = Steps(Text(shape, 1600), after: null);

		// Linear, with room for what is read before the reading begins again remembering; quadratic for the
		// four that hand on an ending at every quote, and for the accepted nests, which are read once and whose
		// cost is the depth of their arena rather than anything read again.
		var bound = Quadratic.Contains(shape) || shape is "plain" or "raw" or "concatenated" ? 24.0 : 6.0;

		Assert.True(
			longer <= bound * shorter,
			$"{shape}: {shorter} steps at 400 characters, {longer} at 1600, {(double)longer / shorter:F1} times against {bound}.");
	}

	/// <summary>
	/// A nest that closes, however deep, is read without the store: it takes back a few calls a level, never as many
	/// as the count a reading begins again after, which grows with the text. Each window of such a nest is read
	/// again, and a store begun in each, a few hundred levels down, cost a gigabyte at eight hundred levels.
	/// </summary>
	[Theory]
	[InlineData("plain")]
	[InlineData("raw")]
	[InlineData("concatenated")]
	public void A_nest_that_closes_never_begins_again_with_the_store(string shape)
	{
		var made = Store("EndsMade");

		made.SetValue(null, 0L);

		var (open, middle, close) = Shapes[shape];

		Steps(Nest(open, middle, close, 600), after: null);

		Assert.Equal(0L, (long)made.GetValue(null)!);
	}

	/// <summary>What the endings take away: without them, a few levels more cost far more than eight times as much.</summary>
	[Theory]
	[InlineData("raw in plain", 3, 7)]
	[InlineData("in brackets", 3, 7)]
	[InlineData("raw in raw", 3, 6)]
	public void Without_the_endings_every_level_multiplies_the_cost(string shape, int fewer, int more)
	{
		var (open, middle, close) = Shapes[shape];

		var few  = Steps(Nest(open, middle, close, fewer), after: int.MaxValue);
		var many = Steps(Nest(open, middle, close, more), after: int.MaxValue);

		Assert.True(many > 8 * few, $"{shape}: {few} steps at {fewer} levels, {many} at {more}.");
	}

	/// <summary>
	/// Every shape at every level up to five, each at three levels cut short at every place in its innermost
	/// levels and with every one character taken out, and texts at random over what opens, closes and nests a
	/// string: the same answer with the endings remembered from the first call taken back, from a few, from the
	/// default, and never.
	/// </summary>
	[Fact]
	public void The_endings_answer_what_the_reading_without_them_answers()
	{
		var texts = new List<string>();

		foreach (var (open, middle, close) in Shapes.Values)
		{
			for (var levels = 1; levels <= 5; levels++)
				texts.Add(Nest(open, middle, close, levels));

			var three = Nest(open, middle, close, 3);

			for (var cut = three.Length - 2 * (open.Length + close.Length); cut < three.Length; cut++)
				if (cut > 11)
					texts.Add(three[..cut]);

			for (var at = 11; at < three.Length; at++)
				texts.Add(three.Remove(at, 1));
		}

		string[] pieces = ["$\"", "$@\"", "@$\"", "$\"\"\"", "$$\"\"\"", "\"\"\"", "\"\"", "\"", "{", "}", "{{", "}}", "a", "x", " + ", ":D", ",5", "(", ")", "'c'", "\\\"", "@\"", "\"s\""];
		var random = new Random(20261223);

		for (var i = 0; i < 3000; i++)
			texts.Add("(int x) => " + string.Concat(Enumerable.Range(0, random.Next(1, 15)).Select(_ => pieces[random.Next(pieces.Length)])));

		var failures = new List<string>();

		foreach (var text in texts)
		{
			var expected = Answer(text, int.MaxValue);

			foreach (var after in new int?[] { -1, 0, 16, null })
			{
				var got = Answer(text, after);

				if (got != expected)
					failures.Add($"{text} after {after?.ToString(CultureInfo.InvariantCulture) ?? "default"}: {got} against {expected}");
			}
		}

		Assert.True(failures.Count == 0, string.Join("\n", failures.Take(20)));
	}

	/// <summary>
	/// The counted assembly. Its counters and its count are its statics, which the tests of one class, run one at a
	/// time, are the only readers of.
	/// </summary>
	static readonly Assembly Counted = typeof(CountedParser).Assembly;

	/// <summary>What the counted reading answers: the tree, or the refusal and where it stood.</summary>
	static string Answer(string text, int? after)
	{
		SetAfter(after);

		try
		{
			var match = CountedParser.TryParse(text, Counted);

			return match.IsSuccess
				? "tree " + match.Value
				: string.Create(CultureInfo.InvariantCulture, $"{match.Outcome} at {match.Position}: {match.Error}");
		}
		catch (Exception thrown) when (thrown is not OutOfMemoryException)
		{
			return "threw " + thrown.GetType().Name + ": " + thrown.Message;
		}
	}

	/// <summary>The lexer's steps over <paramref name="text"/>.</summary>
	static long Steps(string text, int? after)
	{
		SetAfter(after);

		var counters = Fields(typeof(CountedParser))
			.Where(static field => field.Name.StartsWith("SteppedValue", StringComparison.Ordinal) && field.FieldType == typeof(long))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		CountedParser.TryParse(text, Counted);

		return counters.Sum(static counter => (long)counter.GetValue(null)!);
	}

	/// <summary>
	/// After how many calls taken back a reading begins again remembering: that many exactly, or, where none is said,
	/// the default and the default more for each character.
	/// </summary>
	static void SetAfter(int? after)
	{
		Store("After").SetValue(null, after ?? Default);
		Store("AfterEach").SetValue(null, after is null ? DefaultEach : 0);
	}

	/// <summary>A static of the lexer's store of call endings.</summary>
	static FieldInfo Store(string name)
	{
		return Fields(typeof(CountedParser)).Single(field => field.Name == name && field.DeclaringType!.Name.StartsWith("CallEnds", StringComparison.Ordinal));
	}

	/// <summary>The count a reading begins again remembering after, where nothing sets it, and how many more a character.</summary>
	const int Default = 4096, DefaultEach = 4;

	static IEnumerable<FieldInfo> Fields(Type root)
	{
		var pending = new Stack<Type>();

		pending.Push(root);

		while (pending.Count > 0)
		{
			var type = pending.Pop();

			foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
				pending.Push(nested);

			foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
				if (!field.IsLiteral && !field.IsInitOnly)
					yield return field;
		}
	}
}
