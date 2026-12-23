extern alias tape;

using System;
using System.Linq.Expressions;
using System.Text;

using DotGram.ExpressionLanguage;

using TapeExpressions = tape::DotGram.ExpressionLanguage.ExpressionParser;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// A chain of comparisons that reads like the arguments of a generic type, `a &lt; b &lt; c &gt; d`,
/// is read in a number of steps proportional to the chain.
/// </summary>
/// <remarks>
/// <para>
/// A name with a <c>&lt;</c> after it may be a generic type, so the arguments are begun there: the
/// next name is read as a type, which has a <c>&lt;</c> after it too, and so on to the end of the
/// chain, where no <c>&gt;</c> closes any of them. The first name is then a value and the
/// <c>&lt;</c> a comparison, and the second name was read the same way, to the same end: n names
/// began n²/2 arguments. 16,000 parameters compared so took eighteen seconds, and 3,000 static
/// members, a text of 41 KB that ends in a mistake, forty-eight.
/// </para>
/// <para>
/// Counted, on both carriers: the arguments begun (<c>State.Angles</c>) and the places looked at
/// for a declared name (<c>State.Places</c>, which every name read as the head of a type adds
/// to), for a chain and for one four times as long. A reading that begins the arguments of a
/// name once gives four times the count, and one that begins them again from every name before
/// it gives sixteen.
/// </para>
/// </remarks>
public sealed class ComparisonChainScalingTests
{
	const string Using = "using DotGram.Tests.ExpressionLanguage; using System.Linq; ";

	[Theory]
	[InlineData("parameters", "(Ordered a, Ordered b) => a", " < a", " > b", true)]
	[InlineData("members of a parameter", "(Ordered a) => a.Up", " < a.Up", "", true)]
	[InlineData("static members of a type", "() => Ordered.Least", " < Ordered.Least", " > Ordered.Least", true)]
	[InlineData("parameters, with types of the text among them", "(Ordered a, Ordered b) => a", " < a < Ordered.Least", " > b", true)]
	[InlineData("parameters in the body of a lambda that says no types",
		"(Ordered a, int[] xs) => xs.Sum(v => (a", " < a", " > a).Rank + v)", true)]
	[InlineData("parameters in a hole of an interpolated string", "(Ordered a) => $\"{(a", " < a", " > a).Rank}\"", true)]
	[InlineData("parameters, with nothing after the last <", "(Ordered a) => a", " < a", " <", false)]
	[InlineData("static members, with nothing after the last <", "() => Ordered.Least", " < Ordered.Least", " <", false)]
	[InlineData("parameters in a lambda, with a mistake after them",
		"(Ordered a, int[] xs) => xs.Sum(v => (a", " < a", " > a).Rank + v +)", false)]
	public void A_chain_of_comparisons_begins_the_arguments_of_each_name_once(
		string what, string head, string more, string tail, bool accepted)
	{
		const int few  = 64;
		const int many = 256;

		var small = Chained(head, more, tail, few);
		var large = Chained(head, more, tail, many);

		DeepCallGraphs.OnThread(
			() =>
			{
				foreach (var tape in new[] { false, true })
				{
					var carrier = tape ? ", on the tape" : "";
					var less    = Read(small, tape);
					var most    = Read(large, tape);

					Assert.True(
						less.Accepted == accepted && most.Accepted == accepted,
						$"{what}{carrier}: a chain of them was {(accepted ? "refused" : "accepted")}.");

					Assert.True(
						most.Angles <= less.Angles * 8,
						$"{what}{carrier}: {few} of them began {less.Angles:N0} arguments and {many} began {most.Angles:N0}, " +
						$"a factor of {(double)most.Angles / less.Angles:F1}. The arguments of a name are begun once, whatever " +
						"stands before it.");

					Assert.True(
						most.Places <= less.Places * 8,
						$"{what}{carrier}: {few} of them looked at {less.Places:N0} places and {many} at {most.Places:N0}, " +
						$"a factor of {(double)most.Places / Math.Max(1, less.Places):F1}.");
				}
			},
			16 << 20);
	}

