extern alias tape;

using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Text;

using DotGram.ExpressionLanguage;

using TapeExpressions = tape::DotGram.ExpressionLanguage.ExpressionParser;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// A conditional nested in the branch taken of another is built in steps proportional to the
/// nest: no node of the tree borrows its type across more than a fixed number of others.
/// </summary>
/// <remarks>
/// <para>
/// A <c>?:</c> whose branches are of one type keeps no type of its own and answers with the
/// type of its first branch, and a block answers with the type of its last expression. Building
/// a conditional asks its branches for their types, so a nest of n in the branch taken —
/// `b ? b ? b ? 1 : 2 : 2 : 2`, `if (b) if (b) if (b) x = 1;`, `p?.Next()?.Next()?.End()` —
/// asked across every level inside at every level, n² in all: 16,000 levels of <c>?:</c>, a text
/// of 128 KB, took 1.3 seconds, and 65,000 levels of an <c>if</c> with a block 15.
/// </para>
/// <para>
/// Counted on the tree that was built, on both carriers: the nodes each node's type is borrowed
/// across, added up over the tree, at a depth and at four times that depth. A tree that keeps a
/// type every so many levels gives four times the sum, and one that keeps none gives sixteen.
/// </para>
/// </remarks>
public sealed class BorrowedTypeScalingTests
{
	const string Chain = "using DotGram.Tests.ExpressionLanguage; (Stepped p) => p";

	[Theory]
	[InlineData("a ?: in the branch taken", "(bool b) => ", "b ? ", "1", " : 2", "")]
	[InlineData("a ?: whose branches meet in the wider of two types", "(bool b, object o, string s) => ", "b ? ", "s", " : o", "")]
	[InlineData("a ?: with null beside it", "(bool b, string s) => ", "b ? ", "null", " : s", "")]
	[InlineData("a ?: typed by what it is assigned to", "(bool b) => { object o = ", "b ? ", "null", " : new()", "; return o; }")]
	[InlineData("an if with no else", "(bool b, int x) => { ", "if (b) ", "x = 1;", "", " return x; }")]
	[InlineData("an if with no else whose branch is a block", "(bool b, int x) => { ", "if (b) { ", "x = 1;", " }", " return x; }")]
	[InlineData("an if and its else", "(bool b, int x) => { ", "if (b) ", "x = 1;", " else x = 2;", " return x; }")]
	[InlineData("an if where a value is wanted", "(bool b) => ", "if (b) ", "1", " else 2", "")]
	[InlineData("an if where a value is wanted, its branches blocks", "(bool b) => ", "if (b) { ", "1", " } else { 2 }", "")]
	[InlineData("a chain of ?. that ends in a call giving nothing", Chain, "?.Next()", "?.End()", "", "")]
	public void A_nest_in_the_branch_taken_borrows_no_type_across_what_grows_with_it(
		string what, string head, string open, string core, string close, string tail)
	{
		var small = Nested(head, open, core, close, tail, 64);
		var large = Nested(head, open, core, close, tail, 256);

		DeepCallGraphs.OnThread(
			() =>
			{
				var immediate = (Small: Borrowed(Immediate(small)), Large: Borrowed(Immediate(large)));
				var onTape    = (Small: Borrowed(Tape(small)),      Large: Borrowed(Tape(large)));

				Assert.True(
					immediate.Large <= immediate.Small * 8,
					$"{what}: 64 levels borrow their types across {immediate.Small:N0} nodes and 256 levels across " +
					$"{immediate.Large:N0}, a factor of {(double)immediate.Large / immediate.Small:F1}. A level may ask a fixed " +
					"number of the levels inside it, never all of them.");

				Assert.True(
					onTape.Large <= onTape.Small * 8,
					$"{what}, on the tape: 64 levels borrow their types across {onTape.Small:N0} nodes and 256 levels across " +
					$"{onTape.Large:N0}, a factor of {(double)onTape.Large / onTape.Small:F1}.");
			},
			16 << 20);
	}

