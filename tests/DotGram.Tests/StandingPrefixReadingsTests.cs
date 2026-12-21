using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule that comes back to itself past a prefix that can be read in more than one way — host code and a run that
/// gives characters back, or a choice of recognizers — some of which move and some of which stand: every reading 0.3.0
/// could end with is still read, in the order 0.3.0 read it, so the rule accepts what 0.3.0 accepted wherever 0.3.0
/// ended, with the same value where the prefix moves at the rule's entry.
/// </summary>
public sealed class StandingPrefixReadingsTests
{
	const string Host = """
		[System.ThreadStatic] static int calls;
		public static void Reset() { calls = 0; }
		static void Count() { if (++calls > 20000) throw new System.InvalidOperationException("went round"); }
		static bool X(System.ReadOnlySpan<char> s, ref int p) { Count(); if (p < s.Length && s[p] == 'x') { p++; return true; } return false; }
		static bool A(System.ReadOnlySpan<char> s, ref int p) { Count(); if (p < s.Length && s[p] == '_') { p++; return true; } return false; }
		static bool B(System.ReadOnlySpan<char> s, ref int p) { Count(); return p < s.Length && s[p] == '_'; }
		static bool Ws(System.ReadOnlySpan<char> s, ref int p) { Count(); while (p < s.Length && s[p] == ' ') p++; return true; }
		""";

	static readonly Dictionary<string, string> Grammars = new()
	{
		// Host code that always moves where it succeeds, and a run after it that gives back what the call back needs.
		["dashes"] = """
			T : @string = s: Sum & eof => @(s)
			Sum : @string = n: Num => @(n)
			    | @X & '-'* & l: Sum & '+' & r: Num => @("(" + l + "+" + r + ")")
			Num : string = '-' & ['0'..'9']
			""",

		// The same with the host code written in the grammar: no prefix that may stand, no rewrite.
		["written"] = """
			T : @string = s: Sum & eof => @(s)
			Sum : @string = n: Num => @(n)
			    | 'x' & '-'* & l: Sum & '+' & r: Num => @("(" + l + "+" + r + ")")
			Num : string = '-' & ['0'..'9']
			""",

		// A choice whose first alternative moves and whose second stands, at the same position.
		["choice"] = """
			T : @string = s: Sum & eof => @(s)
			Sum : @string = n: Num => @(n)
			    | (@A | @B) & l: Sum & '+' & r: Num => @("(" + l + "+" + r + ")")
			Num : string = '_' & ['0'..'9']
			""",

		// The same choice the other way round: the reading that stands comes first.
		["reversed"] = """
			T : @string = s: Sum & eof => @(s)
			Sum : @string = n: Num => @(n)
			    | (@B | @A) & l: Sum & '+' & r: Num => @("(" + l + "+" + r + ")")
			Num : string = '_' & ['0'..'9']
			""",

		// A recognizer that may stand, and a run after it that may read something or nothing.
		["spaces"] = """
			T : @string = s: Sum & eof => @(s)
			Sum : @string = n: Num => @(n)
			    | @Ws & '-'* & l: Sum & '+' & r: Num => @("(" + l + "+" + r + ")")
			Num : string = '-'? & ['0'..'9']
			""",

		// A record built by no '=>': the left recursion holds what its bases captured, where 0.3.0 held what the
		// outermost entry captured, which read the recursive alternative.
		["record"] = """
			T : @string = s: Sum & eof => @(s.N ?? "null")
			Sum = n: Num | @Ws & Sum & '+' & Num
			Num : string = ['0'..'9']+
			""",

		// Inside braces, which keep the rule's first reading only, the rule reads greedily, as its twin does; 0.3.0 read
		// the base first.
		["braced"] = """
			T : @string = s: { Sum } & '+' & n: Num & eof => @(s + "|" + n)
			Sum : @string = n: Num => @(n)
			    | @Ws & l: Sum & '+' & r: Num => @("(" + l + "+" + r + ")")
			Num : string = ['0'..'9']+
			""",
	};

