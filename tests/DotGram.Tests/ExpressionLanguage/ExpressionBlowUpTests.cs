using System;
using System.Diagnostics;
using System.Threading;

using DotGram.ExpressionLanguage;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// Anything opened and never closed is refused in the time its length takes, not in the time its
/// compositions take (D57).
/// </summary>
/// <remarks>
/// <para>
/// Every string body of the grammar repeats a piece whose plain-text alternative is a run of one
/// or more characters — <c>(A+)*</c>, the shape that reads a text every way it can be cut into
/// pieces once something after it fails. What fails after it is the closing quote, so the input
/// that drives it is a string that never closes: before the runs were made atomic, twenty-four
/// characters after <c>$"</c> took twenty seconds, and each further character doubled it.
/// </para>
/// <para>
/// The plain and verbatim strings have the same shape and were never reachable: they are whole
/// lexemes, read by the lexer's automaton, which has no way back to take. Only the four forms
/// the automaton merely begins — the interpolated ones, where a rule reads the rest — could be
/// driven, and they are the four held here.
/// </para>
/// <para>
/// The bound is a hundredfold of what the fix leaves and a ten-millionth of what the defect
/// took, so a machine under load cannot fail it and the defect cannot pass it. Sixty-four
/// characters is chosen for the same reason: were the shape back, this would not be slow, it
/// would not finish.
/// </para>
/// <para>
/// <b>What the strings above did not cover, and why.</b> They are one INSTANCE of the shape, not
/// the shape. On 2026-09-24 a fresh instance of D57 was written into this same grammar and these
/// tests stayed green: the tuple was added as three alternatives each beginning
/// <c>'(' &amp; Expression</c>, so an unclosed <c>(</c> cost ×2.95 for every one before it, and
/// nothing here reads a bracket. The second theory below is the general form: every way this
/// language has of opening something, driven unclosed, at two sizes.
/// </para>
/// <para>
/// It counts allocated bytes rather than seconds. A count needs no quiet machine, ignores the
/// JIT, and says the thing that matters directly: a quotient that climbs with the size is a
/// higher power, whatever the hardware.
/// </para>
/// <para>
/// Four against eight, and not a larger pair, because a test that FAILS is worth more than one
/// that hangs. At the ×2.95 this was written for, sixteen openers is tens of gigabytes and CI
/// would time out with nothing to read; eight is four megabytes and the quotient is 85 against a
/// bound of 8. The bound has that much slack because the flat shapes are not perfectly flat —
/// first sight of a shape costs something, and the noisiest of them measured 1.9 — so 8 is four
/// times the worst honest reading and a tenth of the cheapest dishonest one.
/// </para>
/// <para>
/// <b>The rule this is the check for</b>, which a test cannot enforce in general and a reviewer
/// can: no two alternatives of one rule may begin with the same terminal followed by the same
/// unbounded thing. Three that begin <c>'(' &amp; Expression</c> read what follows three times
/// over, which is <c>(A+)*</c> with the repetition spelled as alternatives. Where two forms share
/// a beginning, read the beginning once and let the tail say which form it was.
/// </para>
/// </remarks>
public sealed class ExpressionBlowUpTests
{
	[Theory]
	// The four beginnings, with a plain run after each.
	[InlineData("$\"", "a")]
	[InlineData("$@\"", "a")]
	[InlineData("$\"\"\"", "a")]
	[InlineData("$$\"\"\"", "a")]
	// And doubled braces, which are a second shape and not the first one's input: `{{a}}` is
	// two escaped braces around a run, and it was also a hole holding `{a}` until the hole was
	// told it cannot begin with a brace. Found by driving the fixed places with texts other
	// than the one the first defect was found with, which is the only thing that shows a shape
	// is gone rather than an input.
	[InlineData("$\"", "{{a}}")]
	[InlineData("$@\"", "{{a}}")]
	// And a string inside a hole, which the hole reads with the string's rule rather than the
	// lexer's automaton: its run was cut every way, and twenty-four characters took two seconds.
	[InlineData("$\"{x\"", "a;")]
	[InlineData("$\"{@\"", "a;")]
	public void An_unclosed_string_is_refused_at_once(string opens, string piece)
	{
		var text  = "(int x) => " + opens + Repeated(piece, 64);
		var watch = Stopwatch.StartNew();

		var match = ExpressionParser.TryParse(text);

		Assert.False(match.IsSuccess);
		Assert.True(
			watch.Elapsed.TotalSeconds < 5,
			$"{opens} with 64 of `{piece}` after it took {watch.Elapsed.TotalSeconds:F1} s.");
	}