	/// <summary>
	/// A nest deep enough to have a type written into it answers as it is written, compiled and
	/// interpreted, and the parser written by hand builds the same tree.
	/// </summary>
	[Fact]
	public void A_nest_that_keeps_a_type_inside_it_answers_as_it_is_written()
	{
		// Past the levels a type is borrowed across, so each of these holds a type of its own.
		const int levels = 40;

		DeepCallGraphs.OnThread(
			() =>
			{
				foreach (var chosen in Run<Func<bool, int>>(Nested("(bool b) => ", "b ? ", "1", " : 2", "", levels)))
				{
					Assert.Equal(1, chosen(true));
					Assert.Equal(2, chosen(false));
				}

				foreach (var typed in Run<Func<bool, object>>(
					Nested("(bool b) => { object o = ", "b ? ", "null", " : new()", "; return o; }", levels)))
				{
					Assert.Null(typed(true));
					Assert.NotNull(typed(false));
				}

				foreach (var plain in Run<Func<bool, int, int>>(
					Nested("(bool b, int x) => { ", "if (b) ", "x = 1;", "", " return x; }", levels)))
				{
					Assert.Equal(1, plain(true, 5));
					Assert.Equal(5, plain(false, 5));
				}

				foreach (var blocks in Run<Func<bool, int, int>>(
					Nested("(bool b, int x) => { ", "if (b) { ", "x = 1;", " }", " return x; }", levels)))
				{
					Assert.Equal(1, blocks(true, 5));
					Assert.Equal(5, blocks(false, 5));
				}

				foreach (var either in Run<Func<bool, int, int>>(
					Nested("(bool b, int x) => { ", "if (b) ", "x = 1;", " else x = 2;", " return x; }", levels)))
				{
					Assert.Equal(1, either(true, 5));
					Assert.Equal(2, either(false, 5));
				}

				foreach (var valued in Run<Func<bool, int>>(Nested("(bool b) => ", "if (b) { ", "1", " } else { 2 }", "", levels)))
				{
					Assert.Equal(1, valued(true));
					Assert.Equal(2, valued(false));
				}

				foreach (var chain in Run<Action<Stepped?>>(Nested(Chain, "?.Next()", "?.End()", "", "", levels)))
				{
					var stepped = new Stepped();

					chain(stepped);
					chain(null);

					Assert.Equal(1, stepped.Ended);
				}
			},
			16 << 20);
	}

	/// <summary>
	/// A nest that gives nothing is cut by a block that ends in an empty expression, and nothing in
	/// it converts to <c>void</c>: C# has no such conversion, and no compiler writes the node.
	/// </summary>
	[Theory]
	[InlineData("(bool b, int x) => { ", "if (b) ", "x = 1;", "", " return x; }")]
	[InlineData("(bool b, int x) => { ", "if (b) { ", "x = 1;", " }", " return x; }")]
	[InlineData(Chain, "?.Next()", "?.End()", "", "")]
	public void A_nest_that_gives_nothing_is_cut_by_a_block_and_converts_to_nothing(
		string head, string open, string core, string close, string tail)
	{
		var text = Nested(head, open, core, close, tail, 256);

		DeepCallGraphs.OnThread(
			() =>
			{
				foreach (var tree in new[] { Immediate(text), Tape(text) })
				{
					var cuts    = 0;
					var pending = new Stack<Expression>();

					pending.Push(tree.Body);

					while (pending.Count > 0)
					{
						switch (pending.Pop())
						{
							case UnaryExpression unary:
								Assert.NotEqual(typeof(void), unary.Type);
								pending.Push(unary.Operand);
								break;

							case BlockExpression block:
								if (block.Result is DefaultExpression { Type: var empty } && empty == typeof(void))
									cuts++;

								foreach (var one in block.Expressions)
									pending.Push(one);

								break;

							case ConditionalExpression conditional:
								pending.Push(conditional.IfTrue);
								pending.Push(conditional.IfFalse);
								break;
						}
					}

					Assert.True(cuts >= 256 / 32 - 1, $"{cuts} cuts in 256 levels.");
				}
			},
			16 << 20);
	}