	/// <summary>
	/// What 0.3.0 answered (compiled as it compiled it, <see cref="Reentry.Unchecked"/>) and what the rule answers now:
	/// the same verdict and end wherever 0.3.0 ended; the value is the left recursion's where the prefix can stand at the
	/// entry (<c>-1+2</c> through a <c>Num</c> that may begin with the dash the prefix reads), whichever reading of the
	/// prefix came first; where 0.3.0 went round, what the rule answers now.
	/// </summary>
	static readonly (string Grammar, string Input, string? V030, string Now)[] Rows =
	[
		("dashes",   "x-1+-2",    "ok@6 (-1+-2)",        "ok@6 (-1+-2)"),
		("dashes",   "x--1+-2",   "ok@7 (-1+-2)",        "ok@7 (-1+-2)"),
		("dashes",   "xx-1+-2+-3", "ok@10 ((-1+-2)+-3)", "ok@10 ((-1+-2)+-3)"),
		("dashes",   "-1",        "ok@2 -1",             "ok@2 -1"),
		("dashes",   "x-1",       "no@3",                "no@3"),
		("dashes",   "x-1+",      "no@4",                "no@4"),
		("written",  "x-1+-2",    "ok@6 (-1+-2)",        "ok@6 (-1+-2)"),
		("choice",   "_1+_2",     "ok@5 (_1+_2)",        "ok@5 (_1+_2)"),
		("choice",   "__1+_2",    "ok@6 (_1+_2)",        "ok@6 (_1+_2)"),
		("choice",   "_1+_2+_3",  "ok@8 ((_1+_2)+_3)",   "ok@8 ((_1+_2)+_3)"),
		("choice",   "_1",        "ok@2 _1",             "ok@2 _1"),
		("choice",   "_1+",       null,                  "no@3"),
		("reversed", "_1+_2",     "ok@5 (_1+_2)",        "ok@5 (_1+_2)"),
		("reversed", "_1+",       null,                  "no@3"),
		("spaces",   " 1+2",      "ok@4 (1+2)",          "ok@4 (1+2)"),
		("spaces",   " -1+2",     "ok@5 (1+2)",          "ok@5 (1+2)"),
		("spaces",   "-1+2",      "ok@4 (1+2)",          "ok@4 (-1+2)"),
		("spaces",   "--1+2",     "ok@5 (1+2)",          "ok@5 (1+2)"),
		("spaces",   "1+2+3",     "ok@5 ((1+2)+3)",      "ok@5 ((1+2)+3)"),
		("spaces",   "--1+",      null,                  "no@4"),
		("record",   "1+2",       "ok@3 null",           "ok@3 1"),
		("record",   " 1+2",      "ok@4 null",           "ok@4 null"),
		("braced",   "1+2",       "ok@3 1|2",            "no@3"),
		("braced",   "1+2+3",     "no@3",                "no@5"),
	];

	public static TheoryData<string> Names()
	{
		return [.. Rows.Select(static row => row.Grammar).Distinct()];
	}

	[Theory]
	[MemberData(nameof(Names))]
	public void Every_reading_of_the_prefix_is_kept(string name)
	{
		var wrong = new List<string>();

		foreach (var direct in new[] { true, false })
			foreach (var tape in new[] { false, true })
			{
				var reading = $"{(direct ? "direct" : "engine")}/{(tape ? "tape" : "immediate")}";
				var now     = Build(Grammars[name], direct, tape);
				var v030    = Unchecked(() => Build(Grammars[name], direct, tape));

				foreach (var row in Rows.Where(row => row.Grammar == name))
				{
					Check(now, row.Now, "now");

					if (row.V030 is not null)
						Check(v030, row.V030, "0.3.0");
					else
						Check(v030, "LOOP", "0.3.0");

					void Check(Assembly parser, string expected, string what)
					{
						var answer = Answer(parser, row.Input);

						if (answer != expected)
							wrong.Add($"{name} {what} {reading} \"{row.Input}\": {answer}, expected {expected}");
					}
				}
			}

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}

	const string Plus = """
		Sum : @string = n: Num => @(n)
		    | @Ws & l: Sum & '+' & r: Num => @("(" + l + "+" + r + ")")
		Num : string = ['0'..'9']+
		""";

	/// <summary>
	/// Where only the first reading of what is read is kept — inside braces, an element of a repetition marked
	/// <c>recover</c> in a caller — the rule reads greedily, as the rule without the recognizer does: every step it
	/// can, given back only where the reading is not yet kept. 0.3.0 read the base first there, and answered otherwise.
	/// </summary>
	[Theory]
	[InlineData("T : @string = s: { Sum } & eof => @(s)", "1+2", "ok@3 (1+2)")]
	[InlineData("T : @string = s: { Sum } & '+' & n: Num & eof => @(s + \"|\" + n)", "1+2", "no@3")]
	[InlineData("T : @string = s: { Wrap } & eof => @(s)\nWrap : @string = s: Sum => @(s)", "1+2+3", "ok@5 ((1+2)+3)")]
	[InlineData("T : @string = s: { Wrap } & '+' & n: Num & eof => @(s + \"|\" + n)\nWrap : @string = s: Sum => @(s)", "1+2+3", "no@5")]
	[InlineData("T : @string = { s: Sum & '+' & n: Num } & eof => @(s + \"|\" + n)", "1+2+3", "ok@5 (1+2)|3")]
	[InlineData("T = Sum+ recover ';' & '+' & Num & eof", "1+1", "no@3")]
	[InlineData("T = Sum+ recover ';' & '+' & Num & eof", "12+3", "no@4")]
	[InlineData("T = Item+ recover ';' & '+' & Num & eof\nItem = Sum", "1+1", "no@3")]
	public void Where_only_the_first_reading_is_kept_the_rule_reads_as_its_twin(string top, string input, string expected)
	{
		var marked = top + "\n" + Plus;
		var twin   = marked.Replace("@Ws & ", "", StringComparison.Ordinal);

		foreach (var direct in new[] { true, false })
			foreach (var tape in new[] { false, true })
			{
				var answer = Answer(Build(marked, direct, tape), input);

				Assert.Equal(Answer(Build(twin, direct, tape), input), answer);
				Assert.StartsWith(expected, answer, StringComparison.Ordinal);
			}
	}