	[Theory]
	// Every way this language opens something, written and never closed. The text after the
	// opener is what makes the parse look for a way on: a bare run of openers can be refused
	// by the lexer without ever entering the rules that could multiply.
	[InlineData("a parenthesis",   "(int x) => ", "(", "x")]
	[InlineData("an index",        "(int x) => x", "[", "1")]
	[InlineData("a type argument", "(int x) => x", "<a", "")]
	[InlineData("a block",         "(int x) => ", "{", "x")]
	[InlineData("a hole",          "(int x) => $\"", "{(", "x")]
	[InlineData("an argument list", "(int x) => x", ".M(", "1")]
	public void What_is_opened_and_never_closed_grows_no_faster_than_its_length(
		string what, string head, string opener, string tail)
	{
		// The shape once at a small size, so that what is measured is the reading and not the
		// first sight of the code that does it.
		ExpressionParser.TryParse(Text(head, opener, 2, tail));

		var small = Allocated(Text(head, opener, 4, tail));
		var large = Allocated(Text(head, opener, 8, tail));

		Assert.True(
			large <= small * 8,
			$"{what}: 4 openers allocated {small:N0} bytes and 8 allocated {large:N0}, " +
			$"a factor of {(double)large / small:F1}. Doubling the count may cost a constant or a " +
			"multiple of it, never a power of it.");
	}

	/// <summary>
	/// What nests is read once a level: doubling the depth adds to the cost what the last doubling
	/// added, or twice that, and never its square.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Two ways of this grammar read what they nest twice, so each level doubled the cost of the
	/// one inside it: an element of a name, read first as the target of <c>a[i] = v</c> and again,
	/// no <c>=</c> after it, as the operand it is — 24 levels of a text C# accepts took nine
	/// seconds — and an array initializer never closed, read by the array's way and again by the
	/// collection initializer's.
	/// </para>
	/// <para>
	/// Counted in bytes, at four depths a doubling apart, and judged by the exponent of the
	/// INCREMENTS — <c>log2((C(4n) - C(2n)) / (C(2n) - C(n)))</c> — so that what every reading
	/// costs whatever its depth cannot read as a slope. Linear is 1 and quadratic 2; the two
	/// defects read 7.7 to 8.1 at the last doubling. A shape whose count does not grow at all
	/// (a refusal decided before anything is built) is flat, which passes.
	/// </para>
	/// <para>
	/// All four readings on one thread, after one of the deepest, so that the stores a reading
	/// rents have grown to what the deepest needs before anything is counted. The cost of first
	/// sight is left out that way too, and what is counted is what a level adds — which is what
	/// the defect multiplied. Sixteen levels is deep enough that the defect fails here by five
	/// orders of magnitude and shallow enough that it fails in a fraction of a second.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("an index",                              "(int[] a) => ", "a[",                  "0", "]",     "")]
	[InlineData("an index, unclosed",                    "(int[] a) => ", "a[",                  "0", "",      "")]
	[InlineData("an index, then a bad tail",             "(int[] a) => ", "a[",                  "0", "]",     " +")]
	[InlineData("an element written to",                 "(int[] a) => ", "a[",                  "0", "] = 1", "")]
	[InlineData("an array initializer, unclosed",        "(int x) => ",   "new object[] { ",     "x", "",      "")]
	[InlineData("an array initializer, then a bad tail", "(int x) => ",   "new object[] { ",     "x", " }",    " +")]
	[InlineData("a collection initializer, unclosed",    "(int x) => ",   "new List<object> { ", "x", "",      "")]
	public void What_nests_is_read_once_a_level(
		string what, string head, string opener, string middle, string closer, string tail)
	{
		var counts    = Warmly(Array.ConvertAll(Depths, depth => Nested(head, opener, middle, closer, tail, depth)));
		var exponents = new double[Depths.Length - 2];

		for (var at = 0; at < exponents.Length; at++)
			exponents[at] = Exponent(counts[at + 1] - counts[at], counts[at + 2] - counts[at + 1]);

		Assert.True(
			Array.TrueForAll(exponents, one => one <= Linear),
			$"{what}: {string.Join(", ", counts)} bytes at {string.Join(", ", Depths)} levels, increment " +
			$"exponents {string.Join(", ", Array.ConvertAll(exponents, one => one.ToString("F2")))}. A level " +
			"is to cost what the one before it did, not what everything inside it did.");
	}

