using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A recognizer of the host whose site marks its read length (docs/syntax.md §3.3, §7.2): <c>@Op:+</c> reads at
/// least one item on every success, <c>@{Op:+}+</c> repeats such a hook, and <c>@{Op:*}</c> says aloud that it may
/// read nothing. The analyses that let a hook stand take the mark at its word, and every call holds the hook to it.
/// </summary>
public sealed class HookReadLengthTests
{
	// ── The parser ──────────────────────────────────────────────────────────────

	static string Dump(string source)
	{
		var parsed = GramParser.Parse(GramLexer.Tokenize(source, RoslynCSharpScanner.Instance));

		Assert.Empty(parsed.Diagnostics);

		return parsed.ToString();
	}

	static string[] Told(string source)
	{
		var parsed = GramParser.Parse(GramLexer.Tokenize(source, RoslynCSharpScanner.Instance));

		return [.. parsed.Diagnostics.Select(one => $"{one.Id} {source.Substring(one.Position, Math.Min(one.Length, source.Length - one.Position))}")];
	}

	[Theory]
	[InlineData("A = @Op:+",                   "Reference (C#) \"Op\" :+")]
	[InlineData("A = @Op:+ & 'x'",             "Reference (C#) \"Op\" :+")]
	[InlineData("A = o: @Op:+",                "Reference (C#) \"Op\" :+")]
	[InlineData("A = @Make<int>:+",            "Reference (C#) \"Make\" :+")]
	[InlineData("A = @Ns.Op:+",                "Reference (C#) \"Ns.Op\" :+")]
	[InlineData("A = @{Op:+}",                 "Reference (C#) \"Op\" :+")]
	[InlineData("A = @{Op:+}+",                "Reference (C#) \"Op\" :+")]
	[InlineData("A = @{Op:+}{2,3}",            "Reference (C#) \"Op\" :+")]
	[InlineData("A = @{Make<int>:+}*",         "Reference (C#) \"Make\" :+")]
	[InlineData("A = when B is @Op:+ & 'a'\nB = 'b'", "Reference (C#) \"Op\" :+")]
	public void A_mark_is_read_after_a_hook(string source, string marked)
	{
		Assert.Contains(marked, Dump(source), StringComparison.Ordinal);
	}

	/// <summary><c>@{Op:*}</c> is the default said aloud: the same hook, repeated or not, with nothing marked on it.</summary>
	[Theory]
	[InlineData("A = @{Op:*}",    "A = @Op")]
	[InlineData("A = @{Op:*}+",   "A = @Op+")]
	[InlineData("A = @{Op:*}?",   "A = @Op?")]
	[InlineData("A = @{Op:*}{3}", "A = @Op{3}")]
	public void A_braced_star_is_the_default(string source, string same)
	{
		Assert.Equal(Dump(same), Dump(source));
		Assert.DoesNotContain(":+", Dump(source), StringComparison.Ordinal);
	}

	/// <summary>The repetition of a braced mark stands outside the braces, as after any operand.</summary>
	[Fact]
	public void A_braced_mark_is_repeated_as_an_operand()
	{
		var dump = Dump("A = @{Op:+}+");

		Assert.True(
			dump.IndexOf("OneOrMore", StringComparison.Ordinal) is >= 0 and var quantifier &&
			quantifier < dump.IndexOf("Reference (C#)", StringComparison.Ordinal),
			dump);
	}

