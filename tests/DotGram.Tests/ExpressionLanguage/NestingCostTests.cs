extern alias tape;

using System;
using System.Text;

using DotGram.ExpressionLanguage;

using TapeExpressions = tape::DotGram.ExpressionLanguage.ExpressionParser;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// Each level of a nest of statements, blocks and <c>if</c>s costs what the one before it did, and
/// the way the grammar reads them once leaves every answer as it was.
/// </summary>
/// <remarks>
/// <para>
/// A construct the grammar could read two ways — an <c>if</c> as a value and as a statement, a
/// block's last expression as a statement and as its value, a <c>var</c> declaration as one form and
/// then another — used to be read once each way. Nested, every level read what was inside it as
/// many times again. The shapes below are those constructs, each nested a few levels deep through a
/// lambda or a block, accepted and refused.
/// </para>
/// <para>
/// Counted in allocated bytes at four levels and at eight, as <see cref="ExpressionBlowUpTests"/>
/// counts: a reading that grows with the size stays well under eight times, and one that doubles a
/// level is sixteen times or more.
/// </para>
/// </remarks>
public sealed class NestingCostTests
{
	[Theory]
	[InlineData("an if without else where a value is wanted",
		"(int x, bool b) => ", "if (b) ((int v) => ", "x", ")", "")]
	[InlineData("an if without else as an initializer",
		"(int x, bool b) => { int r = ", "if (b) { int z = ", "1", "; } ", "; return r; }")]
	[InlineData("an if without else after return",
		"(int x, bool b) => { ", "return if (b) { ", "x = 1;", " }; ", "}")]
	[InlineData("an if whose branch is an if without else",
		"(int x, bool b) => { return ", "if (b) { return if (b) { ", "x = 1;", " } } else 0;", " }")]
	[InlineData("an if whose branch is an expression and an else",
		"(int x, bool b) => { ", "if (b) ((int v) => { ", "x = 1;", " }) else 1; ", "return 0; }")]
	[InlineData("a block that ends with a value",
		"(int x) => { ", "((int v) => { ", "x", " })", " }")]
	[InlineData("a block that ends with a value, refused at the end",
		"(int x) => { ", "((int v) => { ", "x", " })", " ]")]
	[InlineData("a declaration with var that does not end, in a lambda read before its types",
		"using System.Linq; (int[] a) => a.Select(v => { ", "var z = a.Select(v => { ", "return v;", " }).Count() return z;", " }).Count()")]
	[InlineData("a foreach with var that does not end, in a lambda read before its types",
		"using System.Linq; (int[] a, bool b, int x) => { ", "foreach (var i in a.Where(w => { ", "return b;", " })) x = 1", " return 0; }")]
	public void A_level_costs_what_the_one_before_it_did(string what, string head, string open, string middle, string close, string tail)
	{
		ExpressionParser.TryParse(Text(head, open, 2, middle, close, tail));

		var small = Allocated(Text(head, open, 4, middle, close, tail));
		var large = Allocated(Text(head, open, 8, middle, close, tail));

		Assert.True(
			large <= small * 8,
			$"{what}: 4 levels allocated {small:N0} bytes and 8 allocated {large:N0}, a factor of " +
			$"{(double)large / small:F1}. A level may cost a constant or a multiple of the text, never a " +
			"multiple of the levels inside it.");
	}