	/// <summary>
	/// An interpolated string nested in the hole of another allocates about as much at every
	/// level: twice the depth, twice the bytes, and never the square.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A hole's expression is read again over its own window of the text, while the reading
	/// around it still holds its tokens, and the string nested in a hole is one token to every
	/// level around it. The tokens of a window were given room for a quarter of the window's
	/// characters, so every level held room for a quarter of everything nested in it: the
	/// bytes grew as the square of the depth, seventy-six megabytes at 3,200 levels. A window's
	/// room now starts small and doubles as its tokens come.
	/// </para>
	/// <para>
	/// Each string carries forty characters of its own, so that a level weighs enough in the
	/// windows around it for the square to show at a few hundred levels: before the fix the
	/// bytes grew 3.1 to 3.7 times a doubling here, after it 2.0. The bound, 2.5, sits between.
	/// The time still grows as the square — every window is lexed again — and that is not what
	/// this holds.
	/// </para>
	/// </remarks>
	/// <summary>
	/// A name a <c>&lt;</c> follows is read as a generic type once from each <c>&lt;</c>, and a chain of
	/// comparisons costs its length, refused or taken.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Every name that is an operand is tried as a type first, and a <c>&lt;</c> after it as that
	/// type's arguments. Over a parameter, <c>a &lt; a &lt; … &lt;</c> read the arguments from the
	/// first <c>&lt;</c> to the end of the text, refused them there, read them again from the second
	/// as the right operand's own type, and so on: the square of the operands, six seconds to refuse
	/// eight thousand of them. A cast, an argument and a local read the same way, and so does a chain
	/// that is taken — over a type whose <c>&lt;</c> answers with itself, which C# allows.
	/// </para>
	/// <para>
	/// Counted by the places a declared name is looked up at (<c>State.Places</c>), which every
	/// reading of the name as a type asks once, and judged by the exponent of the increments as
	/// <see cref="What_nests_is_read_once_a_level"/> judges them. The defect reads 1.98 here at every
	/// doubling — 4,434, 17,042, 66,834 places at 64, 128, 256 operands, left open — and the fix 1.0:
	/// 528, 1,040, 2,064.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("a chain left open",      "(int a) => ",                                             "a < ", "")]
	[InlineData("a chain closed",         "(int a) => ",                                             "a < ", "a")]
	[InlineData("a chain in a cast",      "(int a) => (",                                            "a < ", "")]
	[InlineData("a chain in an argument", "(string a) => a.Equals(",                                 "a < ", "")]
	[InlineData("a chain over a local",   "(int a) => { var x = a; return ",                         "x < ", "; }")]
	[InlineData("a chain that is taken",  "using DotGram.Tests.ExpressionLanguage; (Chained a) => ", "a < ", "a")]
	public void A_chain_of_comparisons_reads_each_name_as_a_type_once(string what, string head, string piece, string tail)
	{
		var counts    = new long[Operands.Length];
		var exponents = new double[Operands.Length - 2];

		var thread = new Thread(
			() =>
			{
				for (var at = 0; at < Operands.Length; at++)
					counts[at] = LookedUp(head + Repeated(piece, Operands[at]) + tail);
			},
			16 * 1024 * 1024);

		thread.Start();
		thread.Join();

		for (var at = 0; at < exponents.Length; at++)
			exponents[at] = Exponent(counts[at + 1] - counts[at], counts[at + 2] - counts[at + 1]);

		Assert.True(
			Array.TrueForAll(exponents, one => one <= Linear),
			$"{what}: {string.Join(", ", counts)} places at {string.Join(", ", Operands)} operands, increment " +
			$"exponents {string.Join(", ", Array.ConvertAll(exponents, one => one.ToString("F2")))}. An operand " +
			"is to cost what the one before it did, not what every one after it does.");
	}

