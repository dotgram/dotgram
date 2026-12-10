using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A seam built of runs in braces — <c>trivia = Std.Spacing?</c>, the spelling the README teaches — stops short of what
/// it read only where such a run begins (<see cref="Determinism.Contained"/>). A loop whose turn leads with it is then
/// proved never to give a turn back as one under <c>{ ' '* }</c> is: by what the turn and what follows it begin with,
/// and by <see cref="Regrouping"/>. Without that, no such loop was ever settled, and a loop of operators kept every
/// grouping of a refused input.
/// </summary>
public sealed class SeamStopsTests
{
	// The seams a grammar is written with, each beside the characters a continuation that began inside what it read could
	// meet, and some it could not; an empty list of the first says nothing could be met.
	[Theory]
	[InlineData("Std.Spacing?",                              " \t\r\n", "x+;#")]
	[InlineData("Std.Blank?",                                " \t",     "\nx+")]
	[InlineData("{ ' '+ }?",                                 " ",       "\tx+")]
	[InlineData("Std.Spacing*",                              " \n",     "x+")]
	[InlineData("(Std.Spacing | Std.LineComment(\"#\"))*",  " \n#",    "x+")]
	[InlineData("{ ' '+ }*",                                 " ",       "\tx")]
	// A choice one alternative of which may end inside another's reading stops there too: before the `b` of `ab`
	// where it read the `a` alone, before the `\n` of a line ending where it read the `\r`.
	[InlineData("(\"ab\" | 'a')*",                          "ab",      "x")]
	[InlineData("(\"\\r\\n\" | '\\r' | '\\n')*",            "\r\n",    "x ")]
	[InlineData("(B | A)*\nB = { ' ' & 'x' }\nA = { ' ' }",   " x",      "q")]
	// A choice no two alternatives of which begin alike stops only where a turn begins.
	[InlineData("(' ' | '\\t' | \"--\")*",                    " \t-",    "x")]
	// Or none can be read at one place, by a literal that folds: `"ab"i` against `"ac"`.
	[InlineData("(' ' | \"ab\"i | \"ac\")*",                   " aA",     "bBcx")]
	// Comments that read one way, unbraced: a block comment ends only after its first close, an escaped string only
	// at a quote no escape stands before, and a nested one where its pairs balance; so each stops only where it
	// begins, and a choice of them only where one of them does.
	[InlineData("(Std.Spacing | Std.BlockComment(\"/*\", \"*/\"))*",                          " \t\r\n/", "x*+")]
	[InlineData("(Std.Spacing | Std.LineComment(\"//\") | Std.BlockComment(\"/*\", \"*/\"))*", " \n/",      "x*")]
	[InlineData("(' ' | Std.Nested(\"/*\", \"*/\"))*",                                         " /",        "x*")]
	[InlineData("Std.BlockComment(\"/*\", \"*/\")?",                                          "/",         " x*")]
	[InlineData("(' ' | Std.Escaped('\"', '\\\\'))*",                                          " \"",       "x\\a")]
	[InlineData("(' ' | \"/*\" & (?!\"*/\" & any)* & \"*/\")*",                                 " /",        "x*")]
	[InlineData("(' ' | Std.BlockComment(\"rem\"i, \"end\"i))*",                                " rR",       "xeE")]
	// And those that do not: a quoted string, which may end on the first quote of a doubled pair, a comment whose
	// close is not what its body stops before, an escape that does not refuse the escape on its plain side, and a
	// nested pair made something else by a with. Each may stop anywhere it reads.
	[InlineData("(' ' | Std.Quoted('\\''))*",                                                  " 'x*",      "")]
	[InlineData("(' ' | \"/*\" & (?!\"*/\" & any)* & '*')*",                                     " /*x",      "")]
	[InlineData("(' ' | '\"' & (?!'\"' & ('\\\\' & any | any))* & '\"')*",                         " \"x\\",    "")]
	[InlineData("(' ' | Std.Nested(\"/*\", \"*/\") with (any = 'x'))*",                          " /*x",      "a")]
		// As they were: in braces nothing, a star of characters where each character begins.
	[InlineData("{ Std.Spacing? }",                          "",        " x")]
	[InlineData("{ ' '* }",                                  "",        " x")]
	[InlineData("' '*",                                      " ",       "x")]
	[InlineData("[' ' | '\\t']*",                           " \t",     "x")]
	public void A_seam_of_runs_in_braces_stops_short_only_where_a_run_begins(string trivia, string met, string unmet)
	{
		var contained = Contained(trivia, seamStops: true);

		foreach (var c in met)
			Assert.True(contained.Overlaps(Char(c)), $"'{c}' in {trivia}");

		foreach (var c in unmet)
			Assert.False(contained.Overlaps(Char(c)), $"'{c}' in {trivia}");

		Assert.Equal(met.Length == 0, contained.Nothing);
	}