	/// <summary>
	/// An element a <c>yield</c> publication hands out is read once and kept: there the rule reads greedily, as the rule
	/// without the recognizer does, where 0.3.0 handed out the base and went on from what it left.
	/// </summary>
	[Theory]
	[InlineData("1+2", "(1+2)")]
	[InlineData("1+2+3", "((1+2)+3)")]
	[InlineData("1+2;3", "(1+2) ; 3")]
	public void An_element_a_yield_hands_out_reads_as_its_twin(string input, string expected)
	{
		const string grammar = """
			Feed : @string[] = Item*
			Item : @string = s: Sum & ';'? => @(s)
			Sum : @string = n: Num => @(n)
			    | @Ws & l: Sum & '+' & r: Num => @("(" + l + "+" + r + ")")
			Num : string = ['0'..'9']+
			parse Feed yield : @string
			""";

		foreach (var direct in new[] { true, false })
		{
			Assert.Equal(expected, Items(grammar, direct, input));
			Assert.Equal(expected, Items(grammar.Replace("@Ws & ", "", StringComparison.Ordinal), direct, input));
		}
	}

	/// <summary>What a yield publication hands out, in order, or the exception that ended it.</summary>
	static string Items(string grammar, bool direct, string input)
	{
		var result = GramCompiler.Compile(grammar.ReplaceLineEndings("\n"), new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = direct,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var assembly = EmittedCode.Compile(result.Sources[0].Text, className: "Probe", declarationMembers: Host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
		var type     = assembly.GetType("Probe")!;

		type.GetMethod("Reset")!.Invoke(null, null);

		var items = new List<string>();

		try
		{
			foreach (var item in (System.Collections.IEnumerable)type.GetMethod("ParseFeed", [typeof(string)])!.Invoke(null, [input])!)
				items.Add((string)item);
		}
		catch (Exception thrown)
		{
			items.Add("threw " + (thrown is TargetInvocationException { InnerException: { } inner } ? inner : thrown).GetType().Name);
		}

		return string.Join(" ; ", items);
	}

	/// <summary>The rules a split makes have generated names, and no message says them: it says the rule the author wrote.</summary>
	[Fact]
	public void A_message_names_the_rule_the_author_wrote()
	{
		var told = Compile("T = Sum & eof\nSum = @Ws & Sum & '*' & Num | @Ws & Sum & '+' & Num | Num\nNum = ['0'..'9']+");

		Assert.Contains(told, static one => one.Id == "GRAM5021");
		Assert.Contains(told, static one => one.Id == "GRAM4054");
		Assert.DoesNotContain(told, static one => one.Message.Contains("Sum_", StringComparison.Ordinal));
	}

	/// <summary>
	/// A cycle the rewrite leaves as written is told why, not a list of what might be the reason: where the recognizer
	/// is read in another rule than the one that comes back, and where something on the way reads more than the text.
	/// </summary>
	[Theory]
	[InlineData("T = A & eof\nA = B & 'x' | 'a'\nB = @Ws & A", "not in one alternative of a rule that calls itself")]
	[InlineData("T = A & eof\nA = 'a' | @Ws & A & 'x' & when @(true)", "it reads a 'when'")]
	[InlineData("T = U & eof\nU = when @(true) & A\nA = 'a' | @Ws & A & 'x'", "'U', which calls into it, reads a 'when'")]
	[InlineData("context : @object\nT = A & eof\nA = 'a' | @Ws & A & 'x'", "the grammar declares a 'context'")]
	public void A_cycle_read_as_written_is_told_the_reason(string grammar, string reason)
	{
		var told = Compile(grammar).Where(static one => one.Id == "GRAM5021").ToList();

		Assert.Contains(told, one => one.Message.Contains(reason, StringComparison.Ordinal));
		Assert.DoesNotContain(told, static one => one.Message.Contains("no binding, back-reference, parameter", StringComparison.Ordinal));
	}

	static IReadOnlyList<GramDiagnostic> Compile(string grammar)
	{
		return GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		}).Diagnostics;
	}

