using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a reading inside a look leaves marked, left again where the memo answers for it
/// (<c>Machine.Memo.cs</c>, the class "while looking"). A look refused is starved where its body ran
/// out of input, and a rule answered from the memo reads nothing: so beside the bit that says a rule
/// failed inside a look is kept how far its reading got, and an answer writes that again. A rule read
/// under a negative look, which puts the marks back around itself, then under a positive one at the
/// same token, then outside both, has to say of a text cut short what the reader with no memo says:
/// the outcome, the place and the message.
/// </summary>
public sealed class LookMemoMarkTests
{
	const string Lexical =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'c']+\n" +
		"}\n";

	/// <summary>A nest tried two ways a level: under a negative look, under a positive one at the same token, and outside both.</summary>
	const string Thrice =
		Lexical +
		"Start : @string = ?!(Y & '.') & ?=(Y & '!') & y: Y & '!' => @(\"y:\" + y) | ?!(Y & '.') & y: Y & eof => @(\"e:\" + y) | '=' & y: Y & eof => @(\"=\" + y)\n" +
		"Y : @string = '(' & y: Y & '+' & t: T? => @(\"+\" + y + t) | '(' & y: Y & '-' => @(\"-\" + y) | n: Lexical.Name => @(n)\n" +
		"T : @string = '!' & y: Y & '!' => @(\"!\" + y)\n" +
		"parse Start\n";

	/// <summary>The same nest with no value, which the reader reads without building: what it remembers is an end alone.</summary>
	const string ThriceBare =
		Lexical +
		"Start : @string = ?!(Y & '.') & ?=(Y & '!') & Y & '!' => @(\"y\") | ?!(Y & '.') & Y & eof => @(\"e\") | '=' & Y & eof => @(\"=\")\n" +
		"Y = '(' & Y & '+' & T? | '(' & Y & '-' | Lexical.Name\n" +
		"T = '!' & Y & '!'\n" +
		"parse Start\n";

	public static TheoryData<string, string> Shapes()
	{
		var shapes = new TheoryData<string, string>();

		foreach (var name in new[] { nameof(Thrice), nameof(ThriceBare) })
			foreach (var carrier in new[] { "deferred", "immediate", "immediate, may throw" })
				shapes.Add(name, carrier);

		return shapes;
	}

	/// <summary>
	/// Every text of up to six of the shape's tokens, and every prefix of a few nests with each token in turn
	/// replaced by every other: cut short wherever a text can be cut.
	/// </summary>
	[Theory]
	[MemberData(nameof(Shapes))]
	public void A_text_cut_short_is_starved_or_refused_as_with_no_memo(string name, string carrier)
	{
		var grammar = name == nameof(Thrice) ? Thrice : ThriceBare;
		var with    = Compiled(grammar, carrier, memo: true);
		var without = Compiled(grammar, carrier, memo: false);

		string[] tokens = ["(", "+", "-", "a", "!", ".", "="];

		var texts = new HashSet<string>(StringComparer.Ordinal) { "" };
		var level = new List<string> { "" };

		for (var length = 1; length <= 6; length++)
		{
			level = [.. level.SelectMany(text => tokens.Select(token => text.Length == 0 ? token : text + " " + token))];
			texts.UnionWith(level);
		}

		string[] nests =
		[
			"( ( ( ( a + - + ! a ! - !",
			"( ( ( ( a - + - + ! ( a - ! !",
			"( ( ( a + ! ( ( b - + ! + ! a ! - .",
			"= ( ( ( a + - + ! ( a - !",
			"( ( ( ( ( ( a - - - - - -",
		];

		foreach (var deep in nests)
		{
			var words = deep.Split(' ');

			for (var cut = 1; cut <= words.Length; cut++)
				for (var at = 0; at < cut; at++)
					foreach (var token in tokens)
					{
						var changed = words.Take(cut).ToArray();

						changed[at] = token;
						texts.Add(string.Join(" ", changed));
					}
		}

		var outcomes  = new HashSet<string>(StringComparer.Ordinal);
		var differing = new List<string>();

		foreach (var text in texts)
		{
			var one   = Answered(with, text, outcomes);
			var other = Answered(without, text, null);

			if (one != other && differing.Count < 10)
				differing.Add($"'{text}': with {one}, without {other}");
		}

		Assert.True(differing.Count == 0, $"{name}, {carrier}, {texts.Count} texts; first that differ:\n" + string.Join("\n", differing));

		// Or the texts never ran a look out of input, and the marks were not asked for.
		Assert.Contains("Incomplete", outcomes);
		Assert.Contains("NoMatch", outcomes);
	}

	/// <summary>
	/// The memo of the shape is written with the class it is tested for where it is asked for, and only there: a bit
	/// for a failure inside a look, the marks beside it, and a reading inside a look that begins from none.
	/// </summary>
	[Fact]
	public void The_shape_remembers_inside_a_look_with_its_marks()
	{
		var source = Source(Thrice, "immediate", memo: true);

		Assert.Contains("LookFailed(pos", source, StringComparison.Ordinal);
		Assert.Contains("int outOfInput, int looked)", source, StringComparison.Ordinal);
		Assert.Contains("failure.OutOfInput = 0;", source, StringComparison.Ordinal);
		Assert.DoesNotContain("LookFailed(pos", Source(Thrice, "immediate", memo: false), StringComparison.Ordinal);
		Assert.DoesNotContain("LookFailed(pos", Source(Thrice, "immediate", memo: true, looking: false), StringComparison.Ordinal);
	}

	/// <summary>
	/// A trace build says what it entered and left, and an answer from the memo inside a look would be a frame it
	/// never opened: nothing of the class is written into one, on either carrier.
	/// </summary>
	[Theory]
	[InlineData("deferred")]
	[InlineData("immediate")]
	public void A_trace_build_remembers_nothing_inside_a_look(string carrier)
	{
		foreach (var grammar in new[] { Thrice, ThriceBare })
		{
			var traced = Source(grammar, carrier, memo: true, traced: true);

			Assert.Contains("failure.Trace?.Enter(", traced, StringComparison.Ordinal);
			Assert.Contains("MemoFailed(pos", traced, StringComparison.Ordinal);
			Assert.DoesNotContain("LookFailed", traced, StringComparison.Ordinal);
			Assert.DoesNotContain("keptLooked", traced, StringComparison.Ordinal);
			Assert.DoesNotContain("KeptMarks", traced, StringComparison.Ordinal);
		}
	}

	/// <summary>A grammar no look of which reaches its recursion is written as it was: nothing of the class, no word of it.</summary>
	[Fact]
	public void A_grammar_whose_looks_reach_no_recursion_is_written_as_it_was()
	{
		const string apart =
			Lexical +
			"Start : @string = a: A & eof => @(a)\n" +
			"A : @string = '(' & a: A & ')' & ?!'!' => @(a) | n: Lexical.Name & ?=('+' | eof | ')') => @(n) | n: Lexical.Name & '-' => @(n)\n" +
			"parse Start\n";

		var source = Source(apart, "immediate", memo: true);

		Assert.Contains("MemoFailed(pos", source, StringComparison.Ordinal);
		Assert.Contains("failure.Looking++", source, StringComparison.Ordinal);
		Assert.DoesNotContain("LookFailed", source, StringComparison.Ordinal);
		Assert.DoesNotContain("keptLooked", source, StringComparison.Ordinal);
	}

	static string Answered(Type parser, string text, HashSet<string>? outcomes)
	{
		var match = parser.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [text])!;

		object? Read(string member)
		{
			return match.GetType().GetProperty(member)!.GetValue(match);
		}

		outcomes?.Add(Read("Outcome")!.ToString()!);

		return (bool)Read("IsSuccess")!
			? $"ok {Read("Value")}"
			: $"{Read("Outcome")}@{Read("Position")}: {Read("Error")}";
	}

	static readonly Dictionary<(string, string, bool), Type> _compiled = [];

	static Type Compiled(string grammar, string carrier, bool memo)
	{
		lock (_compiled)
		{
			if (!_compiled.TryGetValue((grammar, carrier, memo), out var parser))
				_compiled[(grammar, carrier, memo)] = parser = EmittedCode.Compile(Source(grammar, carrier, memo), "Grammar").GetType("Grammar")!;

			return parser;
		}
	}

	/// <param name="looking">Whether the class "while looking" is asked for; with the memo, where not said.</param>
	static string Source(string grammar, string carrier, bool memo, bool traced = false, bool? looking = null)
	{
		var host = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
			"Host",
			[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("public partial class Grammar { }")],
			EmittedCode.References);

		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName             = "Grammar",
			CSharpScanner         = RoslynCSharpScanner.Instance,
			SymbolResolver        = new RoslynSymbolResolver(host, "Grammar"),
			Lexical               = true,
			Carrier               = carrier == "deferred" ? CarrierKind.Deferred : CarrierKind.Immediate,
			ConstructionsMayThrow = carrier.EndsWith("may throw", StringComparison.Ordinal),
			MemoiseFailures       = memo,
			MemoiseSuccesses      = memo,
			MemoiseWhileLooking   = looking ?? memo,
			Trace                 = traced,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return result.Sources[0].Text;
	}
}