	/// <summary>The text as a delegate twice over: compiled, and interpreted as it is where nothing compiles.</summary>
	static TDelegate[] Run<TDelegate>(string text)
		where TDelegate : Delegate
	{
		var tree = (Expression<TDelegate>)Both.Parse(text);

		return [tree.Compile(), tree.Compile(preferInterpretation: true)];
	}

	/// <summary>
	/// The nodes each node's type is borrowed across, added up over a tree: a conditional's first
	/// branch and a block's last expression, followed for as long as they are one of the two.
	/// </summary>
	/// <remarks>
	/// What asking every node its type once costs, which is what building the tree does. Counted
	/// as though every conditional borrowed, where one whose branches differ keeps a type: the
	/// count is then what the cost is at most. Walked with a list of its own rather than by
	/// recursion, and over the kinds of node these texts build, any other being a failure of the
	/// test to know its own texts.
	/// </remarks>
	static long Borrowed(LambdaExpression tree)
	{
		var borrowed = 0L;
		var pending  = new Stack<Expression>();

		pending.Push(tree);

		while (pending.Count > 0)
		{
			var node = pending.Pop();

			var link = node;

			while (true)
			{
				if (link is ConditionalExpression taken)
					link = taken.IfTrue;
				else if (link is BlockExpression ending)
					link = ending.Result;
				else
					break;

				borrowed++;
			}

			switch (node)
			{
				case LambdaExpression lambda:
					pending.Push(lambda.Body);
					break;

				case ConditionalExpression conditional:
					pending.Push(conditional.Test);
					pending.Push(conditional.IfTrue);
					pending.Push(conditional.IfFalse);
					break;

				case BlockExpression block:
					foreach (var one in block.Expressions)
						pending.Push(one);

					break;

				case UnaryExpression unary:
					pending.Push(unary.Operand);
					break;

				case BinaryExpression binary:
					pending.Push(binary.Left);
					pending.Push(binary.Right);
					break;

				case MethodCallExpression call:
					if (call.Object is not null)
						pending.Push(call.Object);

					foreach (var one in call.Arguments)
						pending.Push(one);

					break;

				case GotoExpression jump:
					if (jump.Value is not null)
						pending.Push(jump.Value);

					break;

				case LabelExpression label:
					if (label.DefaultValue is not null)
						pending.Push(label.DefaultValue);

					break;

				case NewExpression or ParameterExpression or ConstantExpression or DefaultExpression:
					break;

				default:
					Assert.Fail($"A node this does not walk: {node.NodeType}, {node.GetType().Name}.");
					break;
			}
		}

		return borrowed;
	}

	/// <summary>The text of a nest: the opening as many times as there are levels, the core, and as many closings.</summary>
	static string Nested(string head, string open, string core, string close, string tail, int levels)
	{
		var text = new StringBuilder(head);

		for (var level = 0; level < levels; level++)
			text.Append(open);

		text.Append(core);

		for (var level = 0; level < levels; level++)
			text.Append(close);

		return text.Append(tail).ToString();
	}

	static LambdaExpression Immediate(string text)
	{
		var state = new ExpressionParser.State(typeof(BorrowedTypeScalingTests).Assembly) { Text = text };
		var match = ExpressionParser.TryParseLambda(text, state);

		Assert.True(match.IsSuccess, match.Error);

		return match.Value!;
	}

	static LambdaExpression Tape(string text)
	{
		var state = new TapeExpressions.State(typeof(BorrowedTypeScalingTests).Assembly) { Text = text };
		var match = TapeExpressions.Tape.TryParseLambda(text, state);

		Assert.True(match.IsSuccess, match.Error);

		return match.Value!;
	}
}

/// <summary>What a chain of <c>?.</c> is written over: a step that gives the same thing back, and an end that gives nothing.</summary>
public sealed class Stepped
{
	/// <summary>How many chains reached their end.</summary>
	public int Ended { get; private set; }

	public Stepped Next()
	{
		return this;
	}

	public void End()
	{
		Ended++;
	}
}