	/// <summary>How many operands the chains above are written with.</summary>
	static readonly int[] Operands = [64, 128, 256, 512];

	/// <summary>The places one reading looked a declared name up at; whether it refused the text, or its tree did, is the theory's to vary.</summary>
	static long LookedUp(string text)
	{
		var state = new ExpressionParser.State(typeof(Chained).Assembly) { Text = text };

		try
		{
			ExpressionParser.TryParseLambda(text, state);
		}
		catch (InvalidOperationException)
		{
			// `a < a < a` over an int is read in full and refused by the tree, which has no `<`
			// over a bool and an int: the reading is what is counted, and it ran.
		}

		return state.Places;
	}

	[Fact]
	public void Nested_interpolated_strings_allocate_as_much_a_level()
	{
		var depths = new[] { 100, 200, 400, 800 };
		var texts  = Array.ConvertAll(depths, NestedInterpolation);

		// Read, and read right: a refusal early in the text would keep within any bound on bytes.
		Accepted(texts, "7", depth => Repeated(new string('a', 40), depth) + "7", depths);

		var counts = Warmly(texts);

		for (var at = 1; at < depths.Length; at++)
		{
			Assert.True(
				counts[at] <= counts[at - 1] * 5 / 2,
				$"{string.Join(", ", counts)} bytes at {string.Join(", ", depths)} levels: a doubling of the " +
				"depth is to double the bytes, not to multiply them by what the levels inside hold.");
		}
	}

	static string NestedInterpolation(int depth)
	{
		var own = new string('a', 40);

		return "(int x) => " + Repeated("$\"" + own + "{", depth) + "x" + Repeated("}\"", depth);
	}

	/// <summary>
	/// A hole whose own tokens outgrow the room a window starts with is read whole, and as it was:
	/// the window's buffer doubles under it, and the bytes grow as the hole does.
	/// </summary>
	/// <remarks>
	/// A window starts with room for sixty-four tokens. A hole of a thousand sums is two thousand
	/// tokens and five doublings past that, and its value says that every one of them was read.
	/// </remarks>
	[Fact]
	public void A_long_hole_is_read_whole_and_allocates_as_much_a_term()
	{
		var terms = new[] { 500, 1000, 2000 };
		var texts = Array.ConvertAll(terms, LongHole);

		Accepted(texts, "1", count => "<" + count + ">", terms);

		var counts = Warmly(texts);

		for (var at = 1; at < terms.Length; at++)
		{
			Assert.True(
				counts[at] <= counts[at - 1] * 5 / 2,
				$"{string.Join(", ", counts)} bytes at {string.Join(", ", terms)} terms in one hole: twice the " +
				"terms is to cost about twice the bytes.");
		}
	}

	static string LongHole(int terms)
	{
		return "(int x) => $\"<{x" + Repeated(" + x", terms - 1) + "}>\"";
	}

	/// <summary>
	/// Every text accepted, and the smallest one's value what it should be for its argument, on a
	/// thread with stack enough for the deepest of them.
	/// </summary>
	static void Accepted(string[] texts, string argument, Func<int, string> expected, int[] sizes)
	{
		Exception? failed = null;

		var thread = new Thread(
			() =>
			{
				try
				{
					for (var at = 0; at < texts.Length; at++)
					{
						var match = ExpressionParser.TryParse(texts[at]);

						Assert.True(match.IsSuccess, $"{sizes[at]}: refused: {(match.IsSuccess ? "" : match.Error)}");

						if (at == 0)
						{
							var value = match.Value!.Compile().DynamicInvoke(int.Parse(argument, System.Globalization.CultureInfo.InvariantCulture));

							Assert.Equal(expected(sizes[at]), value);
						}
					}
				}
				catch (Exception thrown)
				{
					failed = thrown;
				}
			},
			16 * 1024 * 1024);

		thread.Start();
		thread.Join();

		if (failed is not null)
			throw failed;
	}