	/// <summary>Without it the optional or the star of a run in braces was a seam that could stop anywhere.</summary>
	[Theory]
	[InlineData("Std.Spacing?")]
	[InlineData("Std.Blank?")]
	[InlineData("{ ' '+ }?")]
	[InlineData("Std.Spacing*")]
	[InlineData("(\"ab\" | 'a')*")]
	public void Without_it_such_a_seam_could_stop_anywhere(string trivia)
	{
		Assert.True(Contained(trivia, seamStops: false).Anything);
	}

	const string Let      = "T = E & ';'\nE = P | E & '+' & P\nP = @N | \"let\" & E\nparse T";
	const string Else     = "T = S & ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | @X\nparse T";
	const string Listed   = "T = '(' & Item & (',' & Item)* & ')'\nItem = ['a'..'z']+\nparse T";

	/// <summary>
	/// What is said of the loops that follow themselves under each such seam: settled, where without it the turn that leads
	/// with the seam decided nothing.
	/// </summary>
	[Theory]
	[InlineData("Std.Spacing?",                             Let,  "E:Settled", "E:Follows")]
	[InlineData("Std.Blank?",                               Let,  "E:Settled", "E:Follows")]
	[InlineData("{ ' '+ }?",                                Let,  "E:Settled", "E:Follows")]
	[InlineData("Std.Spacing*",                             Let,  "E:Settled", "E:Follows")]
	[InlineData("(Std.Spacing | Std.LineComment(\"#\"))*", Let,  "E:Settled", "E:Follows")]
	[InlineData("(Std.Spacing | Std.BlockComment(\"/*\", \"*/\"))*",                          Let, "E:Settled", "E:Follows")]
	[InlineData("(Std.Spacing | Std.LineComment(\"//\") | Std.BlockComment(\"/*\", \"*/\"))*", Let, "E:Settled", "E:Follows")]
	[InlineData("(Std.Spacing | Std.Nested(\"/*\", \"*/\"))*",                                Let, "E:Settled", "E:Follows")]
	[InlineData("(Std.Spacing | Std.BlockComment(\"/*\", \"*/\"))*",                          Else, "S:Settled", "S:Settled")]
	// An else is no turn that leads with the seam: settled either way.
	[InlineData("Std.Spacing?",                             Else, "S:Settled", "S:Settled")]
	public void A_loop_that_leads_with_such_a_seam_is_settled(string trivia, string grammar, string said, string without)
	{
		Assert.Equal(said, Said($"trivia = {trivia}\n{grammar}", seamStops: true));
		Assert.Equal(without, Said($"trivia = {trivia}\n{grammar}", seamStops: false));
	}

	/// <summary>
	/// And the loop that does not follow itself, by what its turn and what follows it begin with: the list's comma turn
	/// keeps no way back.
	/// </summary>
	[Theory]
	[InlineData("Std.Spacing?")]
	[InlineData("Std.Blank?")]
	[InlineData("{ ' '+ }?")]
	[InlineData("Std.Spacing*")]
	public void A_list_under_such_a_seam_keeps_no_way_back(string trivia)
	{
		static int Opened(string grammar, bool seamStops)
		{
			var source = RegroupingTests.Compiled(grammar, seamStops: seamStops).Sources[0].Text;

			return Regex.Matches(source, @"ways\.Open\(").Count;
		}

		var grammar = $"trivia = {trivia}\n{Listed}";

		Assert.Equal(0, Opened(grammar, seamStops: true));
		Assert.True(Opened(grammar, seamStops: false) > 0);
	}