	/// <summary>
	/// A context declared only by a grammar this one is built on is a context all the same: the rule is read as written
	/// and told so, and builds what it builds where the grammar that publishes it declares the context. Once the
	/// declaration was looked for at the root alone, and a rule of an included grammar whose constructions count in the
	/// context was read as the left recursion it is without the recognizer: 12 for <c>ab</c>, where the same rules under
	/// a declaration at the root built 23 — a construction on a reading given up has counted too.
	/// </summary>
	[Fact]
	public void A_context_declared_only_by_an_included_grammar_keeps_the_rule_as_written()
	{
		const string rules     = "A : @int = 'a' => @(context.Next()) | @Still & l: A & 'b' => @(l * 10 + context.Next())\n";
		const string publishes = "T : @int = a: Base.A & eof => @(a)\nparse T\n";
		const string host      = """
			public sealed class Ctx { public int Count; public int Next() { return ++Count; } }
			static bool Still(System.ReadOnlySpan<char> s, ref int p) { return true; }
			""";

		static (IReadOnlyList<GramDiagnostic> Told, Assembly Parser) Built(string own, string included)
		{
			var (joined, map) = GrammarSplice.Join(new GrammarSplice.Part(own, null, null), [new GrammarSplice.Part(included, "Base", null)]);

			var options = new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = true,
				Carrier        = CarrierKind.Immediate,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			};

			options.Own  = own.Length;
			options.Cuts = GrammarSplice.Cuts(joined, map.Segments.Skip(1).Select(static one => (one.Start, one.Length)));

			var result = GramCompiler.Compile(joined, options);

			EmittedCode.Quiet(result.Diagnostics);

			return (result.Diagnostics, EmittedCode.Compile(result.Sources[0].Text, className: "Probe", declarationMembers: host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text)));
		}

		static string Read(Assembly parser, string input)
		{
			var context = Activator.CreateInstance(parser.GetType("Probe+Ctx")!);
			var method  = parser.GetType("Probe")!.GetMethods().Single(static one =>
				one.Name == "TryParseT" && one.GetParameters() is [{ ParameterType: var text }, { ParameterType.Name: "Ctx" }] && text == typeof(string));
			var match   = method.Invoke(null, [input, context])!;

			return $"{match.GetType().GetProperty("IsSuccess")!.GetValue(match)} {match.GetType().GetProperty("Value")!.GetValue(match)}";
		}

		var atRoot   = Built("using Base;\ncontext : @Ctx\n" + publishes, rules);
		var included = Built("using Base;\n" + publishes, "context : @Ctx\n" + rules);

		Assert.Equal("True 23", Read(atRoot.Parser, "ab"));

		foreach (var input in new[] { "a", "ab", "abb", "b" })
			Assert.Equal(Read(atRoot.Parser, input), Read(included.Parser, input));

		foreach (var told in new[] { atRoot.Told, included.Told })
			Assert.Contains(told, static one => one.Id == "GRAM5021" && one.Message.Contains("the grammar declares a 'context'", StringComparison.Ordinal));
	}

	static T Unchecked<T>(Func<T> build)
	{
		var was = Reentry.Unchecked;

		Reentry.Unchecked = true;

		try
		{
			return build();
		}
		finally
		{
			Reentry.Unchecked = was;
		}
	}

	static Assembly Build(string grammar, bool direct, bool tape)
	{
		var result = GramCompiler.Compile(grammar.ReplaceLineEndings("\n") + "\nparse T", new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = direct,
			Carrier        = tape ? CarrierKind.Deferred : CarrierKind.Auto,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(result.Sources[0].Text, className: "Probe", declarationMembers: Host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	static string Answer(Assembly parser, string input)
	{
		var type = parser.GetType("Probe")!;

		type.GetMethod("Reset")!.Invoke(null, null);

		object match;

		try
		{
			match = type.GetMethod("TryParseT", [typeof(string)])!.Invoke(null, [input])!;
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException?.Message == "went round" || thrown.InnerException is InsufficientExecutionStackException)
		{
			return "LOOP";
		}

		object? Read(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return (bool)Read("IsSuccess")! ? $"ok@{(long)Read("Position")! + (int)Read("Length")!} {Read("Value")}" : $"no@{Read("Position")}";
	}
}