	static readonly int[] Depths = [2, 4, 8, 16];

	/// <summary>The most an increment exponent may read.</summary>
	/// <remarks>
	/// Linear shapes read 0.6 to 1.3 here — a store that grows at one depth and not the next moves
	/// an increment — and the defects 7.7 to 8.1.
	/// </remarks>
	const double Linear = 1.6;

	/// <summary>How the later of two increments grew on the earlier, as a power of two.</summary>
	static double Exponent(long earlier, long later)
	{
		if (later <= 0)
			return 0;

		return earlier <= 0 ? double.PositiveInfinity : Math.Log2((double)later / earlier);
	}

	static string Nested(string head, string opener, string middle, string closer, string tail, int times)
	{
		return head + Repeated(opener, times) + middle + Repeated(closer, times) + tail;
	}

	static string Text(string head, string opener, int times, string tail)
	{
		return head + Repeated(opener, times) + tail;
	}

	/// <summary>
	/// One reading, thrown away, so the process pays the cost of first sight once and no
	/// measurement carries it.
	/// </summary>
	/// <remarks>
	/// Without it that cost lands on whichever reading happens to run first, which is decided
	/// by what the suite scheduled before: the parenthesis case was seen to read 164,744 bytes
	/// at four openers against 7,728 at eight, an order the wrong way round and the last
	/// non-deterministic thing left in this measurement. It is touched on the caller's thread,
	/// before the measuring thread is started, so that the initializer runs outside what is
	/// being counted.
	/// </remarks>
	static readonly bool Warmed = Warm();

	/// <summary>
	/// Present so the type is not <c>beforefieldinit</c>, which would let the runtime run
	/// <see cref="Warmed"/>'s initializer whenever it liked and let a JIT drop a dead read of it
	/// along with the initialization that read would have forced. Neither happens in practice;
	/// both would put the cost of first sight back inside a count, silently (expr, 2026-09-25).
	/// </summary>
	static ExpressionBlowUpTests()
	{
	}

	static bool Warm()
	{
		ExpressionParser.TryParse("(int x) => x");

		return true;
	}

