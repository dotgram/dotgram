using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A recognizer of the host that may succeed without moving, inside a repetition (docs/syntax.md §3.3,
/// §7.2): where the repetition may take more than one turn, a turn it may be the whole of is refused
/// (GRAM4001); marked to read something, or read outside the repetition, it is read alike in every
/// reading.
/// </summary>
/// <remarks>
/// <para>
/// Nothing in the contract asks a recognizer to move when it succeeds. Every turn after one that stood
/// still would stand still the same way, since a recognizer's answer depends only on its arguments
/// and the text, so the loop went round for ever — and, where its turns build values, grew until the
/// machine ran out of memory. A site that may stand is therefore a body that may read nothing, as
/// <c>('a'?)*</c> is; a site marked <c>:+</c> is taken to move, and throws where it does not. What is
/// left of a turn that stands is a repetition in a recovery's synchronization, which is not asked, and
/// a turn there that stood still ends the repetition.
/// </para>
/// <para>
/// Bounded by count and not by a clock: the recognizers count their calls and throw past a bound no
/// input here comes near, so a regression fails at once instead of hanging the run.
/// </para>
/// </remarks>
public sealed class StandingTurnTests
{
	/// <summary>The host: recognizers over a span and over the buffered input view, which count their calls.</summary>
	const string Host = """
		[System.ThreadStatic] static int calls;
		public static void Reset() { calls = 0; }
		static void Count() { if (++calls > 1000) throw new System.InvalidOperationException("A repetition went round without moving."); }
		static bool ToEnd(ParserInput<char> input, ref int p) { Count(); while (input.Peek(p, out _)) p++; return true; }
		static bool ToEnd(ParserInput<byte> input, ref int p) { Count(); while (input.Peek(p, out _)) p++; return true; }
		static bool Nothing(ParserInput<char> input, ref int p) { Count(); return true; }
		static bool Nothing(ParserInput<byte> input, ref int p) { Count(); return true; }
		static bool Half(ParserInput<char> input, ref int p) { Count(); if (input.Peek(p, out var c) && c == 'x') p++; return true; }
		static bool Half(ParserInput<byte> input, ref int p) { Count(); if (input.Peek(p, out var c) && c == (byte)'x') p++; return true; }
		static bool Ex(ParserInput<char> input, ref int p) { Count(); if (input.Peek(p, out var c) && c == 'x') { p++; return true; } return false; }
		static bool Ex(ParserInput<byte> input, ref int p) { Count(); if (input.Peek(p, out var c) && c == (byte)'x') { p++; return true; } return false; }
		""";

	/// <summary>The same recognizers over a span, which have no buffered forms.</summary>
	const string SpanHost = """
		[System.ThreadStatic] static int calls;
		public static void Reset() { calls = 0; }
		static void Count() { if (++calls > 1000) throw new System.InvalidOperationException("A repetition went round without moving."); }
		static bool ToEnd(System.ReadOnlySpan<char> input, ref int p) { Count(); p = input.Length; return true; }
		static bool Nothing(System.ReadOnlySpan<char> input, ref int p) { Count(); return true; }
		static bool Half(System.ReadOnlySpan<char> input, ref int p) { Count(); if (p < input.Length && input[p] == 'x') p++; return true; }
		static bool Ex(System.ReadOnlySpan<char> input, ref int p) { Count(); if (p < input.Length && input[p] == 'x') { p++; return true; } return false; }
		""";

	/// <summary>
	/// The repetitions that went round for ever, or ended at a turn that stood still: each is refused now, at the
	/// repetition, naming the recognizer the turn stands through and not another one in it. As written, spaced by trivia,
	/// as the steps of a left recursion, or through the text a back-reference repeats: wherever the pure twin is refused
	/// (<see cref="A_pure_twin_is_refused"/>).
	/// </summary>
	[Theory]
	[InlineData("T = (@ToEnd)+ & eof",                                  "ToEnd")]
	[InlineData("T = (@ToEnd)* & eof",                                  "ToEnd")]
	[InlineData("E = @ToEnd\nT = E* & eof",                             "ToEnd")]
	[InlineData("T = (@Nothing)* & 'a'",                                "Nothing")]
	[InlineData("T = @{Nothing:*}* & 'a'",                              "Nothing")]
	[InlineData("T = (@Nothing){3,} & 'a'",                             "Nothing")]
	[InlineData("T = (@Nothing){2,4} & 'a'",                            "Nothing")]
	[InlineData("T = (@Nothing){3} & 'a'",                              "Nothing")]
	[InlineData("T = (@Half)+ & eof",                                   "Half")]
	[InlineData("T = ('b' | @Nothing)* & 'a'",                          "Nothing")]
	[InlineData("T = (@Nothing | 'b')* & 'a'",                          "Nothing")]
	[InlineData("T = {(@Nothing | 'b')*} & 'b' & eof",                  "Nothing")]
	[InlineData("T = (@Nothing & 'b'?)* & 'a'",                         "Nothing")]
	[InlineData("T = ((@Half)* & ';')* & eof",                          "Half")]
	[InlineData("E : @int = @Nothing => @(1)\nT : @int = xs: E+ & 'a' => @(xs.Length)", "Nothing")]
	[InlineData("T = $q: \"bb\" & (@Nothing){#q,} & 'a'",               "Nothing")]
	[InlineData("T = $q: \"bb\" & (@Nothing){#q,1} & eof",              "Nothing")]
	[InlineData("T = (?!'a' & @Nothing)+ & eof",                        "Nothing")]
	[InlineData("T = (?='a' & @Nothing)+ & 'a' & eof",                  "Nothing")]
	[InlineData("T = (@Nothing & 'a'?)* recover ';' & eof",             "Nothing")]
	[InlineData("trivia = [' ']*\nE : @int = @Nothing => @(1) | 'a' => @(2)\nT : @int = xs: E* & eof => @(xs.Length)", "Nothing")]
	[InlineData("trivia = [' ']*\nE : @int = @Nothing => @(1) | 'a' => @(2)\nT : @int = xs: (E)* & eof => @(xs.Length)", "Nothing")]
	[InlineData("trivia = [' ']*\nE : @int = @Nothing => @(1) | 'a' => @(2)\nT : @int[] = E* & eof", "Nothing")]
	[InlineData("trivia = [' ']*\nE : @int = @Nothing => @(1) | 'a' => @(2)\nT : @int = xs: E{2,} & eof => @(xs.Length)", "Nothing")]
	[InlineData("trivia = [' ']*\nT = (@Nothing | 'b')* & eof", "Nothing")]
	[InlineData("E = E & (@Nothing | 'b') | 'a'\nT = E & eof", "Nothing")]
	[InlineData("E = E & @Nothing | E & 'b' | 'a'\nT = E & eof", "Nothing")]
	[InlineData("T = E & eof\nE = E & @Half | 'a'", "Half")]
	[InlineData("T = $q: @Nothing & ($q | 'b')* & eof", "Nothing")]
	[InlineData("T = ('x' & @Ws | @M)* & eof", "M")]
	[InlineData("T = ((?='q' & @Ws) & 'x' | @M)* & eof", "M")]
	public void A_repetition_whose_turn_a_recognizer_may_stand_is_refused(string grammar, string hook)
	{
		var result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
		{
			ClassName      = "Probe",
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		var refused = Assert.Single(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal("GRAM4001", refused.Id);
		Assert.Contains($"'@{hook}' succeeds without moving", refused.Message, StringComparison.Ordinal);
		Assert.Contains($"'@{{{hook}:+}}'", refused.Message, StringComparison.Ordinal);
	}

	/// <summary>The pure twins of the spaced, folded and back-referenced rows above, refused before recognizers were.</summary>
	[Theory]
	[InlineData("trivia = [' ']*\nE : @int = 'z'? => @(1) | 'a' => @(2)\nT : @int = xs: E* & eof => @(xs.Length)")]
	[InlineData("E = E & ('z'? | 'b') | 'a'\nT = E & eof")]
	[InlineData("T = $q: ('z'?) & ($q | 'b')* & eof")]
	public void A_pure_twin_is_refused(string grammar)
	{
		var result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
		{
			ClassName      = "Probe",
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		Assert.Contains(result.Diagnostics, static one => one.Id == "GRAM4001");
	}

	/// <summary>
	/// What is not refused: a repetition bounded at one turn, which may read nothing (§3.3), and a repetition in a recovery's
	/// synchronization, which is not asked (§8.2).
	/// </summary>
	[Theory]
	[InlineData("T = (@Nothing)? & 'a'")]
	[InlineData("T = (@Nothing | 'b'){0,1} & 'a'")]
	[InlineData("T = (@Nothing | 'b'){1} & 'a'")]
	[InlineData("T = ('a')* recover ((@Nothing)+ & ';') & eof")]
	public void A_bounded_turn_or_a_synchronization_is_not_refused(string grammar)
	{
		var result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
		{
			ClassName      = "Probe",
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);
	}

	static readonly (string Name, string Grammar, string Inputs)[] Table =
	[
		// The same repetitions, written so that every turn moves: the site marked to read something.
		("plus",       "T = @{Ex:+}+ & eof",             "|x|xx|xy"),
		("star",       "T = @{Ex:+}* & eof",             "|x|xx|xy"),
		("rule",       "E = @Ex:+\nT = E* & eof",        "|x|xx|xy"),
		("least",      "T = @{Ex:+}{3,} & 'a'",          "|xxa|xxxa|xxxxa"),
		("bounded",    "T = @{Ex:+}{2,4} & 'a'",         "|xa|xxa|xxxxa|xxxxxa"),

		// Or the recognizer that may stand read outside the repetition, before it and after each turn.
		("before",     "T = @Nothing & ('b' & @Nothing)* & 'a'", "|a|ba|bba|bb"),
		("braced",     "T = {@Nothing & ('b' & @Nothing)*} & 'b' & eof", "|b|bb"),
		("half",       "T = @Half & (';' & @Half)* & eof", "|x|;|x;xx|x;y"),

		// Values: a value for every turn.
		("values",     "E : @int = @Ex:+ => @(1)\nT : @int = xs: E+ & 'a' => @(xs.Length)", "|a|xa|xxa"),
		("counted",    "E : @int = @Ex:+ => @(1)\nT : @int = xs: E* & eof => @(xs.Length)", "|x|xx|xy"),

		// A count by a length: the turns owed are read where the count is reached.
		("length",     "T = $q: \"bb\" & @{Ex:+}{#q,} & 'a'", "|bba|bbxxa|bbxxxa|bbxa"),
		("lengths",    "E : @int = @Ex:+ => @(1)\nT : @int = $q: \"bb\" & xs: E{#q,} & eof => @(xs.Length)", "|bb|bbxx|bbxxx"),
		("exact",      "T = $q: \"bb\" & @{Ex:+}{#q} & eof", "|bb|bbxx|bbxxx"),

		// A recognizer met only in a recovery's synchronization, which is not asked: a turn of it that stands still
		// ends the repetition.
		("sync",       "T = 'a'* recover ((@Nothing)+ & ';') & eof", "|x;|a|ax;|x"),

		// A lookahead in the turn.
		("notahead",   "T = (?!'a' & @Ex:+)+ & eof",    "|x|xx|xa"),
		("lookedfor",  "T = (?='x' & @Ex:+)+ & 'a' & eof", "|a|xa|xxa"),
	];

	public static TheoryData<string, string, string> Rows()
	{
		var rows = new TheoryData<string, string, string>();

		foreach (var (name, grammar, inputs) in Table)
			rows.Add(name, grammar, inputs);

		return rows;
	}

	/// <summary>
	/// Every reading answers within the bound, and all of them answer alike: the outcome, where the
	/// parse stopped and the value (§7.5).
	/// </summary>
	[Theory]
	[MemberData(nameof(Rows))]
	public void Every_reading_answers_alike(string name, string grammar, string inputs)
	{
		var answers = new List<(string Reading, string Input, string Answer)>();

		foreach (var direct in new[] { true, false })
		foreach (var tape in new[] { false, true })
		{
			var reading = (direct ? "direct" : "engine") + (tape ? "/tape" : "/immediate");
			var view    = Build(grammar, Host, direct, tape, buffered: true);
			var span    = Build(grammar, SpanHost, direct, tape, buffered: false);

			foreach (var input in inputs.Split('|'))
			{
				answers.Add((reading + "/span", input, Answer(span, input, typeof(string))));
				answers.Add((reading + "/view", input, Answer(view, input, typeof(string))));
				answers.Add((reading + "/reader", input, Answer(view, input, typeof(TextReader))));
				answers.Add((reading + "/bytes", input, Answer(view, input, typeof(Stream))));
			}
		}

		foreach (var input in answers.Select(static one => one.Input).Distinct())
		{
			var all = answers.Where(one => one.Input == input && one.Answer != "none").ToArray();

			Assert.True(
				all.All(one => one.Answer == all[0].Answer),
				$"{name} on \"{input}\":\n" + string.Join("\n", all.Select(static one => $"  {one.Reading}: {one.Answer}")));
		}
	}

	/// <summary>What the rows answer, so that agreeing on a wrong answer is not passing.</summary>
	[Theory]
	[InlineData("plus",    "",      "no@0")]
	[InlineData("plus",    "xx",    "ok@2")]
	[InlineData("plus",    "xy",    "no@1")]
	[InlineData("star",    "",      "ok@0")]
	[InlineData("star",    "xx",    "ok@2")]
	[InlineData("rule",    "x",     "ok@1")]
	[InlineData("least",   "xxxa",  "ok@4")]
	[InlineData("least",   "xxa",   "no@2")]
	[InlineData("bounded", "xxa",   "ok@3")]
	[InlineData("bounded", "xxxxa", "ok@5")]
	[InlineData("before",  "bba",   "ok@3")]
	[InlineData("before",  "a",     "ok@1")]
	[InlineData("braced",  "b",     "no@1")]
	[InlineData("half",    "x;x",   "ok@3")]
	[InlineData("half",    "x;xx",  "no@3")]
	[InlineData("values",  "xxa",   "ok@3 2")]
	[InlineData("counted", "",      "ok@0 0")]
	[InlineData("counted", "xx",    "ok@2 2")]
	[InlineData("length",  "bbxxa", "ok@5")]
	[InlineData("lengths", "bbxxx", "ok@5 3")]
	[InlineData("exact",   "bbxx",  "ok@4")]
	[InlineData("exact",   "bbxxx", "no@4")]
	[InlineData("sync",    "x;",    "ok@2")]
	[InlineData("notahead",  "xx",  "ok@2")]
	[InlineData("lookedfor", "xxa", "ok@3")]
	public void The_answers_are_the_rule_s(string name, string input, string expected)
	{
		var grammar = Table.Single(row => row.Name == name).Grammar;

		foreach (var direct in new[] { true, false })
			Assert.Equal(expected, Trim(Answer(Build(grammar, SpanHost, direct, tape: false, buffered: false), input, typeof(string))));

		// The value where the row says one, which only the rows that count their turns do.
		string Trim(string answer)
		{
			return expected.Contains(' ', StringComparison.Ordinal) ? answer : answer.Split(' ')[0];
		}
	}

	/// <summary>The segments of a grammar that names <c>eos</c>, read through a repetition of a marked site.</summary>
	[Theory]
	[InlineData("T : @int = @{Ex:+}* & eos & eof => @(0)", new[] { "xx" }, "ok@3 0")]
	[InlineData("T : @int = @{Ex:+}* & eos & eof => @(0)", new[] { "" }, "ok@1 0")]
	[InlineData("T : @int = (@{Ex:+}* & eos)* & eof => @(0)", new[] { "x", "", "xx" }, "ok@6 0")]
	[InlineData("T : @int = @{Ex:+}+ & eos & eof => @(0)", new[] { "a" }, "no@0")]
	[InlineData("E : @int = @Ex:+ => @(1)\nT : @int = xs: E* & eos & eof => @(xs.Length)", new[] { "xx" }, "ok@3 2")]
	public void A_segment_is_read_through_a_repetition_of_a_marked_site(string grammar, string[] segments, string expected)
	{
		foreach (var direct in new[] { true, false })
		{
			var parser = Build(grammar, SpanHost, direct, tape: false, buffered: false);

			Reset(parser);

			var match = parser.GetType("Probe")!.GetMethod("TryParseT", [typeof(IReadOnlyList<string>)])!.Invoke(null, [segments])!;

			Assert.Equal(expected, expected.Contains(' ', StringComparison.Ordinal) ? Said(match) : Said(match).Split(' ')[0]);
		}
	}

	/// <summary>A repetition marked <c>recover</c> over a recognizer read outside its turns, and over a marked one.</summary>
	[Theory]
	[InlineData("T = @Nothing & ('a' & @Nothing)* recover ';' & eof", "", "ok@0")]
	[InlineData("T = @Nothing & ('a' & @Nothing)* recover ';' & eof", "aa", "ok@2")]
	[InlineData("T = @Nothing & ('a' & @Nothing)* recover ';' & eof", "ab;a", "ok@4")]
	[InlineData("T = (@Ex:+ & ?!'z')* recover ';' & eof", "xx", "ok@2")]
	[InlineData("T = (@Ex:+ & ?!'z')* recover ';' & eof", "xxz;x", "ok@5")]
	[InlineData("T = (@Ex:+ & ?!'z')* recover ';' & eof", "xxy", "ok@3")]
	public void A_recovering_repetition_reads_a_recognizer_that_moves(string grammar, string input, string expected)
	{
		foreach (var direct in new[] { true, false })
		{
			var parser = Build(grammar, SpanHost, direct, tape: false, buffered: false);

			Assert.Equal(expected, Answer(parser, input, typeof(string)).Split(' ')[0]);
		}
	}

	[Fact]
	public void A_search_for_a_repetition_of_a_marked_site_finds_each_occurrence()
	{
		foreach (var direct in new[] { true, false })
		{
			var parser = Build("T = @{Ex:+}* & 'a'\nfind T", SpanHost, direct, tape: false, buffered: false, publish: false);

			Reset(parser);

			Assert.Equal([0L, 3L], EmittedCode.FoundAt(parser, "Probe", "FindT", "xaya"));
		}
	}

	static Assembly Build(string grammar, string host, bool direct, bool tape, bool buffered, bool publish = true)
	{
		var result = GramCompiler.Compile(grammar + (publish ? "\nparse T" : ""), new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = direct,
			Carrier        = tape ? CarrierKind.Deferred : CarrierKind.Auto,
			BufferedInput  = buffered,
			BufferedBytes  = buffered,
			SymbolResolver = buffered ? ViewResolver.Instance : PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics.Where(static one => one.Id != GramCompiler.BufferedUnsupported));

		return EmittedCode.Compile(
			result.Sources[0].Text, className: "Probe", declarationMembers: host,
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	/// <summary>Says every recognizer reads the input view, as the host's overloads over <c>ParserInput</c> do.</summary>
	internal sealed class ViewResolver : ISymbolResolver
	{
		public static readonly ViewResolver Instance = new();

		static readonly PermissiveSymbolResolver Permissive = PermissiveSymbolResolver.Instance;

		public bool TypeExists(string qualifiedName)
		{
			return Permissive.TypeExists(qualifiedName);
		}

		public bool IsAssignable(string from, string to)
		{
			return Permissive.IsAssignable(from, to);
		}

		public bool TryResolveConstructors(string qualifiedName, out IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
		{
			return Permissive.TryResolveConstructors(qualifiedName, out constructors);
		}

		public bool TryResolveSettableProperties(string qualifiedName, out IReadOnlyList<ObjectMember> properties)
		{
			return Permissive.TryResolveSettableProperties(qualifiedName, out properties);
		}

		public ExternalValueResolution TryResolveExternalValue(string methodName, string? against, out string? valueType)
		{
			return Permissive.TryResolveExternalValue(methodName, against, out valueType);
		}

		public ExternalMethodResolution ResolveExternalMethod(string methodName, ExternalMethodRole role)
		{
			return role == ExternalMethodRole.Recognizer ? ExternalMethodResolution.FoundInput : Permissive.ResolveExternalMethod(methodName, role);
		}

		public bool Rewinds(string qualifiedName)
		{
			return Permissive.Rewinds(qualifiedName);
		}

		public bool IsReferenceType(string qualifiedName)
		{
			return Permissive.IsReferenceType(qualifiedName);
		}

		public bool IsNullable(string qualifiedName)
		{
			return Permissive.IsNullable(qualifiedName);
		}
	}

	static void Reset(Assembly parser)
	{
		parser.GetType("Probe")!.GetMethod("Reset")!.Invoke(null, null);
	}

	/// <summary>The outcome, where it stopped and the value, read from what the form of <paramref name="over"/> answered.</summary>
	/// <remarks>"none" where the form is not offered: a grammar that tracks lines reads no bytes.</remarks>
	static string Answer(Assembly parser, string input, Type over)
	{
		Reset(parser);

		var type   = parser.GetType("Probe")!;
		var bytes  = Encoding.ASCII.GetBytes(input);
		var method = over == typeof(string)
			? type.GetMethod("TryParseT", [typeof(string)])
			: type.GetMethod("TryParseT", [over, typeof(int?), typeof(int?)]);

		if (method is null)
			return "none";

		var match = over == typeof(string)
			? method.Invoke(null, [input])!
			: method.Invoke(null, [over == typeof(Stream) ? new MemoryStream(bytes) : new StringReader(input), 1, 1 << 16])!;

		return Said(match);
	}

	static string Said(object match)
	{
		object? Read(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return (bool)Read("IsSuccess")!
			? $"ok@{(long)Read("Position")! + (int)Read("Length")!}" + (Read("Value") is int count ? $" {count}" : "")
			: $"no@{Read("Position")} {Read("Outcome")}";
	}
}