	/// <summary>
	/// Where what follows may begin inside what the seam read — a space read as a space, glued to the loop — the seam
	/// still stops there, and the parser is written as it was.
	/// </summary>
	[Theory]
	[InlineData("trivia = Std.Spacing?\nT = E ~ ' ' ~ ';'\nE = P | E & '+' & P\nP = 'n' | \"let\" & E\nparse T")]
	[InlineData("trivia = Std.Spacing?\nT = '(' & Item & (',' & Item)* ~ '\\n' ~ ')'\nItem = ['a'..'z']+\nparse T")]
	[InlineData("trivia = Std.Blank?\nT = S ~ '\\t' ~ ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nparse T")]
	public void Where_what_follows_begins_inside_the_seam_nothing_changes(string grammar)
	{
		foreach (var direct in new[] { true, false })
		{
			var with    = RegroupingTests.Compiled(grammar, direct, seamStops: true);
			var without = RegroupingTests.Compiled(grammar, direct, seamStops: false);

			Assert.Equal(without.Sources.Select(static one => one.Text), with.Sources.Select(static one => one.Text));
		}
	}

	public static TheoryData<string, string, int, string, string, string, int, bool> Ladders()
	{
		var data = new TheoryData<string, string, int, string, string, string, int, bool>();

		foreach (var direct in new[] { true, false })
		{
			data.Add("trivia = Std.Spacing?\n" + Let,                             "",      0, "n", " + let n",    " !", 6, direct);
			data.Add("trivia = Std.Blank?\n" + Let,                               "",      0, "n", "\t+ let n",   " !", 6, direct);
			data.Add("trivia = { ' '+ }?\n" + Let,                                "",      0, "n", " + let n",    " !", 6, direct);
			data.Add("trivia = Std.Spacing*\n" + Let,                             "",      0, "n", "\n+ let n",   " !", 6, direct);
			data.Add("trivia = (Std.Spacing | Std.LineComment(\"#\"))*\n" + Let, "",      0, "n", " #c\n+ let n", " !", 6, direct);
			data.Add("trivia = (Std.Spacing | Std.BlockComment(\"/*\", \"*/\"))*\n" + Let, "", 0, "n", " /*c*/+ let n", " !", 6, direct);
		}

		return data;
	}

	/// <summary>
	/// The refusal of a loop of operators under each such seam, counted: without it every level is read in each grouping
	/// of the ones inside it, with it the work is the input's length, or its square.
	/// </summary>
	[Theory]
	[MemberData(nameof(Ladders))]
	public void A_refusal_under_such_a_seam_is_read_once(
		string grammar, string head, int heads, string middle, string unit, string end, int levels, bool direct)
	{
		var plain   = RegroupingTests.Emitted(RegroupingTests.Compiled(grammar, direct, countRules: true, seamStops: false), counted: true);
		var settled = RegroupingTests.Emitted(RegroupingTests.Compiled(grammar, direct, countRules: true), counted: true);

		RegroupingTests.ReadOnce(plain, settled, head, heads, middle, unit, end, levels);
	}

	/// <summary>
	/// A seam whose turn is a choice one alternative of which may end inside another's reading stops there too: the
	/// shorter alternative's end is a stop, before a character the longer one reads after it. Each input is read only
	/// through that stop.
	/// </summary>
	[Theory]
	[InlineData("trivia = (\"ab\" | 'a')*\nR = 'x' & 'b'\nparse R", "xab")]
	[InlineData("trivia = (B | A)*\nB = { ' ' & 'x' }\nA = { ' ' }\nR = 'q' & 'x'\nparse R", "q x")]
	[InlineData("trivia = (\"\\r\\n\" | '\\r' | '\\n')*\nR = 'x' & '\\n' & 'y'\nparse R", "x\r\ny")]
	[InlineData("trivia = (' ' & 'x' | ' ')*\nR = 'q' & 'x'\nparse R", "q x")]
	public void A_seam_stops_where_one_alternative_ends_inside_another(string grammar, string input)
	{
		foreach (var seamStops in new[] { true, false })
			foreach (var direct in new[] { true, false })
			{
				var parser = RegroupingTests.Emitted(RegroupingTests.Compiled(grammar, direct, seamStops: seamStops));

				Assert.True(
					EmittedCode.Match(parser, "Grammar", "TryParseR", input).IsSuccess,
					$"'{input}' {(direct ? "by methods" : "in the engine")}, {(seamStops ? "with" : "without")}");
			}
	}