	/// <summary>What one reading allocates, which is a count and so needs no quiet machine.</summary>
	/// <remarks>
	/// <para>
	/// <b>On a thread of its own, so that the reading begins from an empty pool.</b> The parser
	/// keeps its rented stores in <c>[ThreadStatic]</c> fields, so a reading taken on the
	/// suite's own thread measures whatever that thread's pool happened to be holding — which
	/// is decided by whichever unrelated case ran there before. Two readings taken that way can
	/// land in different regimes: one reuses a store and answers a kilobyte, the other grows one
	/// and answers thirty, and their ratio is then a property of the schedule and not of the
	/// parser. That is how this test came to read a CLIFF as a POWER, failing only at a thread
	/// count equal to the machine's cores and passing at every smaller one (performance-9f,
	/// 2026-09-25: the same input read 25.4x, 26.2x, 26.5x, 27.9x and 39.0x across runs, which
	/// no power does).
	/// </para>
	/// <para>
	/// A thread apiece makes the two readings symmetric and independent of how many threads the
	/// suite runs. <b>It is not the same as warming them</b>, which was the first fix tried and
	/// is worse: warming moves the store growth a parse genuinely needs out of BOTH readings,
	/// and a defect whose cost is exactly that growth would then be invisible. Here each reading
	/// still carries whatever it really has to allocate.
	/// </para>
	/// <para>
	/// <b>The form understates a defect, and that is the price of it.</b> A fresh thread pays
	/// about 8 KB for a pool of its own on BOTH sides, which is a constant added to numerator
	/// and denominator alike and so pulls every ratio toward one.
	/// </para>
	/// <para>
	/// <b>Measured against a real blow-up rather than argued.</b> The stand is the parser at
	/// <c>6c228d42</c> — the commit before <c>3a8d5bcd</c> read a parenthesis and a tuple once
	/// instead of as three alternatives each beginning <c>'(' &amp; Expression</c> — with THIS
	/// file laid over it. <b>It has to be this file, because this theory did not exist before</b>
	/// <b><c>3a8d5bcd</c>, which added it in the same commit as the fix</b>; an earlier tree has
	/// nothing to run, and two clean full-suite runs were spent discovering that from the other
	/// end. A comment that licenses a bound is the last place to carry a revision nobody can
	/// reproduce from.
	/// </para>
	/// <para>
	/// There the parenthesis fails at <b>85.0x</b> read on the suite's own thread, and at
	/// <b>71.4x</b> and <b>74.3x</b> in this form at one thread and at thirty-two (expr, on
	/// their own tree and by their own run: 75.0x, byte-identical at both counts). The five
	/// neighbouring shapes pass. So the teeth hold against the x8 bound by an order of
	/// magnitude — but a future bound must be set knowing that what this form sees is smaller
	/// than what is there.
	/// </para>
	/// </remarks>
	/// <remarks>
	/// <para>
	/// <b>The fewest of three readings, each on a fresh thread.</b> Allocation is a count, so a real
	/// blow-up pays on every reading and the fewest still shows it; a cost paid once by the process
	/// lands on one reading only. On a CI runner, inside the full suite, the type-argument case read
	/// 9,112 bytes at four openers and 316,448 at eight, with every reading before it warm; the suite
	/// compiles assemblies into the process while it runs, and a name resolved after that pays for
	/// the types it has not seen yet, once, in whichever reading comes first.
	/// </para>
	/// </remarks>
	static long Allocated(string text)
	{
		var fewest = long.MaxValue;

		for (var reading = 0; reading < 3; reading++)
			fewest = Math.Min(fewest, AllocatedOnce(text));

		return fewest;
	}

	/// <summary>What each reading allocates, on one thread whose stores the largest has grown.</summary>
	static long[] Warmly(string[] texts)
	{
		_ = Warmed;

		var counts = new long[texts.Length];

		var thread = new Thread(
			() =>
			{
				ExpressionParser.TryParse(texts[^1]);

				for (var at = 0; at < texts.Length; at++)
				{
					counts[at] = long.MaxValue;

					for (var reading = 0; reading < 3; reading++)
					{
						var before = GC.GetAllocatedBytesForCurrentThread();

						ExpressionParser.TryParse(texts[at]);

						counts[at] = Math.Min(counts[at], GC.GetAllocatedBytesForCurrentThread() - before);
					}
				}
			},
			16 * 1024 * 1024);

		thread.Start();
		thread.Join();

		return counts;
	}

	static long AllocatedOnce(string text)
	{
		// Touched here, on the caller's thread, so the initializer never runs inside the count.
		_ = Warmed;

		var allocated = 0L;

		// An explicit stack, because whoever extends this theory to larger counts will nest
		// deeper, and a stack overflow on a measuring thread takes the process down with no
		// message at all. Four and eight openers need none of it.
		var thread = new Thread(
			() =>
			{
				var before = GC.GetAllocatedBytesForCurrentThread();

				ExpressionParser.TryParse(text);

				allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			},
			16 * 1024 * 1024);

		thread.Start();
		thread.Join();

		return allocated;
	}

	static string Repeated(string piece, int times)
	{
		var built = new System.Text.StringBuilder(piece.Length * times);

		for (var at = 0; at < times; at++)
			built.Append(piece);

		return built.ToString();
	}
}

/// <summary>A type whose comparisons answer with the type, so that a chain of them is taken.</summary>
public sealed class Chained
{
	public static Chained operator <(Chained left, Chained right)
	{
		return left;
	}

	public static Chained operator >(Chained left, Chained right)
	{
		return left;
	}
}