	/// <summary>
	/// The texts where the two places an <c>if</c> stands in read it differently, held to the tape,
	/// whose constructions run after the parse: the same answer on both carriers, throwers included.
	/// </summary>
	/// <remarks>
	/// The last three build a lambda that is the last branch of an <c>if</c>, and read its body again,
	/// between the end of the <c>if</c> and the statement around it asking whether the <c>;</c> after
	/// it is the <c>if</c>'s own.
	/// </remarks>
	[Theory]
	[InlineData("(bool c, int x) => { if (c) x = 1; else x = 2; x }")]
	[InlineData("(bool c, int x) => { if (c) x = 1; else x = 2; return x; }")]
	[InlineData("(bool c, int x) => { if (c) x = 1; x }")]
	[InlineData("(bool c, int x) => { if (c) { x = 1; } else x = 2; x }")]
	[InlineData("(bool c, int x) => { int n = if (c) 1 else 2; n }")]
	[InlineData("(bool c, int x) => { int n = if (c) 1 else 2;; n }")]
	[InlineData("(bool c, int x) => { int n = if (c) x = 1; else x = 2; n }")]
	[InlineData("(bool c, int x) => { int n = if (c) x = 1; else x = 2;; n }")]
	[InlineData("(bool c, int x) => { int n = if (c) if (c) x = 1; else x = 2; else 3; n }")]
	[InlineData("(bool c, int x) => { int n = if (c) if (c) 1 else 2; else 3; n }")]
	[InlineData("(bool c, int x) => if (c) x = 1; else x = 2;")]
	[InlineData("(bool c, int x) => if (c) 1 else if (c) 2 else 3")]
	[InlineData("(bool c, int x) => { if (c) 1 else if (c) 2 else 3; x }")]
	[InlineData("(bool c, int x) => { if (c) if (c) x = 1; else x = 2; x }")]
	[InlineData("(bool c, int x) => { while (c) if (c) x = 1; else x = 2; x }")]
	[InlineData("(int x, int var, bool c) => { if (c) x = 1; else var z = 2; return x; }")]
	[InlineData("(int x, int var, bool c) => if (c) 1 else var z = 2;")]
	[InlineData("using System; (Func<int, int> f, bool c) => { if (c) f else v => if (v > 0) 1 else { 2 }; return 0; }")]
	[InlineData("using System; (Func<int, int> f, bool c) => { if (c) f else v => if (v > 0) 1 else 2; return 0; }")]
	[InlineData("using System; (Func<int, int> f, bool c) => if (c) f else v => if (v > 0) 1 else { 2 }")]
	public void Either_place_answers_as_the_tape_does(string text)
	{
		Assert.Equal(Tape(text), Immediate(text));
	}

	/// <summary>
	/// Each nest above, one to three levels deep, is answered as the hand-written reader answers it: the same tree for an
	/// accepted text, and a refusal of the same kind at the same place. The hand-written reader reads each construct the
	/// way the language says, whichever way the grammar reads it.
	/// </summary>
	[Theory]
	[InlineData("an if without else where a value is wanted",
		"(int x, bool b) => ", "if (b) ((int v) => ", "x", ")", "")]
	[InlineData("an if without else as an initializer",
		"(int x, bool b) => { int r = ", "if (b) { int z = ", "1", "; } ", "; return r; }")]
	[InlineData("an if without else after return",
		"(int x, bool b) => { ", "return if (b) { ", "x = 1;", " }; ", "}")]
	[InlineData("an if whose branch is an if without else",
		"(int x, bool b) => { return ", "if (b) { return if (b) { ", "x = 1;", " } } else 0;", " }")]
	[InlineData("an if whose branch is an expression and an else",
		"(int x, bool b) => { ", "if (b) ((int v) => { ", "x = 1;", " }) else 1; ", "return 0; }")]
	[InlineData("a block that ends with a value",
		"(int x) => { ", "((int v) => { ", "x", " })", " }")]
	[InlineData("a block that ends with a value, refused at the end",
		"(int x) => { ", "((int v) => { ", "x", " })", " ]")]
	[InlineData("a declaration with var that does not end, in a lambda read before its types",
		"using System.Linq; (int[] a) => a.Select(v => { ", "var z = a.Select(v => { ", "return v;", " }).Count() return z;", " }).Count()")]
	[InlineData("a foreach with var that does not end, in a lambda read before its types",
		"using System.Linq; (int[] a, bool b, int x) => { ", "foreach (var i in a.Where(w => { ", "return b;", " })) x = 1", " return 0; }")]
	public void A_nest_is_answered_as_the_hand_written_reader_answers_it(string what, string head, string open, string middle, string close, string tail)
	{
		Assert.NotEmpty(what);

		for (var levels = 1; levels <= 3; levels++)
			Both.Agree(Text(head, open, levels, middle, close, tail));
	}