	/// <summary>
	/// The colon of a publication's type after a hook is no mark: a type never begins with a glyph a mark does.
	/// </summary>
	[Fact]
	public void A_publication_keeps_its_type_after_a_hook()
	{
		// Without 'as' an expression is refused for want of a name, as it always was, and not for a mark.
		Assert.Equal(["GRAM2007 @Ident : @string"], Told("A = 'a'\nparse @Ident : @string"));
		Assert.Empty(Told("A = 'a'\nparse @Ident as N : @string"));
		Assert.Empty(Told("A = 'a'\nparse @Ident:+ as N : @string"));
		Assert.Contains("Reference (C#) \"Ident\" :+", Dump("A = 'a'\nparse @Ident:+ as N : @string"), StringComparison.Ordinal);
		Assert.DoesNotContain(":+", Dump("A = 'a'\nparse @Ident as N : @string"), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("A = @Op:++",            "GRAM2027 +")]
	[InlineData("A = @Op:+*",            "GRAM2027 *")]
	[InlineData("A = @Op:+?",            "GRAM2027 ?")]
	[InlineData("A = @Op:+{2}",          "GRAM2027 {")]
	[InlineData("A = @Op:*",             "GRAM2027 :*")]
	[InlineData("A = @Op:{3}",           "GRAM2027 :{3}")]
	[InlineData("A = @{Op:{3}}",         "GRAM2027 :{3}")]
	[InlineData("A = @Op:?",             "GRAM2027 :?")]
	[InlineData("A = @{Op}",             "GRAM2027 @{Op}")]
	[InlineData("A = @{Op}+",            "GRAM2027 @{Op}")]
	[InlineData("A = @{ x = 1; }",       "GRAM2027 @{")]
	[InlineData("A = [@Op:+]",           "GRAM2027 @Op:+")]
	[InlineData("A = 'a' => @Op:+",      "GRAM2027 @Op:+")]
	public void A_malformed_or_misplaced_mark_is_told(string source, string told)
	{
		Assert.Equal([told], Told(source));
	}

	[Fact]
	public void A_repeated_mark_is_told_how_to_write_it()
	{
		var said = Assert.Single(GramParser.Parse(GramLexer.Tokenize("A = @Op:++")).Diagnostics);

		Assert.Contains("'@{Op:+}+'", said.Message, StringComparison.Ordinal);
		Assert.Contains("'@{Op:*}'", Assert.Single(GramParser.Parse(GramLexer.Tokenize("A = @Op:*")).Diagnostics).Message, StringComparison.Ordinal);
		Assert.Contains("'@{Op:*}'", Assert.Single(GramParser.Parse(GramLexer.Tokenize("A = @{Op}")).Diagnostics).Message, StringComparison.Ordinal);
	}

	// ── The analysis ────────────────────────────────────────────────────────────

	static GramCompilation Compile(string grammar, ISymbolResolver? resolver = null, bool direct = true, bool lexical = false)
	{
		return GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = direct,
			Lexical        = lexical,
			SymbolResolver = resolver ?? PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});
	}

	/// <summary>
	/// A site that stands still on the cycle where another site of the same hook is marked: told that the other is, and
	/// how to mark this one — once, in the fixes, not again after them.
	/// </summary>
	[Theory]
	[InlineData("T = E & eof\nE = ['0'..'9'] | @Op:+ & E & F\nF = 'x' | @Op & F & F\nparse T")]
	[InlineData("T = E & eof | U & eof\nE = 'n' | @Op & E & E\nU = @Op:+ & 'x'\nparse T")]
	public void An_unmarked_site_on_a_cycle_is_told_of_a_marked_one(string grammar)
	{
		var result  = Compile(grammar);
		var refused = Assert.Single(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal("GRAM5021", refused.Id);
		Assert.Contains("@Op always reads something, as another site of the grammar marks it to, say so at this site too, '@Op:+'", refused.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("is marked to read something at another site", refused.Message, StringComparison.Ordinal);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(refused.Message, "'@Op:\\+'"));
	}

	/// <summary>
	/// A prefix that may stand through one hook and not through the other, marked one: the rewrite asks only the one
	/// that may stand whether it stood, and the marked one is read and held to its mark.
	/// </summary>
	[Fact]
	public void The_rewrite_never_asks_a_marked_site_whether_it_stood()
	{
		var result = Compile("T = E & eof\nE = ['0'..'9'] | (@Op:+ | @Ws) & E & '+'\nparse T");

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var text = string.Concat(result.Sources.Select(static one => one.Text));

		// Ws is asked whether it stood, from a copy of the position; Op is read and held to its mark.
		Assert.Contains("is var still", text, StringComparison.Ordinal);
		Assert.Contains("against its mark ':+'", text, StringComparison.Ordinal);
	}

	/// <summary>A grammar with no mark is generated exactly as it was: nothing of the check is written.</summary>
	[Fact]
	public void An_unmarked_grammar_writes_no_check()
	{
		var text = string.Concat(Compile("T = @Op & 'a'\nparse T").Sources.Select(static one => one.Text));

		Assert.DoesNotContain("against its mark", text, StringComparison.Ordinal);
		Assert.Equal(text, string.Concat(Compile("T = @{Op:*} & 'a'\nparse T").Sources.Select(static one => one.Text)));
	}

	// ── At run time ─────────────────────────────────────────────────────────────

	/// <summary>Op reads a '~'; Lie says yes and reads nothing; the valued ones hand back how far they read.</summary>
	const string SpanHost = """
		static bool Op(System.ReadOnlySpan<char> input, ref int p) { if (p < input.Length && input[p] == '~') { p++; return true; } return false; }
		static bool Lie(System.ReadOnlySpan<char> input, ref int p) { return true; }
		static bool Count(System.ReadOnlySpan<char> input, ref int p, out int value) { var s = p; while (p < input.Length && input[p] == '~') p++; value = p - s; return p > s; }
		static bool LieCount(System.ReadOnlySpan<char> input, ref int p, out int value) { value = 7; return true; }
		""";

	const string ViewHost = """
		static bool Op(ParserInput<char> input, ref int p) { if (input.Peek(p, out var c) && c == '~') { p++; return true; } return false; }
		static bool Op(ParserInput<byte> input, ref int p) { if (input.Peek(p, out var c) && c == (byte)'~') { p++; return true; } return false; }
		static bool Lie(ParserInput<char> input, ref int p) { return true; }
		static bool Lie(ParserInput<byte> input, ref int p) { return true; }
		static bool Count(ParserInput<char> input, ref int p, out int value) { var s = p; while (input.Peek(p, out var c) && c == '~') p++; value = p - s; return p > s; }
		static bool Count(ParserInput<byte> input, ref int p, out int value) { var s = p; while (input.Peek(p, out var c) && c == (byte)'~') p++; value = p - s; return p > s; }
		static bool LieCount(ParserInput<char> input, ref int p, out int value) { value = 7; return true; }
		static bool LieCount(ParserInput<byte> input, ref int p, out int value) { value = 7; return true; }
		""";

	static Assembly Build(string grammar, string host, bool direct, bool tape, bool buffered, ISymbolResolver? resolver = null)
	{
		return Build(grammar + "\nparse T", host, direct, tape, buffered, trace: false, resolver, out _);
	}

	/// <summary>
	/// The grammar, publications included, built for methods or for the engine: the engine with nothing lowered to the
	/// flat machine, so that it is the engine that is held to the mark. <paramref name="unbuffered"/> is whether the
	/// generator said it gives some publication no reader (GRAM5001).
	/// </summary>
	static Assembly Build(
		string grammar, string host, bool direct, bool tape, bool buffered, bool trace, ISymbolResolver? resolver, out bool unbuffered)
	{
		var options = new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = direct,
			Carrier        = tape ? CarrierKind.Deferred : CarrierKind.Auto,
			Trace          = trace,
			BufferedInput  = buffered,
			BufferedBytes  = buffered,
			SymbolResolver = resolver ?? (buffered ? StandingTurnTests.ViewResolver.Instance : PermissiveSymbolResolver.Instance),
			CSharpScanner  = RoslynCSharpScanner.Instance,
		};

		var result = MachineAxis.Compile(grammar, options, lowers: direct);

		unbuffered = result.Diagnostics.Any(static one => one.Id == GramCompiler.BufferedUnsupported);

		EmittedCode.Quiet(result.Diagnostics.Where(static one => one.Id != GramCompiler.BufferedUnsupported));

		return EmittedCode.Compile(
			result.Sources[0].Text, className: "Probe", declarationMembers: host,
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	/// <summary>What a form answered: "ok@end", "no@position", or the message of what it threw.</summary>
	static string Answer(Assembly parser, string input, Type over)
	{
		var type   = parser.GetType("Probe")!;
		var method = over == typeof(string)
			? type.GetMethod("TryParseT", [typeof(string)])
			: type.GetMethod("TryParseT", [over, typeof(int?), typeof(int?)]);

		if (method is null)
			return "none";

		object match;

		try
		{
			match = over == typeof(string)
				? method.Invoke(null, [input])!
				: method.Invoke(null, [over == typeof(Stream) ? new MemoryStream(Encoding.ASCII.GetBytes(input)) : new StringReader(input), 1, 1 << 16])!;
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is InvalidOperationException broken)
		{
			return "threw " + broken.Message;
		}

		object? Read(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return (bool)Read("IsSuccess")!
			? $"ok@{(long)Read("Position")! + (int)Read("Length")!}" + (Read("Value") is int value ? $" {value}" : "")
			: $"no@{Read("Position")}";
	}

	/// <summary>Every reading gives one answer to each input, and the answer is the one expected.</summary>
	[Theory]
	[InlineData("T = @Op:+ & 'a'",           "~a",   "ok@2")]
	[InlineData("T = @Op:+ & 'a'",           "a",    "no@0")]
	[InlineData("T = @Lie:+ & 'a'",          "a",    "threw @Lie read 0 items, against its mark ':+'")]
	[InlineData("T = @{Op:+}+ & eof",        "~~~",  "ok@3")]
	[InlineData("T = @{Lie:+}* & eof",       "",     "threw @Lie read 0 items, against its mark ':+'")]
	[InlineData("T = ('b' | @Lie:+) & eof",  "b",    "ok@1")]
	[InlineData("T = ('b' | @Lie:+) & eof",  "c",    "threw @Lie read 0 items, against its mark ':+'")]
	[InlineData("T = @{Lie:*} & 'a'",        "a",    "ok@1")]
	public void A_broken_mark_throws_in_every_reading(string grammar, string input, string expected)
	{
		var answers = new List<(string Reading, string Answer)>();

		foreach (var direct in new[] { true, false })
		foreach (var tape in new[] { false, true })
		{
			var reading = (direct ? "direct" : "engine") + (tape ? "/tape" : "/immediate");
			var span    = Build(grammar, SpanHost, direct, tape, buffered: false);
			var view    = Build(grammar + "\nparse T", ViewHost, direct, tape, buffered: true, trace: false, null, out var unbuffered);

			answers.Add((reading + "/span", Answer(span, input, typeof(string))));
			answers.Add((reading + "/view", Answer(view, input, typeof(string))));

			// Read over a reader and a stream unless the build said it gives the publication no reader (GRAM5001): a
			// form missing where nothing said so answers "none", which is no answer expected.
			if (unbuffered)
				continue;

			answers.Add((reading + "/reader", Answer(view, input, typeof(TextReader))));
			answers.Add((reading + "/bytes", Answer(view, input, typeof(Stream))));
		}

		Assert.True(
			answers.All(one => one.Answer == expected),
			$"{grammar} on \"{input}\":\n" + string.Join("\n", answers.Select(static one => $"  {one.Reading}: {one.Answer}")));
	}

	/// <summary>
	/// The readings the theory above does not ask: a <c>find</c>, a form that begins where it is told, a trace build, a
	/// yield over a string, a reader and a stream, a grammar that reads segments, and a cycle of Polish notation that a
	/// lying hook would otherwise enter without end. Each throws the same words, by methods and by the engine, on both
	/// carriers.
	/// </summary>
	[Theory]
	[InlineData("find",       "T = @Lie:+ & 'a'\nfind T")]
	[InlineData("positional", "T = @Lie:+ & 'a'\npositional parse T")]
	[InlineData("traced",     "T = @Lie:+ & 'a'\nparse T")]
	[InlineData("yield",      "T : @int = @Lie:+ & 'a' => @(1)\nTs : @int[] = T*\nparse Ts as Each yield")]
	[InlineData("reader",     "T : @int = @Lie:+ & 'a' => @(1)\nTs : @int[] = T*\nparse Ts as Each stream yield")]
	[InlineData("bytes",      "T : @int = @Lie:+ & 'a' => @(1)\nTs : @int[] = T*\nparse Ts as Each stream bytes yield")]
	[InlineData("segments",   "T : @int = @Lie:+ & 'a' & eos => @(1)\nTs : @int[] = T*\nparse Ts")]
	[InlineData("polish",     "T = E & eof\nE = ['0'..'9'] | @Lie:+ & E & E\nparse T")]
	public void A_broken_mark_throws_in_the_other_readings(string reading, string grammar)
	{
		const string expected = "threw @Lie read 0 items, against its mark ':+'";

		var answers = new List<string>();

		foreach (var direct in new[] { true, false })
		foreach (var tape in new[] { false, true })
		{
			var buffered = reading is "reader" or "bytes";
			var parser   = Build(grammar, buffered ? ViewHost : SpanHost, direct, tape, buffered, trace: reading == "traced", null, out _);
			var type     = parser.GetType("Probe")!;

			object? Read()
			{
				return reading switch
				{
					"find"       => type.GetMethod("FindT", [typeof(string)])!.Invoke(null, ["xa"]),
					"positional" => type.GetMethod("TryParseT", [typeof(string), typeof(int)])!.Invoke(null, ["xa", 1]),
					"yield"      => type.GetMethod("Each", [typeof(string)])!.Invoke(null, ["a"]),
					"reader"     => type.GetMethod("Each", [typeof(TextReader), typeof(int?), typeof(int?)])!.Invoke(null, [new StringReader("a"), 1, 1 << 16]),
					"bytes"      => type.GetMethod("Each", [typeof(Stream), typeof(int?), typeof(int?)])!.Invoke(null, [new MemoryStream("a"u8.ToArray()), 1, 1 << 16]),
					"segments"   => type.GetMethod("TryParseTs", [typeof(IReadOnlyList<string>)])!.Invoke(null, [new[] { "a" }]),
					_            => type.GetMethod("TryParseT", [typeof(string)])!.Invoke(null, ["x"]),
				};
			}

			string answer;

			try
			{
				var read = Read();

				// A lazy form reads when it is walked.
				if (read is System.Collections.IEnumerable walked)
					_ = walked.Cast<object?>().Count();

				answer = "read";
			}
			catch (TargetInvocationException thrown) when (thrown.InnerException is InvalidOperationException broken)
			{
				answer = "threw " + broken.Message;
			}
			catch (InvalidOperationException broken)
			{
				answer = "threw " + broken.Message;
			}

			answers.Add($"{(direct ? "direct" : "engine")}/{(tape ? "tape" : "immediate")}: {answer}");
		}

		Assert.True(answers.All(static one => one.EndsWith(expected, StringComparison.Ordinal)), $"{reading}:\n  " + string.Join("\n  ", answers));
	}

	/// <summary>A hook with a value of its own, read again for the value under the same mark.</summary>
	[Theory]
	[InlineData("T : @int = v: @Count:+ & eof => @(v)",    "~~",  "ok@2 2")]
	[InlineData("T : @int = v: @LieCount:+ & eof => @(v)", "",    "threw @LieCount read 0 items, against its mark ':+'")]
	[InlineData("T : @int = v: @LieCount & eof => @(v)",   "",    "ok@0 7")]
	public void A_valued_hook_is_held_to_its_mark(string grammar, string input, string expected)
	{
		foreach (var direct in new[] { true, false })
		foreach (var tape in new[] { false, true })
		{
			var reading = (direct ? "direct" : "engine") + (tape ? "/tape" : "/immediate");
			var view    = Build(grammar, ViewHost, direct, tape, buffered: true, ValuedResolver.View);

			Assert.Equal(expected, Answer(Build(grammar, SpanHost, direct, tape, buffered: false, ValuedResolver.Instance), input, typeof(string)));
			Assert.Equal((reading, expected), (reading, Answer(view, input, typeof(string))));
			Assert.Equal((reading, expected), (reading, Answer(view, input, typeof(TextReader))));
			Assert.Equal((reading, expected), (reading, Answer(view, input, typeof(Stream))));
		}
	}

	/// <summary>A terminal the host measures, alone or after a beginning the lexer reads, held to its mark.</summary>
	[Theory]
	[InlineData("Blob = @ReadBlob:+",       "ab <x> cd", "ok")]
	[InlineData("Blob = @ReadBlob:+",       "ab ! cd",   "threw @ReadBlob read 0 items, against its mark ':+'")]
	[InlineData("Blob = @ReadBlob",         "ab ! cd",   "no")]
	[InlineData("Blob = '<' & @ReadBlob:+", "ab <x> cd", "ok")]
	[InlineData("Blob = '<' & @ReadBlob:+", "ab <! cd",  "threw @ReadBlob read 0 items, against its mark ':+'")]
	[InlineData("Blob = '<' & @ReadBlob",   "ab <! cd",  "no")]
	public void A_lexical_terminal_is_held_to_its_mark(string blob, string input, string expected)
	{
		var grammar = $$"""
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name = ['a'..'z']+
				{{blob}}
			}

			Start = Name & Blob & Name
			parse Start
			""";

		// By methods and by the engine: the lexer is the same, and what reads its tokens is not.
		foreach (var direct in new[] { true, false })
			Assert.Equal((direct, expected), (direct, LexicalAnswer(grammar, direct, input)));
	}

	static string LexicalAnswer(string grammar, bool direct, string input)
	{
		var options = new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = direct,
			Lexical        = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		};

		var result = MachineAxis.Compile(grammar, options, lowers: direct);

		EmittedCode.Quiet(result.Diagnostics, GramCompiler.Unanchored);

		var text = Assert.Single(result.Sources).Text;

		Assert.Contains("Tokenize_DotGram(", text, StringComparison.Ordinal);

		if (!direct)
			Assert.Equal(["engine"], MachineAxis.Machines(result));

		// Reads to the next '>' where there is one before a space, and says yes reading nothing at a '!'.
		var parser = EmittedCode.Compile(text, className: "Probe", declarationMembers: """
			static bool ReadBlob(global::System.ReadOnlySpan<char> text, ref int pos)
			{
				if (pos < text.Length && text[pos] == '!')
					return true;

				for (var p = pos; p < text.Length && text[p] != ' '; p++)
					if (text[p] == '>')
					{
						pos = p + 1;

						return true;
					}

				return false;
			}
			""");

		try
		{
			return EmittedCode.Match(parser, "Probe", "TryParseStart", input).IsSuccess ? "ok" : "no";
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is InvalidOperationException broken)
		{
			return "threw " + broken.Message;
		}
	}

	/// <summary>The Polish notation of a host operator table, which the mark lets compile as it did in 0.3.0.</summary>
	[Theory]
	[InlineData("@Op:+")]
	[InlineData("@{Op:+}")]
	public void Polish_notation_over_a_marked_hook_compiles_and_reads(string op)
	{
		var grammar = $"T : @string = e: E & eof => @(e)\nE : @string = n: ['0'..'9'] => @(n.ToString())\n" +
			$"    | {op} & l: E & r: E => @(\"(\" + l + \" \" + r + \")\")";

		foreach (var direct in new[] { true, false })
		{
			var parser = Build(grammar, SpanHost, direct, tape: false, buffered: false);
			var type   = parser.GetType("Probe")!;
			var match  = type.GetMethod("TryParseT", [typeof(string)])!.Invoke(null, ["~1~23"])!;

			Assert.Equal("(1 (2 3))", match.GetType().GetProperty("Value")!.GetValue(match));
			Assert.Equal("ok@1", Answer(parser, "1", typeof(string)).Split(' ')[0]);
			Assert.Equal("no@2", Answer(parser, "~1", typeof(string)));
		}
	}

	/// <summary>
	/// Says <c>Count</c> and <c>LieCount</c> hand back an <c>int</c>, as the host's overloads with a value do; and, in
	/// <see cref="View"/>, that the host's recognizers take the input view, as a host read from a reader writes them.
	/// </summary>
	sealed class ValuedResolver(bool view) : ISymbolResolver
	{
		public static readonly ValuedResolver Instance = new(false);

		public static readonly ValuedResolver View = new(true);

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
			if (methodName is "Count" or "LieCount")
			{
				valueType = "int";

				return ExternalValueResolution.Found;
			}

			return Permissive.TryResolveExternalValue(methodName, against, out valueType);
		}

		public ExternalMethodResolution ResolveExternalMethod(string methodName, ExternalMethodRole role)
		{
			return view && role == ExternalMethodRole.Recognizer ? ExternalMethodResolution.FoundInput : Permissive.ResolveExternalMethod(methodName, role);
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
}