	/// <summary>
	/// A chain long enough for what did not close to be remembered answers as it is written, and
	/// the types and the declared names around it are what they were.
	/// </summary>
	[Fact]
	public void A_long_chain_answers_as_it_is_written()
	{
		var low  = new Ordered(1);
		var high = new Ordered(9);

		DeepCallGraphs.OnThread(
			() =>
			{
				// `<` keeps the lesser and `>` the greater, so the chain is the lesser of the two, then the greater.
				foreach (var chain in Run<Func<Ordered, Ordered, Ordered>>(
					Using + Chained("(Ordered a, Ordered b) => a", " < b < a", " > a", 40)))
				{
					Assert.Same(low, chain(low, high));
					Assert.Same(high, chain(high, low));
				}

				foreach (var members in Run<Func<Ordered, int>>(Using + Chained("(Ordered a) => (a.Up", " < a.Up.Up", " > a).Rank", 40)))
					Assert.Equal(2, members(low));

				foreach (var statics in Run<Func<Ordered, Ordered>>(Using + Chained("(Ordered a) => Ordered.Least", " < a", " > Ordered.Least", 40)))
					Assert.Same(Ordered.Least, statics(high));

				// Generic types after the chain, and between two chains, are still types; and a name the
				// text declares in a block is a variable there and the type it names after the block.
				foreach (var mixed in Run<Func<Ordered, Ordered, int>>(
					"using System.Collections.Generic; " + Using +
					"(Ordered a, Ordered b) => { " +
					Chained("var least = a", " < b", " > Ordered.Least; ", 40) +
					"var kept = new Dictionary<int, List<Ordered>>(); " +
					"kept.Add(1, new List<Ordered> { least }); " +
					"{ Ordered List = b; least = least < List < List > Ordered.Least; } " +
					"List<Ordered> again = kept[1]; " +
					Chained("var most = again[0]", " < a", " > a > b; ", 40) +
					"return least.Rank * 10 + most.Rank; }"))
				{
					Assert.Equal(19, mixed(low, high));
					Assert.Equal(19, mixed(high, low));
				}

				foreach (var inner in Run<Func<Ordered, int[], int>>(
					Using + Chained("(Ordered a, int[] xs) => xs.Sum(v => (a", " < a", " > a).Rank + v)", 40)))
					Assert.Equal(33, inner(high, [1, 2, 3]));
			},
			16 << 20);
	}

	/// <summary>
	/// A long chain that ends in a mistake is refused in the words a short one is: what is
	/// remembered of the first reading is not what the reading that tells the refusal is told from.
	/// </summary>
	[Theory]
	[InlineData("(Ordered a) => a", " < a", " <")]
	[InlineData("(Ordered a) => a", " < a", " < )")]
	[InlineData("(Ordered a) => a", " < a", " > ")]
	[InlineData("() => Ordered.Least", " < Ordered.Least", " <")]
	[InlineData("() => Ordered.Least", " < Ordered.Least", " < Ordered.Least > ]")]
	[InlineData("(Ordered a) => { var b = a", " < a", " < a; return b }")]
	[InlineData("(Ordered a, int[] xs) => xs.Sum(v => (a", " < a", " > a).Rank + v +)")]
	public void A_long_chain_that_ends_in_a_mistake_is_refused_as_a_short_one_is(string head, string more, string tail)
	{
		var brief = Both.TryParse(Using + Chained(head, more, tail, 4));
		var long_ = Both.TryParse(Using + Chained(head, more, tail, 40));

		Assert.False(brief.IsSuccess);
		Assert.False(long_.IsSuccess);
		Assert.Equal(brief.Error, long_.Error);
		Assert.Equal(brief.Position + 36 * more.Length, long_.Position);
	}

	/// <summary>The text of a chain: the head, the same operand so many times, and the tail.</summary>
	static string Chained(string head, string more, string tail, int operands)
	{
		var text = new StringBuilder(head);

		for (var operand = 0; operand < operands; operand++)
			text.Append(more);

		return text.Append(tail).ToString();
	}

	/// <summary>The text as a delegate twice over: compiled, and interpreted as it is where nothing compiles.</summary>
	static TDelegate[] Run<TDelegate>(string text)
		where TDelegate : Delegate
	{
		var tree = (Expression<TDelegate>)Both.Parse(text);

		return [tree.Compile(), tree.Compile(preferInterpretation: true)];
	}

	/// <summary>What a reading counted, accepted or refused: a refusal thrown by a construction is one too.</summary>
	static (bool Accepted, long Angles, long Places) Read(string text, bool tape)
	{
		text = Using + text;

		if (tape)
		{
			var state = new TapeExpressions.State(typeof(ComparisonChainScalingTests).Assembly) { Text = text };

			try
			{
				return (TapeExpressions.Tape.TryParseLambda(text, state).IsSuccess, state.Angles, state.Places);
			}
			catch (FormatException)
			{
				return (false, state.Angles, state.Places);
			}
		}
		else
		{
			var state = new ExpressionParser.State(typeof(ComparisonChainScalingTests).Assembly) { Text = text };

			try
			{
				return (ExpressionParser.TryParseLambda(text, state).IsSuccess, state.Angles, state.Places);
			}
			catch (FormatException)
			{
				return (false, state.Angles, state.Places);
			}
		}
	}
}

/// <summary>
/// A value whose comparisons answer with one of the two compared, the lesser for <c>&lt;</c> and
/// the greater for <c>&gt;</c>, so that a chain of them is a value of the same kind.
/// </summary>
public sealed class Ordered
{
	public static readonly Ordered Least = new(0);

	public Ordered(int rank)
	{
		Rank = rank;
	}

	public int Rank { get; }

	/// <summary>The same one, a rank higher where it is asked for the first time and the same after.</summary>
	public Ordered Up
	{
		get { return _up ??= new Ordered(Rank + 1); }
	}

	Ordered? _up;

	public static Ordered operator <(Ordered left, Ordered right)
	{
		return left.Rank <= right.Rank ? left : right;
	}

	public static Ordered operator >(Ordered left, Ordered right)
	{
		return left.Rank >= right.Rank ? left : right;
	}
}