	/// <summary>
	/// The texts where the two places an <c>if</c> stands in read it differently, and declarations with <c>var</c> where
	/// <c>var</c> is also the name of a parameter or is declared inside a branch, answered as the hand-written reader
	/// answers them. Not <c>(int x, int var, bool c) =&gt; if (c) 1 else var z = 2;</c>: the two refuse it at different
	/// places, as they did before the grammar read these constructs once.
	/// </summary>
	[Theory]
	[InlineData("(bool c, int x) => { if (c) x = 1; else x = 2; x }")]
	[InlineData("(bool c, int x) => { if (c) x = 1; x }")]
	[InlineData("(bool c, int x) => { int n = if (c) 1 else 2; n }")]
	[InlineData("(bool c, int x) => { int n = if (c) if (c) x = 1; else x = 2; else 3; n }")]
	[InlineData("(bool c, int x) => if (c) 1 else if (c) 2 else 3")]
	[InlineData("(bool c, int x) => { if (c) if (c) x = 1; else x = 2; x }")]
	[InlineData("(bool c, int x) => { while (c) if (c) x = 1; else x = 2; x }")]
	[InlineData("(bool c, int x) => { if (c) { if (c) { x = 1; } } else { x = 2; } return x; }")]
	[InlineData("(bool c, int x) => { var y = if (c) x else 0; y }")]
	[InlineData("(bool c, int x) => { var y = if (c) { var z = x; z } else 0; y }")]
	[InlineData("(int x, int var, bool c) => { if (c) x = 1; else var z = 2; return x; }")]
	[InlineData("(int var) => { var z = var; return z; }")]
	[InlineData("(int var) => { var z = var * 2; z }")]
	[InlineData("(int var, bool c) => { if (c) { var z = var; return z; } return var; }")]
	[InlineData("using System.Linq; (int[] a) => { var z = a.Select(v => { var w = v; return w; }).Count(); return z; }")]
	[InlineData("using System.Linq; (int[] a) => a.Select(v => { var w = if (v > 0) v else 0; w }).Count()")]
	[InlineData("using System; (Func<int, int> f, bool c) => if (c) f else v => if (v > 0) 1 else 2")]
	public void An_if_and_a_var_are_answered_as_the_hand_written_reader_answers_them(string text)
	{
		Both.Agree(text);
	}

	static string Immediate(string text)
	{
		try
		{
			var match = ExpressionParser.TryParseLambda(text, new ExpressionParser.State(typeof(NestingCostTests).Assembly) { Text = text });

			return match.IsSuccess ? match.Value!.ToString() : $"{match.Outcome} at {match.Position}";
		}
		catch (Exception thrown) when (thrown is FormatException or InvalidOperationException or ArgumentException)
		{
			return "threw " + thrown.GetType().Name + ": " + thrown.Message;
		}
	}

	static string Tape(string text)
	{
		try
		{
			var match = TapeExpressions.Tape.TryParseLambda(text, new TapeExpressions.State(typeof(NestingCostTests).Assembly) { Text = text });

			return match.IsSuccess ? match.Value!.ToString() : $"{match.Outcome} at {match.Position}";
		}
		catch (Exception thrown) when (thrown is FormatException or InvalidOperationException or ArgumentException)
		{
			return "threw " + thrown.GetType().Name + ": " + thrown.Message;
		}
	}

	static string Text(string head, string open, int levels, string middle, string close, string tail)
	{
		var text = new StringBuilder(head);

		for (var level = 0; level < levels; level++)
			text.Append(open);

		text.Append(middle);

		for (var level = 0; level < levels; level++)
			text.Append(close);

		return text.Append(tail).ToString();
	}

	static long Allocated(string text)
	{
		var before = GC.GetAllocatedBytesForCurrentThread();

		ExpressionParser.TryParse(text);

		return GC.GetAllocatedBytesForCurrentThread() - before;
	}
}