	/// <summary>
	/// Every text of up to six characters of a seam grammar's own is read as the grammar reads it where the seam is
	/// taken to stop anywhere it could, which no proof past the seam narrows: by methods and in the engine, with and
	/// without what is known of seams in braces.
	/// </summary>
	[Theory]
	[InlineData("trivia = (\"ab\" | 'a')*\nR = 'x' & 'b' & 'x'?\nparse R", "xab")]
	[InlineData("trivia = (B | A)*\nB = { ' ' & 'x' }\nA = { ' ' }\nR = 'q' & 'x' & 'q'?\nparse R", "qx ")]
	[InlineData("trivia = (\"\\r\\n\" | '\\r' | '\\n')*\nR = 'x' & ('\\n' & 'y')? & 'x'\nparse R", "x\r\ny")]
	[InlineData("trivia = (' ' | \"/*\" & (?!\"*/\" & any)* & \"*/\")*\nR = 'x' & ('/' & 'x')* & 'x'\nparse R", "x /*")]
	[InlineData("trivia = Std.Spacing?\nT = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E\nparse T", "nl+; ")]
	[InlineData("trivia = { ' '+ }?\nT = '(' & I & (',' & I)* & ')'\nI = 'a'+\nparse T", "(a, )")]
	public void Every_short_text_under_a_seam_is_read_as_the_grammar_reads_it(string grammar, string alphabet)
	{
		var honest = RegroupingTests.Compiled(grammar, seamStops: false).Graph!;
		var root   = honest.Publications[0].Rule;
		var method = "TryParse" + root.Name;
		var texts  = new List<string> { "" };

		for (var start = 0; texts[start].Length < 6; start++)
			foreach (var c in alphabet)
				texts.Add(texts[start] + c);

		foreach (var seamStops in new[] { true, false })
			foreach (var direct in new[] { true, false })
			{
				var parser = RegroupingTests.Emitted(RegroupingTests.Compiled(grammar, direct, seamStops: seamStops));

				foreach (var text in texts)
					Assert.True(
						ReferenceInterpreter.Parses(honest, root, text) == EmittedCode.Match(parser, "Grammar", method, text).IsSuccess,
						$"'{text}' {(direct ? "by methods" : "in the engine")}, {(seamStops ? "with" : "without")}");
			}
	}

	/// <summary>The probe's host: where each reading handed to it ended.</summary>
	const string Probe = """
		public static readonly System.Collections.Generic.HashSet<int> Ends = new System.Collections.Generic.HashSet<int>();
		static bool Tick(string read) { Ends.Add(read.Length); return false; }
		static bool Tick(System.ReadOnlySpan<char> read) { Ends.Add(read.Length); return false; }
		""";

