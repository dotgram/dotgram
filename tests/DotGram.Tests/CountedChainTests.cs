using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule that comes back to itself where it stands and is counted compiles only where its cycle is a chain
/// (docs/syntax.md §7.2): each rule of the cycle calls back from one place, read past one way, followed round the cycle by
/// nothing or by something that always reads, and the cycle reads no text in two ways. Every other counted cycle is
/// refused (GRAM5021, an error), the message naming the condition it fails; a chain compiles as it did before the test,
/// and its count adds at most the square of the input to what a refusal costs without it.
/// </summary>
public sealed class CountedChainTests
{
	const string Digits = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))";

	/// <summary>The host: recognizers that skip their own character, and one that never moves; every call counted.</summary>
	const string Host = """
		public static long Calls;
		static bool Skip(System.ReadOnlySpan<char> input, ref int p, char c) { Calls++; while (p < input.Length && input[p] == c) p++; return true; }
		static bool Ws(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, ' '); }
		static bool Wa(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\t'); }
		static bool Wb(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\r'); }
		static bool Wc(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\n'); }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { Calls++; return true; }
		""";

	/// <summary>What a shape is: a chain (null), or the condition it fails.</summary>
	static readonly (string Name, string Grammar, Reentry.Unchained? Fails)[] Shapes =
	[
		.. Both("C01", "", "@Ws & g: G & '+' & d: D => @(g + d)", "d: D & when @(d >= 0) => @(d)", "parse G", null),
		.. Both("C02", "S : @int = x: G & when @(x >= 0) => @(x)", "@Ws & g: G & '+' & d: D => @(g + d)", "d: D => @(d)", "parse S", null),
		.. Both("C02b", "", "@Ws & g: G & '+' & d: D & when @(g < 1000) => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C06", "", "@Ws & g: G & $q: '+' & d: D => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C09", "H : @int = g: G & '!'? => @(g)", "@Ws & h: H & '+' & d: D => @(h + d)", "d: D => @(d)", "parse G", null),
		.. Both("C15", "X : @int = @Ws & g: G => @(g)", "x: X & '+' & d: D => @(x + d)", "d: D => @(d)", "parse G", null),
		.. Both("C16", "", "@Ws & g: G & $q: '+' & '-'{#q} & d: D => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C11", "", "@Ws & l: G & '+' & r: G << 1 => @(l + r)", "d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		.. Both("C12", "", "@Ws & a: G & '+' & b: G => @(a + b)", "d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		.. Both("C13", "", "@Ws & g: G & '+'? => @(g)", "d: D => @(d)", "parse G", Reentry.Unchained.Remainder),
		.. Both(
			"C14", "",
			"@Ws & g: G & '+' & d: D => @(g + d) | @Wa & g: G & '-' & d: D => @(g - d) | @Wb & g: G & '*' & d: D => @(g * d) | @Wc & g: G & '/' & d: D => @(g / d)",
			"d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		("C03",  $"{Digits}\nS : @int = x: G('+') => @(x)\nG(t) : @int = @Ws & g: G(t) & t & d: D => @(g + d) | d: D => @(d)\nparse S", null),
		("C04",  $"{Digits}\nG : @int = switch @(0) {{ case 0: @Ws & g: G & '+' & d: D => @(g + d)  default: d: D => @(d) }}\nparse G", null),
		("C05",  $"{Digits}\ncontext : @Ctx\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D => @(d)\nparse G", null),
		("C08",  $"{Digits}\nG = @Ws & g: G & '+' & d: D | d: D\nparse G", null),
		("C10",  $"{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d)\nparse G", null),
		("X05",  "S : @int = x: F & when @(x >= 5) => @(x)\nF : @int = eof => @(0) | @Still & g: F => @(g + 1)\nparse S", null),
		("X03",  $"{Digits}\nS : @int = x: G & when @(x >= 5) => @(x)\nG : @int = d: D => @(d) | @Ws & g: G & '+'? => @(g + 1)\nparse S", Reentry.Unchained.Remainder),
		("R1",   "T = A & 'c'\nA = (@Still & A)? & @Still & A | 'b' & A\nparse T", Reentry.Unchained.Calls),
		("Cut2", "T = A & eof\nA = 'a' & A | @Still & A | 'b' | B & 'z'\nB = @Still & A\nparse T", Reentry.Unchained.Calls),
		("Sides", "T = E & eof\nE = 'a' | @Still & E & '+' & E\nparse T", Reentry.Unchained.Calls),
		("Maybe", "S : @int = x: G & when @(x >= 5) => @(x)\nG : @int = 'a' => @(1) | @Still & g: G & 'b'? => @(g + 1)\nparse S", Reentry.Unchained.Remainder),
		("Plus", "T = A & 'c'\nA = 'a' | @Still & (A)+ & 'b'\nparse T", Reentry.Unchained.Inside),
		("Option", "T = A & 'c'\nA = 'a' | @Still & (A & 'x')? & 'b'\nparse T", Reentry.Unchained.Inside),
		("Braced", "T = A & 'c'\nA = 'a' | @Still & { A & 'x' } & 'b'\nparse T", Reentry.Unchained.Inside),
		("Choice", "T = A & 'c'\nA = 'a' & when @(true) | (@Still | @Ws) & A & 'b'\nparse T", Reentry.Unchained.Prefix),
		("Turns", "T = A & 'c'\nA = 'a' & when @(true) | @Still & A & X\nX = 'b' | 'b' & 'b'\nparse T", Reentry.Unchained.TwoWays),
		("Seed", "T = A & 'c'\nA = 'a' & when @(true) | 'a' & 'b' | @Still & A & 'b'\nparse T", Reentry.Unchained.TwoWays),
		("Mutual", "T = A & 'c'\nA = 'a' | @Still & B\nB = A & 'b'\nparse T", null),
		("Swap", "T = P('a', 'b')\nP(x, y) = @Still & P(y, x) & x | y\nparse T", null),
		("Grouped", "T = (@Still & T | 'a') & 'b'\nparse T", null),

		// Trivia woven before the call back: braced, it reads one way and the cycle is a chain; a run beside a recognizer
		// that may read the same space is not.
		("TriviaBraced", $"trivia = {{ [' ']* }}\n{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", null),
		("TriviaStill", $"trivia = {{ [' ']* }}\n{Digits}\nG : @int = @Still & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", null),
		("TriviaHelper", $"trivia = Blank\nBlank = {{ [' ']* }}\n{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", null),
		("TriviaRun", $"trivia = [' ']*\n{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", Reentry.Unchained.Prefix),

		// What a chain calls besides its call back comes back to a rule that counts: an operand in parentheses that holds the
		// expression again, an alias of the rule after the operator or after something read, another counted cycle.
		("Nested", $"D : @int = d: ['0'..'9']+ => @(int.Parse(d)) | '(' & g: G & ')' => @(g)\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", Reentry.Unchained.Nested),
		("NestedFirst", $"D : @int = d: ['0'..'9']+ => @(int.Parse(d)) | '(' & g: G & ')' => @(g)\nG : @int = d: D & when @(d >= 0) => @(d) | @Ws & g: G & '+' & d: D => @(g + d)\nparse G", Reentry.Unchained.Nested),
		("AliasSides", "T = E & ';'\nE = 'n' & when @(true) | @Still & E & '+' & O\nO = E\nparse T", Reentry.Unchained.Nested),
		("AliasPrefix", "T = A & 'c'\nA = 'z' & when @(true) | @Still & A & 'x' | 'y' & H\nH = A\nparse T", Reentry.Unchained.Nested),
		("Inner", "T = A & 'c'\nA = 'a' & when @(true) | @Still & A & B\nB = 'b' & when @(true) | @Still & B & 'x'\nparse T", Reentry.Unchained.Nested),

		// The examples docs/syntax.md §7.2 gives of the conditions.
		("DocSides", "T = E & eof\nE = 'a' | @Ws & E & '+' & E\nparse T", Reentry.Unchained.Calls),
		("DocPrefixes", "N = ['0'..'9']+\nA = N & when @(true) | @Ws & A & '+' & N | @Wa & A & '-' & N\nparse A", Reentry.Unchained.Calls),
		("DocStep", "N = ['0'..'9']+\nG = N | @Ws & G & '+'?\nparse G", Reentry.Unchained.Remainder),
		("DocRound", "N = ['0'..'9']+\nG = N | @Ws & H & '+' & N\nH = G & '!'?\nparse G", null),
	];

	/// <summary>A shape with the base last and with the base first: the same cycle, the same answer.</summary>
	static IEnumerable<(string, string, Reentry.Unchained?)> Both(string name, string head, string steps, string seed, string parse, Reentry.Unchained? fails)
	{
		var lines = head.Length == 0 ? Digits : $"{Digits}\n{head}";

		yield return (name, $"{lines}\nG : @int = {steps} | {seed}\n{parse}", fails);
		yield return (name + "s", $"{lines}\nG : @int = {seed} | {steps}\n{parse}", fails);
	}

	public static TheoryData<string> Names()
	{
		var names = new TheoryData<string>();

		foreach (var shape in Shapes)
			names.Add(shape.Name);

		return names;
	}

	/// <summary>
	/// A shape that fails a condition is refused with exactly one GRAM5021 error naming that condition and the rule, and a
	/// fix; a chain is told as Information and generated exactly as it is with the chain test taken away.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_counted_rule_compiles_only_as_a_chain(string name)
	{
		var (_, grammar, fails) = Shapes.Single(shape => shape.Name == name);

		var result = Compiled(grammar, chainTest: true);
		var told   = result.Diagnostics.Where(static one => one.Id == Reentry.Reenters).ToList();
		var errors = told.Where(static one => one.Severity == GramSeverity.Error).ToList();

		Assert.NotEmpty(told);

		if (fails is { } condition)
		{
			var error = Assert.Single(errors);

			TestContext.Current.SendDiagnosticMessage($"{name}: {error.Message}");

			Assert.Contains("its cycle is not a chain", error.Message, StringComparison.Ordinal);
			Assert.Contains(Said[condition], error.Message, StringComparison.Ordinal);
			Assert.Contains("the rule reads as ordinary left recursion (§4.3)", error.Message, StringComparison.Ordinal);
			Assert.Empty(result.Sources);

			// Without the chain test the grammar compiles, counted, as it did before.
			Assert.DoesNotContain(Compiled(grammar, chainTest: false).Diagnostics, static one => one.Severity == GramSeverity.Error);

			return;
		}

		Assert.Empty(errors);
		Assert.DoesNotContain(told, static one => one.Message.Contains("exponential", StringComparison.Ordinal));

		var without = Compiled(grammar, chainTest: false);

		Assert.Equal(
			without.Sources.Select(static one => one.Text),
			result.Sources.Select(static one => one.Text));
	}

	/// <summary>What the message says of each condition.</summary>
	static readonly Dictionary<Reentry.Unchained, string> Said = new()
	{
		[Reentry.Unchained.Calls]     = "calls into its cycle",
		[Reentry.Unchained.Nested]    = "besides its call back",
		[Reentry.Unchained.Inside]    = "stands inside",
		[Reentry.Unchained.Prefix]    = "may be read in more than one way",
		[Reentry.Unchained.Remainder] = "may read nothing or something",
		[Reentry.Unchained.TwoWays]   = "in two ways",
		[Reentry.Unchained.Budget]    = "past its budget",
	};

	/// <summary>Each fix fits its shape: the operands on both sides, the prefixes that differ, the step that may read nothing, the text read two ways.</summary>
	[Theory]
	[InlineData("C12", "write the operands at the next level down")]
	[InlineData("C11", "binding powers without the hook")]
	[InlineData("C14", "one common prefix and choose after the call: '@Ws & g: G & ('+' | '-' | '*' | '/') & …'")]
	[InlineData("Nested", "Move @Ws after the call back, in front of what follows it — 'g: G & @Ws & '+' & …'")]
	[InlineData("Nested", "Or read the white space as a braced 'trivia' ('trivia = { [' ']* }') and drop @Ws.")]
	[InlineData("Nested", "calls 'd: D' in")]
	[InlineData("AliasSides", "where @Still always reads something, say so at this site, '@Still:+', or read that in the grammar instead")]
	[InlineData("Inner", "calls 'B' in '@Still & A & B', which is a rule that counts")]
	[InlineData("C14", "where @Wa, @Wb, @Wc and @Ws succeed without moving")]
	[InlineData("C13", "'X & (sep? & X)*'")]
	[InlineData("Option", "an alternative of its own")]
	[InlineData("Turns", "reads 'a' 'b' 'b' in two ways")]
	[InlineData("R1", "from one place only")]
	[InlineData("Seed", "reads 'a' 'b' in two ways")]
	public void The_message_suggests_the_fix_that_fits(string name, string fix)
	{
		var (_, grammar, _) = Shapes.Single(shape => shape.Name == name);

		var error = Assert.Single(Compiled(grammar, chainTest: true).Diagnostics, static one => one.Id == Reentry.Reenters && one.Severity == GramSeverity.Error);

		Assert.Contains(fix, error.Message, StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>A cycle that is no chain and whose hook names the context cannot be read in bounded time either, and says so.</summary>
	[Fact]
	public void A_context_cycle_that_is_no_chain_says_why_it_cannot_be_read()
	{
		const string Grammar = "context : @Ctx\nT = A & 'c'\nA = when @(context.Depth >= 5) & 'x' | when @(context.Bump() > 0) & @Still & A & 'b'?\nparse T";

		var error = Assert.Single(Compiled(Grammar, chainTest: true).Diagnostics, static one => one.Id == Reentry.Reenters && one.Severity == GramSeverity.Error);

		Assert.Contains("names the 'context'", error.Message, StringComparison.Ordinal);
		Assert.Contains("cannot be read in time bounded by a power of the input", error.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A chain refuses <c>1+</c> repeated in work quadratic in the input: the counters the reader writes under
	/// <c>DOTGRAM_COUNTS</c> (rule entries by methods, characters a run stepped over in either) and recognizer calls over a
	/// doubling ladder, each doubling's increment at most a quadratic's and a margin, by methods and in the engine.
	/// </summary>
	[Theory]
	[InlineData("C01", true)]
	[InlineData("C01", false)]
	[InlineData("C01s", true)]
	[InlineData("C01s", false)]
	[InlineData("C09", true)]
	[InlineData("C09", false)]
	[InlineData("C15s", true)]
	[InlineData("C15s", false)]
	public void A_chain_refuses_in_quadratic_work(string name, bool direct)
	{
		var (_, grammar, _) = Shapes.Single(shape => shape.Name == name);

		var work = Ladder(grammar, direct, "TryParseG", [250, 500, 1000, 2000, 4000], terms => new StringBuilder().Insert(0, "1+", terms).ToString());

		Exponents(name, direct, work, 2.3);
	}

	/// <summary>The parenthesised operand of a chain's shape, with the hook moved after the call back: ordinary left recursion.</summary>
	const string HookAfter =
		"D : @int = d: ['0'..'9']+ => @(int.Parse(d)) | '(' & g: G & ')' => @(g)\n" +
		"G : @int = g: G & @Ws & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G";

	/// <summary>
	/// The fix the message offers first keeps the hook: moved after the call back, in front of what follows it, the rule is
	/// ordinary left recursion — parentheses around an operand that holds the expression again, and the two prefixes of
	/// C14 folded into one, compile with no error and nothing counted.
	/// </summary>
	[Theory]
	[InlineData(HookAfter)]
	[InlineData("D : @int = d: ['0'..'9']+ => @(int.Parse(d))\nG : @int = g: G & @Ws & o: ('+' | '-') & d: D => @(o == \"+\" ? g + d : g - d) | d: D & when @(d >= 0) => @(d)\nparse G")]
	public void The_fix_that_keeps_the_hook_compiles(string grammar)
	{
		var diagnostics = Compiled(grammar, chainTest: true).Diagnostics;

		Assert.DoesNotContain(diagnostics, static one => one.Severity == GramSeverity.Error);
		Assert.DoesNotContain(diagnostics, static one => one.Id == Reentry.Reenters && one.Message.Contains("its entries at one position are counted", StringComparison.Ordinal));
	}

	/// <summary>
	/// The fix that keeps the hook refuses in work at most quadratic, by methods and in the engine: nested parentheses,
	/// the same after an operator, closed and then refused, and a run of operators with no operand at its end.
	/// </summary>
	[Theory]
	[InlineData("open", true)]
	[InlineData("open", false)]
	[InlineData("after", true)]
	[InlineData("after", false)]
	[InlineData("closed", true)]
	[InlineData("closed", false)]
	[InlineData("operators", true)]
	[InlineData("operators", false)]
	public void The_fix_that_keeps_the_hook_refuses_in_quadratic_work(string ladder, bool direct)
	{
		Func<int, string> input = ladder switch
		{
			"open"   => depth => new string('(', depth) + "1",
			"after"  => depth => new StringBuilder().Insert(0, "1+(", depth).ToString() + "1",
			"closed" => depth => new string('(', depth) + "1" + new string(')', depth) + "x",
			_        => depth => new StringBuilder().Insert(0, "1+", depth).ToString(),
		};

		int[] sizes = ladder == "operators" ? [64, 128, 256, 512, 1024] : [8, 16, 32, 64, 128];

		Exponents(ladder, direct, Ladder(HookAfter, direct, "TryParseG", sizes, input), 2.3);
	}

	/// <summary>The work of refusing each input of a ladder: the reader's counters and the recognizers' calls.</summary>
	static List<long> Ladder(string grammar, bool direct, string parse, int[] sizes, Func<int, string> input)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			Direct         = direct,
			CountRules     = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var parser   = EmittedCode.Compile(result.Sources[0].Text, "Grammar", declarationMembers: Host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: ["DOTGRAM_COUNTS"]);
		var type     = parser.GetType("Grammar")!;
		var calls    = type.GetField("Calls", BindingFlags.Public | BindingFlags.Static)!;
		var counters = type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.Prepend(type)
			.SelectMany(static nested => nested.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && (field.Name.StartsWith("Count", StringComparison.Ordinal) || field.Name.Contains("Scanned", StringComparison.Ordinal)))
			.ToList();

		// Rule entries are counted by methods; the engine counts the characters its runs step over.
		Assert.True(!direct || counters.Count > 0, "no counter was written");

		var work = new List<long>();

		foreach (var size in sizes)
		{
			foreach (var counter in counters)
				counter.SetValue(null, 0L);

			calls.SetValue(null, 0L);

			Assert.False(EmittedCode.Match(parser, "Grammar", parse, input(size)).IsSuccess);

			work.Add(counters.Sum(static counter => (long)counter.GetValue(null)!) + (long)calls.GetValue(null)!);
		}

		return work;
	}

	/// <summary>Each doubling's increment of the work, as a power, held to <paramref name="most"/>.</summary>
	static void Exponents(string name, bool direct, List<long> work, double most)
	{
		var said = string.Join(", ", work);

		for (var i = 2; i < work.Count; i++)
		{
			// Work that does not grow at all has no increment to compare: no power of the input.
			var exponent = work[i] - work[i - 1] <= 0 ? 0 : Math.Log2((double)(work[i] - work[i - 1]) / Math.Max(1, work[i - 1] - work[i - 2]));

			TestContext.Current.SendDiagnosticMessage($"{name} {(direct ? "methods" : "engine")}: step {i}, increment exponent {exponent:F2} ({said})");

			Assert.True(exponent <= most, $"{name} {(direct ? "methods" : "engine")}: the work grows faster than a power {most - 0.3:F0}, increment exponent {exponent:F2} ({said})");
		}
	}

	/// <summary>
	/// Through the incremental generator, in one process, each GRAM5021 is said at its own severity whatever was said
	/// before: a refusal after a chain is an error, and a chain after a refusal is Information, so neither a refused grammar
	/// builds without its parser nor a chain fails the build.
	/// </summary>
	[Fact]
	public void The_generator_says_each_GRAM5021_at_its_own_severity()
	{
		const string Members = """
			static bool Ws(System.ReadOnlySpan<char> input, ref int p) { while (p < input.Length && input[p] == ' ') p++; return true; }
			static bool Still(System.ReadOnlySpan<char> input, ref int p) { return true; }
			""";

		const string Chain   = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))\\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\\nparse G";
		const string Refused = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))\\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | @Still & g: G & '-' & d: D => @(g - d) | d: D & when @(d >= 0) => @(d)\\nparse G";
		const string Sides   = "T = E & eof\\nE = 'a' | @Still & E & '+' & E\\nparse T";

		var order = new[] { ("chain", Chain), ("refused", Refused), ("chain", Chain), ("sides", Sides), ("chain", Chain), ("refused", Refused) };

		for (var at = 0; at < order.Length; at++)
		{
			var (kind, grammar) = order[at];

			var run  = GeneratorDriverTests.RunGenerator($"[DotGram.Gram(\"{grammar}\")]\npublic partial class Probe{at}\n{{\n{Members}\n}}\n");
			var told = run.Diagnostics.Where(static one => one.Id == Reentry.Reenters).ToList();

			Assert.NotEmpty(told);

			if (kind == "chain")
			{
				Assert.All(told, one => Assert.Equal(DiagnosticSeverity.Info, one.Severity));
				Assert.Contains(run.Results.SelectMany(static result => result.GeneratedSources), static source => source.HintName.Contains("Probe", StringComparison.Ordinal));
			}
			else
			{
				var errors = told.Where(static one => one.GetMessage().Contains("its cycle is not a chain", StringComparison.Ordinal)).ToList();

				Assert.Equal(DiagnosticSeverity.Error, Assert.Single(errors).Severity);
				Assert.All(told.Except(errors), one => Assert.Equal(DiagnosticSeverity.Info, one.Severity));
			}
		}
	}

	/// <summary>
	/// The chain test asks GRAM4052's automaton a question of its own and leaves its answers about repetitions as they
	/// were: over every shipped grammar, read each way it is compiled, the repetitions asked, past the budget, opaque, told
	/// and the work are the same whether or not every rule's body was asked for a text it reads in two ways first.
	/// </summary>
	/// <remarks>
	/// What it tells of the repository's grammars is held, finding by finding, by <c>ExponentialRepetitionTests.Corpus</c>.
	/// </remarks>
	[Fact]
	public void Asking_for_two_readings_leaves_the_repetitions_told_as_before()
	{
		var (read, asked) = (0, 0);

		foreach (var below in new[] { "src", "examples" })
			foreach (var grammar in ExponentialRepetitionTests.Grammars(System.IO.Path.Combine(SourceRoot.Directory, below)))
				foreach (var lexical in grammar.Modes)
				{
					var graph = ExponentialRepetitionTests.Built(grammar, lexical, out var split);

					if (graph.HasErrors)
						continue;

					var before = Told(ExponentialRepetition.Check(graph, split, out var work), work);

					foreach (var (rule, body) in graph.Bodies)
						if (!rule.IsBuiltIn)
						{
							ExponentialRepetition.TwoReadings(graph, rule, body, out _);
							asked++;
						}

					Assert.Equal(before, Told(ExponentialRepetition.Check(graph, split, out work), work));

					read++;
				}

		TestContext.Current.SendDiagnosticMessage($"{read} readings, {asked} rule bodies asked for two readings");

		Assert.True(read > 30, $"Only {read} shipped grammars were read; the walk over the repository is broken.");
	}

	static string Told(ExponentialRepetition.Result result, int work)
	{
		return $"{result.Loops} {result.Skipped} {result.Opaque} {work}: " + string.Join("; ", result.Found.Select(static one => $"{one.Rule.Name} {one.Witness}"));
	}

	static GramCompilation Compiled(string grammar, bool chainTest)
	{
		var was = Reentry.ChainTestDisabledForTesting;

		try
		{
			Reentry.ChainTestDisabledForTesting = !chainTest;

			return GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName      = "Grammar",
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});
		}
		finally
		{
			Reentry.ChainTestDisabledForTesting = was;
		}
	}
}
