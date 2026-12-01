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
/// What a refusal names where a call of a rule was wanted and read nothing (docs/syntax.md §7.5), held
/// alike by every way of reading: the reader over both carriers, the engine and the flat machine over
/// both, and an until scan read by a search beside the loop it replaces.
/// </summary>
/// <remarks>
/// A row a form of the rule: a rule of a few literals said by them, one of many named; a class rule; a
/// rule that begins with a literal; a call across a seam of a rule not spelled out of characters; a call
/// under a label that is the rule's own name, read in place, as a valued site and as a call; and an until
/// scan, whose search and whose loop (a guard in its turn keeps the search out) say the rule alike.
/// </remarks>
public sealed class LexemeWordingTests
{
	sealed record Row(string Name, string Grammar, (string Input, string Error)[] Refused);

	static readonly Row[] Rows =
	[
		new("a few literals",
			"""
			Scheme = "https" | "http" | "ftp"
			Start  = Scheme & "://" & ['a'..'z']+
			""",
			[("", "Expected \"https\", \"http\" or \"ftp\"."), ("x", "Expected \"https\", \"http\" or \"ftp\".")]),

		new("a few characters",
			"""
			Sign  = '+' | '-'
			Start = Sign & ['0'..'9']+
			""",
			[("", "Expected '+' or '-'."), ("1", "Expected '+' or '-'.")]),

		new("a few literals, built",
			"""
			Side  : @int = "BUY" => @(1) | "SELL" => @(2)
			Start : @int = s: Side & ';' => @(s)
			""",
			[("", "Expected \"BUY\" or \"SELL\"."), ("x;", "Expected \"BUY\" or \"SELL\".")]),

		new("many literals",
			"""
			Day   = "mon" | "tue" | "wed" | "thu" | "fri" | "sat"
			Start = Day & '!'
			""",
			[("", "Expected Day."), ("x", "Expected Day.")]),

		new("a literal and a class",
			"""
			Mark  = "--" | ['+' | '-']
			Start = Mark & ['0'..'9']
			""",
			[("", "Expected Mark."), ("1", "Expected Mark.")]),

		// A literal that agrees in part has read nothing of its rule: the rule is said at the furthest place.
		new("a literal and a class, partly read",
			"""
			A     = "abcdefx" | ['0'..'9']
			B     = "abqy"
			Start = A | B
			""",
			[("abczzzz", "Expected A."), ("abcdezz", "Expected A."), ("abqzzz", "Expected \"abqy\"."), ("zbcdefx", "Expected A or \"abqy\".")]),

		new("a class",
			"""
			Digit = ['0'..'9']
			Start = Digit+ & ';'
			""",
			[("", "Expected Digit."), (";", "Expected Digit.")]),

		new("beginning with a literal",
			"""
			Total = "END " & ['0'..'9']+
			Name  = ['A'..'Z' | 'a'..'z']+
			Start = (Total | Name) & ';'
			""",
			[("", "Expected Total or Name."), (";", "Expected Total or Name.")]),

		new("across a seam",
			"""
			trivia = ' '*
			Ident  = ['a'..'z'] ~ Rest
			Rest   = (['a'..'z'] | ['0'..'9'])*
			Start  = "let" & Ident & '=' & Ident
			""",
			[("let", "Expected Ident."), ("let a =", "Expected Ident."), ("let 1", "Expected Ident.")]),

		new("under its own name",
			"""
			Digit = ['0'..'9']
			Price = Digit{1,3} & ('.' & Digit{2})?
			Start : @string = 'P' & price: Price & ';' => @(price)
			      | 'Q' & quoted: Price & ';' => @(quoted)
			""",
			[("P", "Expected Digit."), ("P;", "Expected Digit."), ("Q;", "Expected Price.")]),

		new("under its own name, built",
			"""
			Digit = ['0'..'9']
			Price : @int = Digit{1,3} & ('.' & Digit{2})? => @(parserText.Length)
			Start : @int = 'P' & price: Price & ';' => @(price)
			      | 'Q' & quoted: Price & ';' => @(quoted)
			""",
			[("P", "Expected Digit."), ("P;", "Expected Digit."), ("Q;", "Expected Price.")]),

		new("under its own name, called",
			"""
			Digit = ['0'..'9']
			Price = Digit{1,3} & ('.' & Digit{2})? & ('e' & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit & Digit)?
			Start : @string = 'P' & price: Price & ';' => @(price)
			      | 'Q' & quoted: Price & ';' => @(quoted)
			""",
			[("P", "Expected Digit."), ("P;", "Expected Digit."), ("Q;", "Expected Price.")]),

		new("an until scan",
			"""
			Body  = (?!"--" & any)+
			Start : @int = b: Body & "--" => @(b.Length)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			[("", "Expected Body or '('."), ("--", "Expected '('."), ("(", "Expected any, \"--\", Body or '('.")]),

		new("an until scan, looped",
			"""
			Body  = (?!"--" & any & when @(true))+
			Start : @int = b: Body & "--" => @(b.Length)
			      | '(' & inner: Start & ')' => @(inner)
			""",
			[("", "Expected Body or '('."), ("--", "Expected '('."), ("(", "Expected any, \"--\", Body or '('.")]),
	];

	public static TheoryData<string> RowNames
	{
		get
		{
			var rows = new TheoryData<string>();

			foreach (var row in Rows)
				rows.Add(row.Name);

			return rows;
		}
	}

	/// <summary>
	/// What the engine says otherwise than the reader, pinned: an until scan refused by its look at its first
	/// character. The engine reads the rule by a scan, which comes back refused where it began and cannot tell a
	/// look that refused in silence from a character it wanted, and says the rule; the reader says nothing for a
	/// call that named nothing, and what else was wanted there is the answer. The same before the rule was named
	/// as a lexeme: the scan said the rule's name there already.
	/// </summary>
	static readonly Dictionary<(string Row, string Input, bool Direct), string> EngineSaysOtherwise = new()
	{
		[("an until scan", "--", false)]         = "Expected Body.",
		[("an until scan, looped", "--", false)] = "Expected Body.",
	};

	[Theory]
	[MemberData(nameof(RowNames))]
	public void Every_way_of_reading_says_the_call_alike(string name)
	{
		var row    = Rows.Single(one => one.Name == name);
		var faults = new List<string>();

		foreach (var (carrier, direct) in new[]
			{ (CarrierKind.Deferred, true), (CarrierKind.Immediate, true), (CarrierKind.Deferred, false), (CarrierKind.Immediate, false) })
		{
			var parser = Build(row.Grammar + "\nparse Start\n", carrier, direct);

			foreach (var (input, said) in row.Refused)
			{
				var match = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);
				var error = EngineSaysOtherwise.TryGetValue((row.Name, input, direct), out var otherwise) ? otherwise : said;

				if (match.IsSuccess || match.Error != error)
					faults.Add($"{carrier}, direct {direct}, \"{input}\": said \"{(match.IsSuccess ? "(accepted)" : match.Error)}\", not \"{error}\"");
			}
		}

		Assert.True(faults.Count == 0, row.Name + ":\n" + string.Join("\n", faults));
	}

	static Assembly Build(string grammar, CarrierKind carrier, bool direct)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", Carrier = carrier, Direct = direct, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(Assert.Single(result.Sources).Text);
	}
}