	/// <summary>
	/// What <see cref="Determinism.Contained"/> says of a seam, held to every reading the parser has of it: the seam read
	/// alone from the start of every text of up to six characters of its own (ten for nested comments, which reach two
	/// levels at eight), a guard after it noting where each reading ends and refusing it, so that every reading is
	/// handed over; what may follow is anything, so that no reading is ruled out by what follows. Every place a reading
	/// stops short of the longest stands before a character the answer names.
	/// </summary>
	[Theory]
	[InlineData("(\"ab\" | 'a')*",                                                             "ab x",    6)]
	[InlineData("(B | A)*\nB = { ' ' & 'x' }\nA = { ' ' }",                                    " xq",     6)]
	[InlineData("(Std.Spacing | Std.BlockComment(\"/*\", \"*/\"))*",                           " \n/*x",  6)]
	[InlineData("(Std.Spacing | Std.LineComment(\"//\") | Std.BlockComment(\"/*\", \"*/\"))*", " \n/*x",  6)]
	[InlineData("(' ' | Std.Nested(\"/*\", \"*/\"))*",                                         " /*x",    6)]
	[InlineData("Std.BlockComment(\"/*\", \"*/\")?",                                           " /*x",    6)]
	[InlineData("(' ' | Std.Escaped('\"', '\\\\'))*",                                          " \"\\a",  6)]
	[InlineData("(' ' | \"/*\" & (?!\"*/\" & any)* & \"*/\")*",                                " /*x",    6)]
	[InlineData("(' ' | Std.BlockComment(\"rem\"i, \"end\"i))*",                               " rEeNd",  6)]
	[InlineData("(' ' | Std.Quoted('\\''))*",                                                  " 'x",     6)]
	[InlineData("(' ' | '\"' & (?!'\"' & ('\\\\' & any | any))* & '\"')*",                     " \"\\a",  6)]
	// A turn whose alternatives are told apart only by a literal that folds: `"ab"i` and `"ac"` both begin with `a`.
	[InlineData("(' ' | \"ab\"i | \"ac\")*",                                                   " aAbBc",  6)]
	// Nested two levels deep and more, and left open inside: `/*/**/*/`, `/*/* */`, `/*/*`.
	[InlineData("(' ' | Std.Nested(\"/*\", \"*/\"))*",                                         " /*",    10)]
	public void A_seam_stops_inside_what_it_read_only_where_it_is_said_to(string trivia, string alphabet, int longest)
	{
		var contained = Contained(trivia, seamStops: true);
		var lines     = trivia.Split('\n');
		var probe     = $"Zz = x: ({lines[0]}) & when @(Tick(x)) & any*\n{string.Join("\n", lines.Skip(1))}\nparse Zz";

		foreach (var direct in new[] { true, false })
		{
			var compiled = RegroupingTests.Compiled(probe, direct);

			Assert.DoesNotContain(compiled.Diagnostics, static one => one.Severity == DotGram.Grammar.GramSeverity.Error);

			var parser = EmittedCode.Compile(
				compiled.Sources[0].Text, "Grammar", declarationMembers: Probe, sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text));
			var type   = parser.GetType("Grammar")!;
			var ends   = (HashSet<int>)type.GetField("Ends")!.GetValue(null)!;
			var parse  = type.GetMethod("TryParseZz", [typeof(string)])!;
			var texts  = new List<string> { "" };

			for (var start = 0; texts[start].Length < longest; start++)
				foreach (var c in alphabet)
					texts.Add(texts[start] + c);

			var stops = 0;

			foreach (var text in texts)
			{
				ends.Clear();
				parse.Invoke(null, [text]);

				foreach (var end in ends)
					if (end < ends.Max())
					{
						stops++;

						Assert.True(
							contained.Overlaps(Char(text[end])),
							$"{(direct ? "By methods" : "In the engine")} '{text}' is read to {ends.Max()} and to {end}, before '{text[end]}', which {trivia} is said never to stop before");
					}
			}

			// A seam that has no stops inside what it read proves nothing here.
			Assert.True(stops > 0, trivia);
		}
	}

	public static TheoryData<string, string, string> Differentials()
	{
		return new TheoryData<string, string, string>
		{
			{ "trivia = Std.Spacing?\nT : @string = e: E & ';' => @(e)\nE : @string = p: P => @(p) | l: E & '+' & r: P => @(\"(\" + l + \"+\" + r + \")\")\nP : @string = n: Num => @(n) | \"let\" & e: E => @(\"L\" + e) | w: Word => @(w)\nNum = ['0'..'9']+\nWord = ['a'..'z']+\nparse T", "1let+; \n", "1 let _ +1 +let _let le t \n ;" },
			{ "trivia = Std.Spacing?\nT = ('(' & Item & (',' & Item)* & ')')* & ';'\nItem = ['a'..'z']+\nparse T", "(a,); \t", "(a) (a,b) _(_a_,_bc_)_ \t(a\t,\tb) ;" },
			{ "trivia = Std.Spacing?\nValue : @int = d: Std.Digits => @(int.Parse(d))\nExpr : Value = l: Expr & '+' & r: Expr << 1 => @(l + r) | l: Expr & '-' & r: Expr << 1 => @(l - r) | l: Expr & '*' & r: Expr << 2 => @(l * r) | l: Expr & '^' & r: Expr >> 3 => @(l + 2 * r) | '-' & o: Expr >> 3 => @(-o) | '(' & i: Expr & ')' => @(i) | v: Value => @(v)\nT : Value = e: Expr & ';' => @(e)\nparse T", "1+-*^(); ", "1 2 +1 -1 *2 ^1 - ( ) _ ;" },
			{ "trivia = Std.Blank?\nT : @string = e: E & ';' => @(e)\nE : @string = p: P => @(p) | l: E & '+' & r: P => @(\"(\" + l + \"+\" + r + \")\")\nP : @string = 'n' => @(\"n\") | \"let\" & e: E => @(\"L\" + e)\nparse T", "nlet+; \t", "n let _ +n +let \t ;" },
			{ "trivia = { ' '+ }?\nT = E & ';'\nE = P | E & '+' & P\nP = 'n' | \"let\" & E\nparse T", "nlet+; ", "n let _ +n +let _let ;" },
			{ "trivia = Std.Spacing*\nT = E & ';'\nE = P | E & '+' & P\nP = 'n' | \"let\" & E\nparse T", "nlet+; \n", "n let _ +n +let \n ;" },
			{ "trivia = (Std.Spacing | Std.LineComment(\"#\"))*\nT = E & ';'\nE = P | E & '+' & P\nP = 'n' | \"let\" & E\nparse T", "nl+; #\n", "n let _ +n +let #c\n ;" },
			{ "trivia = (Std.Spacing | Std.BlockComment(\"/*\", \"*/\"))*\nT : @string = e: E & ';' => @(e)\nE : @string = p: P => @(p) | l: E & '+' & r: P => @(\"(\" + l + \"+\" + r + \")\")\nP : @string = n: Num => @(n) | \"let\" & e: E => @(\"L\" + e)\nNum = ['0'..'9']+\nparse T", "1+; /*", "1 _/*_a_*/_ + /*_b_*/ let _ /* */ ;" },
			{ "trivia = (Std.Spacing | Std.Nested(\"/*\", \"*/\"))*\nT = E & ';'\nE = P | E & '+' & P\nP = 'n' | \"let\" & E\nparse T", "n+; /*", "n let _ +n /*_/*_*/_*/ /* */ ;" },
			{ "trivia = (Std.Spacing | Std.Escaped('\"', '\\\\'))*\nT = E & ';'\nE = P | E & '+' & P\nP = 'n' | \"let\" & E\nparse T", "n+; \"\\", "n let _ +n \"a\\\"b\" \" \\ ;" },
		};
	}

	/// <summary>
	/// Every input is answered with it as without it — whether it is read, where a refusal stopped, the value and the
	/// message, by methods, in the engine and on the tape — as <see cref="RegroupingTests.Every_input_is_answered_as_it_was"/>
	/// holds the proof of regrouping to its absence.
	/// </summary>
	[Theory]
	[MemberData(nameof(Differentials))]
	public void Every_input_is_answered_as_it_was(string grammar, string alphabet, string words)
	{
		RegroupingTests.AnsweredAlike(
			grammar, alphabet, words,
			(direct, carrier, with) => RegroupingTests.Compiled(grammar, direct, carrier: carrier, seamStops: with));

		// A row whose parser is the same either way would compare a parser with itself.
		Assert.NotEqual(
			RegroupingTests.Compiled(grammar, seamStops: false).Sources.Select(static one => one.Text),
			RegroupingTests.Compiled(grammar).Sources.Select(static one => one.Text));
	}

	static FirstSets.First Contained(string trivia, bool seamStops)
	{
		var result = RegroupingTests.Compiled($"trivia = {trivia}\nT = 'x' & 'x'\nparse T", seamStops: seamStops);
		var graph  = result.Graph!;
		var seam   = Assert.Single(graph.Trivia.Values.OfType<Node.Call>().Select(static call => call.Rule).Distinct());

		return Determinism.Contained(seam, graph);
	}

	static FirstSets.First Char(char c)
	{
		return FirstSets.First.Chars([new CharRange(c, c)]);
	}

	static string Said(string grammar, bool seamStops)
	{
		var result = RegroupingTests.Compiled(grammar, seamStops: seamStops);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == DotGram.Grammar.GramSeverity.Error);

		return string.Join(" ", Regrouping.Of(result.Graph!).Select(static one => $"{one.Rule.Name}:{one.Verdict}"));
	}
}
