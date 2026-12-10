using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// An alternative recursive on both sides through the rules it ends with (§4.3): the trailing call may be read as nothing
/// but the rule itself, so the alternative reads as <c>E &amp; '+' &amp; E</c> and is refused as that is.
/// </summary>
public sealed class BothSidesRecursionTests
{
	/// <summary>A recognizer of the host that counts its calls: the engine counts no rule entries, so this is its work.</summary>
	const string Host = """
		public static long Calls;
		static bool Num(System.ReadOnlySpan<char> input, ref int p) { Calls++; var s = p; while (p < input.Length && input[p] >= '0' && input[p] <= '9') p++; return p > s; }
		""";

	static GramCompilation Compiled(string grammar, bool direct = true, bool countRules = false)
	{
		return GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			Direct         = direct,
			CountRules     = countRules,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});
	}

	/// <summary>
	/// Each compiled with no word before, and read a refused input in every grouping: work ×3.4 to ×3.8 a term by
	/// methods and in the engine, seconds at fourteen terms.
	/// </summary>
	[Theory]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = E\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = E | 'x'\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = 'm'? & E\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = E & 'x'?\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = O & '*' & E | E\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = P\nP = 'x' | E\nparse T", "'O' at its end may be read as nothing but 'E' (through 'P')")]
	[InlineData("T = E & ';'\nE = 'n' | E & ('+' & O | '-' & 'n')\nO = E\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & E & 'x'?\nparse T", "its trailing call of 'E' may be the last thing it reads")]
	[InlineData("T = E & ';'\nE : @int = l: E & '+' & r: O => @(l + r) | 'n' => @(1)\nO : @int = e: E => @(e)\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = E & '+' & O << 1 | 'n'\nO = E\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = @Ws & E\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = W & E\nW = @Ws\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE = E & '+' & O << 1 | 'n'\nO = @Ws & E\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE : @string = E & '+' & O | 'n'\nO : @string = o: E => @(o)\nparse T", "'O' at its end may be read as nothing but 'E'")]
	[InlineData("T = E & ';'\nE : string[] = E & '+' & O | 'n'\nO : string[] = E\nparse T", "'O' at its end may be read as nothing but 'E'")]
	public void A_step_that_may_end_with_its_own_rule_through_other_rules_is_refused(string grammar, string through)
	{
		var refused = Compiled(grammar).Diagnostics.Where(static one => one.Id == GrammarNormalizer.LeftRecursion).ToList();

		var error = Assert.Single(refused);

		Assert.Equal(GramSeverity.Error, error.Severity);
		Assert.Contains("is recursive on both sides", error.Message, StringComparison.Ordinal);
		Assert.Contains(through, error.Message, StringComparison.Ordinal);
		Assert.Contains("next level of precedence down", error.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// What is not refused: a call that always reads something of its own before the rule (a prefix that runs to the
	/// right), one whose rule is called inside brackets, braces around the call, and a level below that never comes back.
	/// </summary>
	[Theory]
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E\nparse T")]
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | '-' & E\nparse T")]
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | '(' & E & ')'\nparse T")]
	[InlineData("T = E & ';'\nE = M | E & '+' & M\nM = U | M & '*' & U\nU = 'n' | '-' & U\nparse T")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = { E }\nparse T")]
	[InlineData("T = E & ';'\nE = 'n' | E & '+' & O\nO = 'm' & E\nparse T")]
	[InlineData("T = E & ';'\nE = E & '+' & E << 1 | E & '*' & E << 2 | '(' & E & ')' | 'n'\nparse T")]
	[InlineData("T = E & ';'\nE = E & '+' & E & when @(true) << 1 | 'n'\nparse T")]
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | @Ws & '(' & E & ')'\nparse T")]
	public void A_step_that_cannot_end_with_its_own_rule_alone_compiles(string grammar)
	{
		Assert.DoesNotContain(Compiled(grammar).Diagnostics, static one => one.Severity == GramSeverity.Error);
	}

	/// <summary>
	/// The rewrites the message names compile and refuse in work polynomial in the input, by methods and in the engine: the
	/// operands at the next level down, and the same said with binding powers.
	/// </summary>
	[Theory]
	[InlineData("T = E & ';'\nE = O | E & '+' & O\nO = @Num | 'x'\nparse T", true)]
	[InlineData("T = E & ';'\nE = O | E & '+' & O\nO = @Num | 'x'\nparse T", false)]
	[InlineData("T = E & ';'\nE = E & '+' & E << 1 | @Num | 'x'\nparse T", true)]
	[InlineData("T = E & ';'\nE = E & '+' & E << 1 | @Num | 'x'\nparse T", false)]
	public void The_rewrites_the_message_names_compile_and_refuse_in_polynomial_work(string grammar, bool direct)
	{
		var result = Compiled(grammar, direct, countRules: true);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var parser   = EmittedCode.Compile(result.Sources[0].Text, "Grammar", declarationMembers: Host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: ["DOTGRAM_COUNTS"]);
		var type     = parser.GetType("Grammar")!;
		var calls    = type.GetField("Calls", BindingFlags.Public | BindingFlags.Static)!;
		var counters = type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.Prepend(type)
			.SelectMany(static nested => nested.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && (field.Name.StartsWith("Count", StringComparison.Ordinal) || field.Name.Contains("Scanned", StringComparison.Ordinal)))
			.ToList();

		var work = new List<long>();

		foreach (var terms in new[] { 16, 32, 64, 128 })
		{
			foreach (var counter in counters)
				counter.SetValue(null, 0L);

			calls.SetValue(null, 0L);

			var input = "1" + new StringBuilder().Insert(0, "+1", terms) + "!";

			Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseT", input).IsSuccess);

			work.Add(counters.Sum(static counter => (long)counter.GetValue(null)!) + (long)calls.GetValue(null)!);
		}

		// A refusal gives the steps back one at a time and tries what follows after each: the square of the input, each
		// doubling's increment at most a quadratic's and a margin. The refused shapes multiply the work by 3 and more a term.
		for (var i = 2; i < work.Count; i++)
		{
			var exponent = Math.Log2((double)(work[i] - work[i - 1]) / Math.Max(1, work[i - 1] - work[i - 2]));

			Assert.True(exponent <= 2.3, $"increment exponent {exponent:F2} ({string.Join(", ", work)})");
		}
	}
}
