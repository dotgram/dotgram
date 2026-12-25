using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A call of a climbing rule read committed, as <c>{ }</c> reads it, where nothing after the call can
/// begin a turn of the rule's loop: every input is answered as without the braces and as the
/// reference interpreter answers it, and a long chain refused after its last term is read in rule
/// entries linear in its length.
/// </summary>
/// <remarks>
/// <para>
/// The shape is the calculator published bare, <c>e: Expr &amp; ';'</c>: before, a chain of n operators
/// refused at a <c>)</c> was read again from its start once for every operator, and rule entries grew
/// with n².
/// </para>
/// <para>
/// The braces change nothing only because the loop around an operand never takes what the operand
/// gave back: the ceiling forbids it. Without ceilings the same text is read in other groupings that
/// end where the first did, and a guard after the call may accept one of them that the braces never
/// offer it. The test that turns the ceilings off and finds the parsers then disagree holds the pass
/// to that premise.
/// </para>
/// </remarks>
public sealed class ClimbCommitTests
{
	/// <param name="Committed">Whether the pass is expected to brace a call: the parsers with and without it differ in text.</param>
	/// <param name="Chains">Chains for the ladder: a term with its operator, repeated, then what ends it and is refused.</param>
	/// <param name="Positional">Whether <c>Start</c> is published <c>positional</c>, and read from a place as well as whole.</param>
	/// <param name="Publish">The publication, where it is not <c>parse Start</c>.</param>
	/// <param name="Reference">Whether the reference interpreter can read the grammar: not one that calls <c>Std</c>.</param>
	/// <param name="Bare">Whether the grammar is linear without the pass too (its calls braced by hand): the ladder is held linear both ways.</param>
	/// <param name="Kind">
	/// How <c>Start</c> is read: <c>parse</c>; <c>find</c>, every occurrence of it; <c>yield</c>, the elements of <c>Items</c>; or
	/// <c>segments</c>, the input cut at each <c>|</c>.
	/// </param>
	sealed record Row(
		string Name, string Grammar, string[] Pieces, bool Committed, (string Turn, string Last)[] Chains, bool Positional = false,
		string? Publish = null, bool Reference = true, bool Bare = false, string Kind = "parse")
	{
		/// <summary>The grammar with its publication.</summary>
		public string Published => Grammar + "\n" + (Publish ?? Kind switch
		{
			"find"  => "find Start",
			"yield" => "parse Items as Elements yield : @int",
			_       => Positional ? "positional parse Start" : "parse Start",
		}) + "\n";
	}

	/// <summary>
	/// A prefix that reads its operand below the strongest operand, <c>'-' &amp; o: Expr &gt;&gt; 1</c> under the 4 of
	/// <c>*</c>: inside <c>1*-…</c> the prefix takes <c>+1</c>, gives it back, and the loop that read <c>*</c> takes it —
	/// the same text grouped <c>(1*-1)+1</c>, ending where <c>1*-(1+1)</c> did.
	/// </summary>
	const string WeakPrefix = """
		Expr : @int = l: Expr & '+' & r: Expr << 2 => @(l + r)
		            | l: Expr & '*' & r: Expr << 3 => @(l * r)
		            | '-' & o: Expr >> 1 => @(-o)
		            | d: ['0'..'9'] => @(int.Parse(d))

		""";

	const string Calculator = """
		trivia = { ' '* }

		Value : @int = d: { ['0'..'9']+ } => @(int.Parse(d))

		Expr : @int = left: Expr & '+' & right: Expr  << 1 => @(left + right)
		            | left: Expr & '-' & right: Expr  << 1 => @(left - right)
		            | left: Expr & '*' & right: Expr  << 2 => @(left * right)
		            | left: Expr & '/' & right: Expr  << 2 => @(right == 0 ? 0 : left / right)
		            | left: Expr & '^' & right: Expr  >> 3 => @(left * right + 1)
		            | '-' & operand: Expr             >> 3 => @(-operand)
		            | '(' & inner: Expr & ')'              => @(inner)
		            | value: Value                         => @(value)

		""";

	/// <summary>
	/// The calculator of Nitra's sample, one rule with binding powers published itself: no call of it to brace.
	/// </summary>
	const string Itself = """
		trivia = ' '*

		Start : @long = l: Start & '+' & r: Start  << 1 => @(l + r + 1)
		              | l: Start & '-' & r: Start  << 1 => @(l + r + 1)
		              | l: Start & '*' & r: Start  << 2 => @(l + r + 1)
		              | l: Start & '/' & r: Start  << 2 => @(l + r + 1)
		              | l: Start & '%' & r: Start  << 2 => @(l + r + 1)
		              | l: Start & '^' & r: Start  >> 3 => @(l + r + 1)
		              | '-' & one: Start           >> 4 => @(one + 1)
		              | '(' & inner: Start & ')'        => @(inner + 1)
		              | t: ['0'..'9']+                  => @(t.Length > 0 ? 1L : 0L)

		""";

	/// <summary>
	/// A C-like table of binary operators over characters, many of which begin alike (<c>= ==</c>, <c>&lt; &lt;&lt; &lt;= &lt;&lt;=</c>,
	/// <c>| ||</c>, <c>&amp; &amp;&amp;</c>), the shorter written first; prefixes at the highest power, none of them <c>&amp;</c>.
	/// </summary>
	const string CLike = """
		trivia = { ' '* }

		Value : @int = d: { ['0'..'9']+ } => @(int.Parse(d) % 100)

		Expr : @int = l: Expr & '='   & r: Expr >> 1  => @(r)
		            | l: Expr & "<<=" & r: Expr >> 1  => @(l << (r & 7))
		            | l: Expr & "||"  & r: Expr << 2  => @(l != 0 || r != 0 ? 1 : 0)
		            | l: Expr & "&&"  & r: Expr << 3  => @(l != 0 && r != 0 ? 1 : 0)
		            | l: Expr & '|'   & r: Expr << 4  => @(l | r)
		            | l: Expr & '^'   & r: Expr << 5  => @(l ^ r)
		            | l: Expr & '&'   & r: Expr << 6  => @(l & r)
		            | l: Expr & "=="  & r: Expr << 7  => @(l == r ? 1 : 0)
		            | l: Expr & "!="  & r: Expr << 7  => @(l != r ? 1 : 0)
		            | l: Expr & '<'   & r: Expr << 8  => @(l < r ? 1 : 0)
		            | l: Expr & "<="  & r: Expr << 8  => @(l <= r ? 1 : 0)
		            | l: Expr & '>'   & r: Expr << 8  => @(l > r ? 1 : 0)
		            | l: Expr & ">="  & r: Expr << 8  => @(l >= r ? 1 : 0)
		            | l: Expr & "<<"  & r: Expr << 9  => @(l << (r & 7))
		            | l: Expr & ">>"  & r: Expr << 9  => @(l >> (r & 7))
		            | l: Expr & '+'   & r: Expr << 10 => @(l + r)
		            | l: Expr & '-'   & r: Expr << 10 => @(l - r)
		            | l: Expr & '*'   & r: Expr << 11 => @(l * r)
		            | l: Expr & '/'   & r: Expr << 11 => @(r == 0 || r == -1 ? 0 : l / r)
		            | l: Expr & '%'   & r: Expr << 11 => @(r == 0 || r == -1 ? 0 : l % r)
		            | '!' & o: Expr          >> 12 => @(o == 0 ? 1 : 0)
		            | '-' & o: Expr          >> 12 => @(-o)
		            | '~' & o: Expr          >> 12 => @(~o)
		            | '(' & inner: Expr & ')'      => @(inner)
		            | v: Value                     => @(v)

		""";

	/// <summary>The pieces the C-like inputs are made of: every operator whole, and its characters alone.</summary>
	static readonly string[] COperators =
	[
		"1", "23", " ", "=", "==", "!", "!=", "<", "<=", "<<", "<<=", ">", ">=", ">>", "|", "||", "&", "&&", "^", "+", "-", "*",
		"/", "%", "~", "(", ")", ";",
	];

	static readonly Row[] Rows =
	[
		new("the calculator published bare", Calculator + """
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "23", "+", "-", "*", "/", "^", "(", ")", ";", " "], true,
			[("1^", "1)"), ("1+", "1)"), ("1 * ", "1)"), ("-1^", "1)")]),

		new("two strengths, no trivia", """
			Expr  = Expr & '+' & Expr << 1 | Expr & '*' & Expr << 2 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "+", "*", ";", ")"], true,
			[("1+", "1)"), ("1*", "1)"), ("1+1*", "1)")]),

		new("one operator to the right", """
			Expr  = Expr & '^' & Expr >> 1 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "^", ";", ")"], true,
			[("1^", "1)")]),

		new("keywords", """
			wordboundary = ['a'..'z' | 'A'..'Z']
			trivia = { ' '* }

			Expr  = Expr & "OR" & Expr << 1 | Expr & "AND" & Expr << 2 | "NOT" & Expr >> 3
			      | '(' & Expr & ')' | ['a'..'z']
			Start = Expr & ';'
			""", ["a", "b", " OR ", " AND ", "NOT ", "(", ")", ";", " "], true,
			[("a OR ", "a)"), ("a AND ", "a)"), ("NOT a AND ", "a)")]),

		new("a climb read inside another", """
			Cmp   = Cmp & '<' & Cmp << 1 | Sum
			Sum   = Sum & '+' & Sum << 1 | Sum & '*' & Sum << 2 | ['0'..'9'] | '(' & Cmp & ')'
			Start = Cmp & ';'
			""", ["1", "+", "*", "<", "(", ")", ";"], true,
			[("1<", "1)"), ("1+", "1)"), ("1*1<", "1)")]),

		new("a guard after the call reads its value", Calculator + """
			Start : @int = e: Expr & when @(e == 13) & ';' => @(e)
			""", ["2", "3", "6", "*", "^", "+", "(", ")", ";", "2*3^2"], true,
			[("2*", "3)")]),

		new("a prefix weaker than an operand, with a guard after the call", WeakPrefix + """
			Start : @int = e: Expr & when @(e == 0) & ';' => @(e)
			""", ["1", "2", "+", "*", "-", ";", ")", "1*-1+1;", "2*-1+2;"], false, []),

		new("a prefix weaker than an operand, nothing reading the value", WeakPrefix + """
			Start : @int = e: Expr & ';' & ';' => @(e)
			""", ["1", "2", "+", "*", "-", ";", ")", "1*-1+1;"], false, []),

		new("a prefix at the highest power, with a guard after the call", WeakPrefix.Replace("'-' & o: Expr >> 1", "'-' & o: Expr >> 4") + """
			Start : @int = e: Expr & when @(e == 0) & ';' => @(e)
			""", ["1", "2", "+", "*", "-", ";", ")", "1*-1+1;", "2*-1+2;"], true,
			[("1+", "1)"), ("-1*", "1)")]),

		new("a rule that says what it expected", Calculator.Replace("Expr : @int =", "Expr : @int on fail \"Expected an expression.\" =") + """
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "+", "*", "^", "(", ")", ";", " "], true,
			[("1^", "1)")]),

		new("published positional", Calculator + """
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "+", "*", "^", "(", ")", ";", " "], true,
			[("1+", "1)")], Positional: true),

		new("a climb published itself", Itself, ["1", "23", " ", "+", "-", "*", "/", "%", "^", "(", ")"], true,
			[("1 + ", "1 +"), ("1+", "1+"), ("(1 + 2) * 3 - 4 / 5 ^ 2 + ", "6 +"), ("(1 + 2) * 3 - 4 / 5 ^ 2 + ", "6 )"), ("1 * ", "(")]),

		new("a climb published itself, positional", Itself, ["1", "23", " ", "+", "-", "*", "(", ")"], true,
			[("1 + ", "1 +")], Positional: true),

		// The shipped example's grammar, its power written as a product: Std's rules, a substitution, braces. Its
		// calls are braced already and it is linear without the pass; the pass seals it, which takes its ways.
		new("the shipped calculator", """
			trivia = Std.Spacing?

			Value : @int = d: Std.Digits => @(int.Parse(d))

			Expr : Value = left: Expr & '+' & right: Expr  << 1 => @(left + right)
			             | left: Expr & '-' & right: Expr  << 1 => @(left - right)
			             | left: Expr & '*' & right: Expr  << 2 => @(left * right)
			             | left: Expr & '/' & right: Expr  << 2 => @(right == 0 ? 0 : left / right)
			             | left: Expr & '^' & right: Expr  >> 3 => @(left * right)
			             | '-' & operand: Expr             >> 3 => @(-operand)
			             | '(' & inner: Expr & ')'              => @(inner)
			             | value: Value                         => @(value)

			Whole : Value = { e: Expr } => @(e)

			IntNumber : @int = d: Std.Digits => @(int.Parse(d))
			""", ["1", "23", " ", "+", "-", "*", "/", "^", "(", ")"], true,
			[("1 + ", "1 +")], Publish: "parse Whole with (Value = IntNumber) as ParseStart", Reference: false, Bare: true),

		// The review's probes: braces and a look in a sealed climb's body, whose choices need their ways to read at all.
		new("braces in a head, published itself", """
			Start : @int = l: Start & '+' & r: Start << 1 => @(l + r) | t: { ('x' & 'y' | 'x') & 'y' } => @(t.Length)
			""", ["x", "y", "xy", "+", ";"], true, [], Reference: false),

		new("braces in a head", """
			Expr  : @int = l: Expr & '+' & r: Expr << 1 => @(l + r) | t: { ('x' & 'y' | 'x') & 'y' } => @(t.Length)
			Start : @int = e: Expr & ';' => @(e)
			""", ["x", "y", "xy", "+", ";"], true, [], Reference: false),

		new("a look in a head", """
			Expr  : @int = l: Expr & '+' & r: Expr << 1 => @(l + r) | ?=(('x' & 'y' | 'x') & 'y') & t: ['x'..'y']+ => @(t.Length)
			Start : @int = e: Expr & ';' => @(e)
			""", ["x", "y", "xy", "+", ";"], true, [], Reference: false),

		new("braces in a tail", """
			Expr  : @int = l: Expr & { ('-' & '-' | '-') & '-' } & r: Expr << 1 => @(l + r) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "-", "--", ";"], true, [], Reference: false),

		new("a climb passed to a parameterized rule", """
			Expr  = Expr & '+' & Expr << 1 | ['0'..'9']
			P(x)  = x & '+' & '1' & 'z'
			Start = P(Expr)
			""", ["1", "+", "z", "1+1z"], false, [], Reference: false),

		new("a back-reference after the call", """
			Expr  = Expr & '+' & Expr << 1 | '!' & Expr >> 2 | ['0'..'9']
			Start = $t: Expr & '=' & $t
			""", ["1", "+", "!", "=", "1+1=1+1", "1+1=1"], true, [], Reference: false),

		// Publications other than a parse: every occurrence (what follows is anything, so never sealed), the
		// elements of a yield, and segments joined by `eos`. A find and a yield are read by machines the seal and
		// the braces do not reach (their text is the same either way); segments are read by the reader, sealed.
		new("a climb found", """
			Start : @int = l: Start & '+' & r: Start << 1 => @(l + r) | d: ['0'..'9'] => @(int.Parse(d))
			""", ["1", "2", "+", " ", "x"], false, [], Reference: false, Kind: "find"),

		new("a climb in a yielded element", """
			Expr  : @int = l: Expr & '+' & r: Expr << 1 => @(l + r) | d: ['0'..'9'] => @(int.Parse(d))
			Item  : @int = e: Expr & ';' => @(e)
			Items : @int[] = Item*
			""", ["1", "2", "+", ";", "x"], false, [], Reference: false, Kind: "yield"),

		new("a climb before eos", """
			Expr  : @int = l: Expr & '+' & r: Expr << 1 => @(l + r) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & eos & ';' => @(e)
			""", ["1", "2", "+", ";", "|"], true, [], Reference: false, Kind: "segments"),

		new("what follows begins with an operator", Calculator + """
			Start : @int = e: Expr & ('+' & '!')? & ';' => @(e)
			""", ["1", "+", "*", "!", ";", ")"], false, []),

		new("operators of two strengths begin alike", """
			Expr  = Expr & '-' & Expr << 1 | Expr & "->" & Expr << 2 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "-", "->", ">", ";", ")"], true,
			[("1-", "1)"), ("1->", "1)")]),

		// Operators that begin alike, told apart by their words and by what an operand can begin with.
		new("a C-like table published bare", CLike + """
			Start : @int = e: Expr & ';' => @(e)
			""", COperators, true,
			[
				("1-", "1)"), ("1<", "1)"), ("1<<", "1)"), ("1<=", "1)"), ("1==", "1)"), ("1=", "1)"), ("1&&", "1)"), ("1&", "1)"),
				("1<<1<1==1&&", "1)"),
			]),

		new("a C-like table, with a guard after the call", CLike + """
			Start : @int = e: Expr & when @(e == 10) & ';' => @(e)
			""", COperators, true,
			[("1<", "1)")]),

		new("a C-like table published itself", CLike.Replace("Expr", "Start"), COperators, true,
			[("1 - ", "1 -"), ("1<<", "1<"), ("1 == 1 <= ", "1 <"), ("1&&1|", "1&")]),

		new("a C-like table published itself, positional", CLike.Replace("Expr", "Start"), COperators, true,
			[("1 <= ", "1 <")], Positional: true),

		new("keywords that begin alike", """
			wordboundary = ['a'..'z' | 'A'..'Z']
			trivia = { ' '* }

			Expr  = Expr & "OrElse" & Expr << 1 | Expr & "AndAlso" & Expr << 2 | Expr & "Or" & Expr << 3 | Expr & "And" & Expr << 4
			      | "Not" & Expr >> 5 | '(' & Expr & ')' | ['a'..'z']
			Start = Expr & ';'
			""", ["a", "b", " ", "Or", "OrElse", "And", "AndAlso", "Else", "Also", "Not", " Or ", " OrElse ", "(", ")", ";"], true,
			[("a OrElse ", "a)"), ("a Or ", "a)"), ("a AndAlso ", "a)"), ("a And ", "a)")]),

		new("keywords that begin alike, ignoring case", """
			wordboundary = ['a'..'z' | 'A'..'Z']
			trivia = { ' '* }

			Expr  = Expr & "orelse"i & Expr << 1 | Expr & "or"i & Expr << 2 | "not"i & Expr >> 3 | '(' & Expr & ')' | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "2", " ", "or", "OR", "orelse", "OrElse", "else", "not", " or ", "(", ")", ";"], true,
			[("1 ORELSE ", "1)"), ("1 or ", "1)")]),

		new("operators spelled with a look and glued", """
			trivia = { ' '* }

			Expr  = Expr & '|' & ?!'|' & Expr << 3 | Expr & "||" & Expr << 1 | Expr & '<' ~ '<' & Expr << 5 | Expr & '<' & Expr << 4
			      | ['0'..'9']
			Start = Expr & ';'
			""", ["1", " ", "|", "||", "<", "<<", "< <", ";", ")"], true,
			[("1|", "1)"), ("1<<", "1)"), ("1<", "1)")], Reference: false),

		new("a choice of operators in a tail, the longer first", """
			trivia = { ' '* }

			Expr  = Expr & ("<=" | '<') & Expr << 1 | Expr & '+' & Expr << 2 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", " ", "<", "=", "<=", "+", ";", ")"], true,
			[("1<", "1)"), ("1<=", "1)")]),

		// A shorter word that may end what reads it is settled only written after the longer one: tried first, it
		// holds, what follows fails at the character the longer one goes on with, and only the way back reads that.
		new("a choice of operators in a tail, the shorter first", """
			trivia = { ' '* }

			Expr  = Expr & ('<' | "<=") & Expr << 1 | Expr & '+' & Expr << 2 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", " ", "<", "=", "<=", "+", ";", ")"], false,
			[("1<=", "1)")]),

		new("a postfix operator after the binary one it begins", """
			Expr  = Expr & "!=" & Expr << 2 | Expr & '!' << 1 | ['a'..'z']
			Start = Expr & ';'
			""", ["a", "b", "!", "=", "!=", ";", ")"], true,
			[("a!=", "a)"), ("a!!=", "a)")]),

		new("a postfix operator before the binary one it begins", """
			Expr  = Expr & '!' << 1 | Expr & "!=" & Expr << 2 | ['a'..'z']
			Start = Expr & ';'
			""", ["a", "b", "!", "=", "!=", ";", ")"], false,
			[("a!=", "a)")]),

		// Written after it but stronger: inside the operand of `!=` the ceiling lets only the postfix be read, and
		// `a!=b!=c;` is read as `(a != b) != c` only by giving that postfix back to the loop outside.
		// The review's probes of the order and the strengths: a shorter word that may end what reads it beside longer ones.
		new("what follows the call begins with what the longer operator goes on with", """
			Expr  : @int = l: Expr & "!=" & r: Expr << 2 => @(l * 5 + r) | l: Expr & '!' << 1 => @(l + 3) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & "=1;" => @(e)
			""", ["1", "2", "!", "=", "!=", "=1;", ";"], false, []),

		new("a postfix keyword after the one it begins, the boundary a chain of calls", """
			Letter = ['a'..'z']
			wordboundary = Letter
			trivia = { ' '* }

			Expr  : @int = l: Expr & "isnt" & r: Expr << 2 => @(l * 5 + r) | l: Expr & "is" << 1 => @(l + 3) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e % 3 == 0) & ';' => @(e)
			""", ["1", "2", " ", "is", "isnt", "nt", "n", ";"], true, []),

		new("three operators that begin alike, the longest first and strongest", """
			Expr  : @int = l: Expr & "!==" & r: Expr << 3 => @(l * 7 + r) | l: Expr & "!=" & r: Expr << 2 => @(l * 5 + r)
			             | l: Expr & '!' << 1 => @(l + 3) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e % 3 == 0) & ';' => @(e)
			""", ["1", "2", "!", "=", "!=", "!==", ";", ")"], true, []),

		new("a postfix operator after a binary one to the right of the same strength", """
			Expr  : @int = l: Expr & "!=" & r: Expr >> 2 => @(l * 5 + r) | l: Expr & '!' << 2 => @(l + 3) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e % 3 == 0) & ';' => @(e)
			""", ["1", "2", "!", "=", "!=", ";", ")"], true, []),

		new("a postfix operator after a weaker binary one to the right", """
			Expr  : @int = l: Expr & "!=" & r: Expr >> 1 => @(l * 5 + r) | l: Expr & '!' << 2 => @(l + 3) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e % 3 == 0) & ';' => @(e)
			""", ["1", "2", "!", "=", "!=", ";", ")"], false, []),

		new("a postfix operator with a ceiling between it and the binary one", """
			Expr  : @int = l: Expr & "!=" & r: Expr << 3 => @(l * 5 + r) | l: Expr & '*' & r: Expr << 2 => @(l * r + 1)
			             | l: Expr & '!' << 1 => @(l + 3) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e % 3 == 0) & ';' => @(e)
			""", ["1", "2", "!", "=", "!=", "*", ";", ")"], true, []),

		new("a prefix, a postfix and a binary operator spelled alike", """
			Expr  : @int = l: Expr & "!=" & r: Expr << 2 => @(l * 5 + r) | l: Expr & '!' << 1 => @(l + 3)
			             | '!' & o: Expr >> 3 => @(o * 2 + 1) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e % 3 == 0) & ';' => @(e)
			""", ["1", "2", "!", "=", "!=", ";", ")"], true, []),

		// `a!!` is `(a!)!` as well as `a !!`, and a turn can begin with `!`: refused, not sealed.
		new("two postfix operators, one twice the other", """
			Expr  : @int = l: Expr & "!!" << 3 => @(l * 2) | l: Expr & "!=" & r: Expr << 2 => @(l * 5 + r)
			             | l: Expr & '!' << 1 => @(l + 3) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e % 3 == 0) & ';' => @(e)
			""", ["1", "2", "!", "=", "!=", "!!", ";", ")"], false, []),

		new("two postfix operators, one twice the other, a binary one to the right between", """
			Expr  : @int = l: Expr & "!!" << 3 => @(l * 2) | l: Expr & "!=" & r: Expr >> 2 => @(l * 5 + r)
			             | l: Expr & '!' << 2 => @(l + 3) | l: Expr & '+' & r: Expr << 1 => @(l + r) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e % 3 == 0) & ';' => @(e)
			""", ["1", "2", "!", "=", "!=", "!!", "+", ";", ")"], false, []),

		new("a postfix operator after the binary one it begins, published itself", """
			Start : @int = l: Start & "!=" & r: Start << 2 => @(l * 5 + r) | l: Start & '!' << 1 => @(l + 3)
			             | l: Start & '+' & r: Start << 2 => @(l + r) | d: ['0'..'9'] => @(int.Parse(d))
			""", ["1", "2", "!", "=", "!=", "+", ";"], true, []),

		// A look that refuses two characters says nothing of one: `1||1;` is `1 | (|1)` as well as `1 || 1`.
		new("a look that refuses an operator of two characters", """
			Expr  : @int = l: Expr & '|' & ?!"|x" & r: Expr << 1 => @(l + r) | l: Expr & "||" & r: Expr << 2 => @(l * 10 + r)
			             | '|' & o: Expr >> 3 => @(o + 5) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e == 11) & ';' => @(e)
			""", ["1", "2", "|", "||", "|x", "x", ";", ")"], false, []),

		new("a postfix operator after the binary one it begins, and stronger", """
			Expr  = Expr & "!=" & Expr << 1 | Expr & '!' << 2 | ['a'..'z']
			Start = Expr & ';'
			""", ["a", "b", "!", "=", "!=", ";", ")"], false,
			[("a!=", "a)")]),

		new("a base in braces in a C-like climb", """
			trivia = { ' '* }

			Expr  : @int = l: Expr & '-' & r: Expr << 1 => @(l - r) | l: Expr & "->" & r: Expr << 2 => @(l * 10 + r)
			             | l: Expr & '<' & r: Expr << 3 => @(l < r ? 1 : 0) | l: Expr & "<<" & r: Expr << 4 => @(l + r)
			             | t: { ['a'..'z']+ & 's' } => @(t.Length)
			Start : @int = e: Expr & ';' => @(e)
			""", ["as", "bs", "abs", "a", "s", " ", "-", "->", ">", "<", "<<", ";"], true,
			[("as->", "as)"), ("as<", "as)")], Reference: false),

		// The rest of the class: pairs that have two readings, and pairs the words do not settle.
		new("a unary operator that begins a binary one, with a guard after the call", """
			Expr  : @int = l: Expr & "&&" & r: Expr << 1 => @(l + r + 100) | l: Expr & '&' & r: Expr << 2 => @(l + r)
			             | '&' & o: Expr >> 3 => @(o + 10) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e == 12) & ';' => @(e)
			""", ["1", "2", "&", "&&", ";", ")"], false,
			[]),

		new("a unary minus with a postfix decrement", """
			Expr  = Expr & '-' & Expr << 1 | Expr & "--" << 2 | '-' & Expr >> 3 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "-", "--", ";", ")"], false,
			[("1-", "1)")]),

		new("an operator written with trivia between its characters", """
			trivia = { ' '* }

			Expr  = Expr & '-' & Expr << 1 | Expr & '-' & '>' & Expr << 2 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", " ", "-", ">", "->", "- >", ";", ")"], false,
			[("1-", "1)")]),

		new("one operator at two strengths", """
			Expr  = Expr & '+' & Expr << 1 | Expr & '+' & Expr << 2 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "+", ";", ")"], false,
			[]),

		new("trivia that can begin what the longer operator goes on with", """
			trivia = { (' ' | '#' & ['a'..'z']*)* }

			Expr  : @int = l: Expr & "-#" & r: Expr << 2 => @(l * 10 + r) | l: Expr & '-' & r: Expr << 1 => @(l - r)
			             | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e == -1) & ';' => @(e)
			""", ["1", "2", " ", "-", "#", "-#", "#ab", ";", ")"], false,
			[("1-", "1)")]),

		new("what follows the call begins with an operator that begins alike", """
			Expr  = Expr & '-' & Expr << 1 | Expr & "->" & Expr << 2 | ['0'..'9']
			Start = Expr & ("->" & 'x')? & ';'
			""", ["1", "-", "->", ">", "x", ";", ")"], false,
			[("1-", "1)")]),

		new("an operator read by a rule against the same operator written out, with a guard after the call", """
			Minus = '-' ~ '>'

			Expr  : @int = l: Expr & Minus & r: Expr << 1 => @(l - r) | l: Expr & "->" & r: Expr << 2 => @(l * 10 + r)
			             | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & when @(e == 12) & ';' => @(e)
			""", ["1", "2", "-", ">", "->", ";", ")"], false,
			[]),

		new("a C-like table with a weak prefix, with a guard after the call",
			CLike.Replace("'-' & o: Expr          >> 12", "'-' & o: Expr          >> 1 ") + """
			Start : @int = e: Expr & when @(e == 0) & ';' => @(e)
			""", COperators, false,
			[]),

		new("a guard in a tail", """
			Expr  : @int = l: Expr & '+' & r: Expr & when @(r < 5) << 1 => @(l + r) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "7", "+", ";", ")"], false, []),
	];

	public static TheoryData<string> Names => new(Rows.Select(static row => row.Name));

	public static TheoryData<string> Braced => new(Rows.Where(static row => row.Committed && row.Chains.Length > 0).Select(static row => row.Name));

	public static TheoryData<string> Unreached => new(Rows.Where(static row => !row.Committed && row.Chains.Length > 0).Select(static row => row.Name));

	/// <summary>
	/// Every input answered with the braces as without them — whether, how far, the value and the
	/// message — by methods and by the engine, and accepted or refused as the reference interpreter
	/// says; and the braces put in exactly where the row says they are.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_input_is_answered_as_without_the_braces_and_as_the_reference_answers_it(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Published;

		// The reference interpreter has no guards and no Std: such a row is held to the parser without the braces only.
		var held    = row.Reference && !row.Grammar.Contains("when", StringComparison.Ordinal) ? Normalized(grammar) : null;
		var differ  = Differences(
			row, grammar, ceilings: true,
			reference: held is null ? null : (held, held.Rules.First(static rule => rule.Name == "Start")));

		Assert.True(differ.Count == 0, string.Join("\n", differ));

		// The reader is where the braces or the seal show; the engine resumes its ways rather than reading the
		// call again, and a rule sealed for the reader leaves the engine's text as it was.
		var braced = Source(grammar, direct: true, counts: false, commit: true) != Source(grammar, direct: true, counts: false, commit: false);

		Assert.True(braced == row.Committed, $"{name}: braced or sealed {braced}, expected {row.Committed}");
	}

	/// <summary>
	/// With the ceilings turned off the parser reads the same text in other groupings that end where the
	/// first did, and the guard after the call accepts one the braces never offer it: the parsers with and
	/// without the braces disagree, so the differential above sees a pass whose premise is broken.
	/// </summary>
	/// <remarks>
	/// Asked of the calculator's row only. On the C-like table with a guard after the call it finds nothing, and that
	/// is the guard's weakness, not a hole: the inputs it accepts are not ones another grouping reaches, so the second
	/// readings the ceilings would forbid never meet a guard that tells them from the first.
	/// </remarks>
	[Fact]
	public void Without_ceilings_the_braces_change_an_answer_and_the_differential_sees_it()
	{
		var row     = Rows.Single(static one => one.Name == "a guard after the call reads its value");
		var grammar = row.Published;
		var differ  = Differences(row, grammar, ceilings: false, reference: null);

		TestContext.Current.SendDiagnosticMessage(string.Join("\n", differ.Take(3)));

		Assert.NotEmpty(differ);
	}

	/// <summary>
	/// With a prefix that reads its operand below the strongest operand let through, the call is braced and
	/// the guard after it no longer sees the second grouping (<c>1*-1+1;</c> accepted without the braces,
	/// refused with them): the differential sees a pass that leaves out the condition on prefixes.
	/// </summary>
	[Theory]
	[InlineData("a prefix weaker than an operand, with a guard after the call")]
	[InlineData("a C-like table with a weak prefix, with a guard after the call")]
	public void With_a_weak_prefix_let_through_the_braces_change_an_answer_and_the_differential_sees_it(string name)
	{
		var row = Rows.Single(one => one.Name == name);

		GrammarNormalizer.PrefixPowersUnasked.Value = true;

		try
		{
			var braced = Source(row.Published, direct: true, counts: false, commit: true) != Source(row.Published, direct: true, counts: false, commit: false);
			var differ = Differences(row, row.Published, ceilings: true, reference: null);

			TestContext.Current.SendDiagnosticMessage(string.Join("\n", differ.Take(3)));

			Assert.True(braced, "the call should be braced once the condition is left out");
			Assert.NotEmpty(differ);
		}
		finally
		{
			GrammarNormalizer.PrefixPowersUnasked.Value = false;
		}
	}

	/// <summary>
	/// With every choice and repetition of a sealed climb's body written without a way, braces and looks
	/// included, the rows with braces or a look in a sealed body read otherwise (<c>xy</c> refused where it was
	/// accepted): the differential sees a seal wider than the proof.
	/// </summary>
	[Theory]
	[InlineData("braces in a head, published itself")]
	[InlineData("braces in a head")]
	[InlineData("a look in a head")]
	[InlineData("braces in a tail")]
	public void With_braces_and_looks_sealed_too_an_answer_changes_and_the_differential_sees_it(string name)
	{
		var row = Rows.Single(one => one.Name == name);

		Assert.Empty(Differences(row, row.Published, ceilings: true, reference: null));

		GrammarNormalizer.SealedUnderBraces.Value = true;

		try
		{
			var differ = Differences(row, row.Published, ceilings: true, reference: null);

			TestContext.Current.SendDiagnosticMessage(string.Join("\n", differ.Take(2)));

			Assert.NotEmpty(differ);
		}
		finally
		{
			GrammarNormalizer.SealedUnderBraces.Value = false;
		}
	}

	/// <summary>
	/// Each condition the words of operators are held to, left out for this test, lets the pass brace or seal a row
	/// whose operators the words do not settle, and the differential finds the input then answered otherwise: a
	/// shorter word that may end what reads it, written first (<c>1&lt;=1;</c>, <c>a!=a;</c>), or written after the longer
	/// one in a loop but stronger (<c>a!=b!=a;</c>); a call taken to read one character and no more (<c>1-&gt;2;</c>, read
	/// by <c>Minus</c>); a shorter word apart whatever its alternative reads next (<c>1&amp;&amp;1;</c>, with a unary
	/// <c>&amp;</c>); what follows a word asked without the trivia before it (<c>1-#2;</c>); what follows the choice not
	/// asked at all (<c>1!=1;</c> before <c>"=1;"</c>); a look that refuses two characters taken to refuse the first
	/// (<c>1||1;</c>).
	/// </summary>
	[Theory]
	[InlineData("order",    "a choice of operators in a tail, the shorter first", "1<=1;")]
	[InlineData("order",    "a postfix operator before the binary one it begins", "a!=a;")]
	[InlineData("strength", "a postfix operator after the binary one it begins, and stronger", "a!=b!=a;")]
	[InlineData("pseudo",   "an operator read by a rule against the same operator written out, with a guard after the call", "1->2;")]
	[InlineData("after",    "a unary operator that begins a binary one, with a guard after the call", "1&&1;")]
	[InlineData("seam",     "trivia that can begin what the longer operator goes on with", "1-#2;")]
	[InlineData("follow",   "what follows the call begins with what the longer operator goes on with", "1!=1;")]
	[InlineData("refused",  "a look that refuses an operator of two characters", "1||1;")]
	public void With_a_condition_on_words_left_out_an_answer_changes_and_the_differential_sees_it(string left, string name, string input)
	{
		var row  = Rows.Single(one => one.Name == name);
		var flag = left switch
		{
			"order"    => GrammarNormalizer.ShorterFirstUnasked,
			"strength" => GrammarNormalizer.StrengthsUnasked,
			"pseudo"   => GrammarNormalizer.PseudoWordsAfter,
			"after"    => GrammarNormalizer.AfterUnasked,
			"follow"   => GrammarNormalizer.FollowingUnasked,
			"refused"  => GrammarNormalizer.FirstLookedCharacter,
			_          => GrammarNormalizer.InnerSeamUnasked,
		};

		flag.Value = true;

		try
		{
			var withPass    = Source(row.Published, direct: true, counts: false, commit: true);
			var withoutPass = Source(row.Published, direct: true, counts: false, commit: false);
			var differ      = Differences(row, row.Published, ceilings: true, reference: null);

			TestContext.Current.SendDiagnosticMessage(string.Join("\n", differ.Take(3)));

			Assert.True(withPass != withoutPass, "the call should be braced or the rule sealed once the condition is left out");
			Assert.NotEqual(Answer(EmittedCode.Compile(withoutPass), input), Answer(EmittedCode.Compile(withPass), input));
			Assert.NotEmpty(differ);
		}
		finally
		{
			flag.Value = false;
		}
	}

	/// <summary>
	/// What the check of publications guards cannot be shown by an answer today: a <c>find</c> — the one kind it refuses
	/// — is compiled by the engine, with no reader for the seal to reach, so with the check left out the found climb's
	/// text and every answer stay as they were. This pins that, so that a reader for <c>find</c>, which would make the
	/// check matter, is noticed here.
	/// </summary>
	[Fact]
	public void A_find_is_not_read_by_the_reader_so_the_check_of_publications_changes_nothing_yet()
	{
		var row = Rows.Single(static one => one.Name == "a climb found");

		GrammarNormalizer.PublicationsUnasked.Value = true;

		try
		{
			var text = Source(row.Published, direct: true, counts: false, commit: true);

			Assert.DoesNotContain("public int Read_Start(", text, StringComparison.Ordinal);
			Assert.Equal(Source(row.Published, direct: true, counts: false, commit: false), text);
			Assert.Empty(Differences(row, row.Published, ceilings: true, reference: null));
		}
		finally
		{
			GrammarNormalizer.PublicationsUnasked.Value = false;
		}
	}

	/// <summary>
	/// The engine's cost on the owner's chain, refused after its last term: a report, not an assertion. The seal is the
	/// reader's; the engine keeps its ways on an arena and resumes them rather than reading the call again, and it
	/// has no counters of rule entries, so this is wall time, the best of five, at four lengths.
	/// </summary>
	[Fact]
	public void The_engine_reads_the_owners_chain_in_this_time()
	{
		var row    = Rows.Single(static one => one.Name == "a climb published itself");
		var engine = EmittedCode.Compile(Source(row.Published, direct: false, counts: false, commit: true));
		var reader = EmittedCode.Compile(Source(row.Published, direct: true, counts: false, commit: true));
		var lines  = new List<string>();

		foreach (var n in new[] { 250, 500, 1000, 2000 })
		{
			var input = string.Concat(Enumerable.Repeat("1 + ", n)) + "1 +";

			lines.Add($"n={n}: engine {Best(engine, input):F3} ms, reader {Best(reader, input):F3} ms");
		}

		TestContext.Current.SendDiagnosticMessage(string.Join("; ", lines));

		static double Best(Assembly assembly, string input)
		{
			var best = double.MaxValue;

			for (var round = 0; round < 6; round++)
			{
				var watch = System.Diagnostics.Stopwatch.StartNew();

				Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

				if (round > 0)
					best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
			}

			return best;
		}
	}

	/// <summary>
	/// A long chain refused after its last term: read in rule entries linear in its length with
	/// the braces, and in entries that grow with its square without them.
	/// </summary>
	/// <remarks>
	/// Counted where a replay calls every turn again (<c>Machine.CallsOpeningTurnsAgain</c>), with the
	/// braces and without them, so that the braces are what is measured: a replay that steps over the
	/// finished turns of a chain that builds reads it in entries linear in its length without them as
	/// well (<see cref="FinishedTurnStepTests"/>).
	/// </remarks>
	[Theory]
	[MemberData(nameof(Braced))]
	public void A_long_chain_refused_after_its_last_term_is_read_in_entries_linear_in_its_length(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Published;
		var with    = EmittedCode.Compile(
			Source(grammar, direct: true, counts: true, commit: true, again: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]);
		var without = EmittedCode.Compile(
			Source(grammar, direct: true, counts: true, commit: false, again: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]);
		var failed  = new List<string>();

		foreach (var chain in row.Chains)
		{
			var braced = Ladder(with, chain);
			var bare   = Ladder(without, chain);

			var line   = $"{name}, \"{chain.Turn}\": with the braces {string.Join(", ", braced)}; without them {string.Join(", ", bare)}";

			TestContext.Current.SendDiagnosticMessage(line);

			if (!Growth(braced).All(static ratio => ratio <= 2.3) ||
				!Growth(bare).All(ratio => row.Bare ? ratio <= 2.3 : ratio >= 3.5))
				failed.Add(line);
		}

		Assert.True(failed.Count == 0, "linear with the braces and quadratic without them, expected:\n" + string.Join("\n", failed));
	}

	/// <summary>
	/// A chain in a rule the pass does not reach is read as it was, and says how it grows: operators that begin alike
	/// and that their words do not tell apart — a unary operator that begins a binary one, a shorter word written
	/// before the longer one it begins and able to end what reads it, trivia between an operator's characters — are
	/// what is left of the class, still quadratic over characters.
	/// </summary>
	[Theory]
	[MemberData(nameof(Unreached))]
	public void A_chain_the_pass_does_not_reach_is_read_as_before(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var with    = EmittedCode.Compile(Source(row.Published, direct: true, counts: true, commit: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]);
		var without = EmittedCode.Compile(Source(row.Published, direct: true, counts: true, commit: false), "Grammar", symbols: ["DOTGRAM_COUNTS"]);

		foreach (var chain in row.Chains)
		{
			var reached = Ladder(with, chain);
			var bare    = Ladder(without, chain);

			TestContext.Current.SendDiagnosticMessage($"{name}, \"{chain.Turn}\": {string.Join(", ", bare)}");

			Assert.Equal(bare, reached);
		}
	}

	static List<string> Differences(Row row, string grammar, bool ceilings, (RecognitionGraph Graph, RuleSymbol Start)? reference)
	{
		var differ = new List<string>();

		foreach (var (direct, carrier) in Doors)
		{
			var braced = EmittedCode.Compile(Source(grammar, direct, counts: false, commit: true, ceilings: ceilings, carrier: carrier));
			var bare   = EmittedCode.Compile(Source(grammar, direct, counts: false, commit: false, ceilings: ceilings, carrier: carrier));
			var door   = (direct ? "reader" : "engine") + ", " + carrier;

			foreach (var input in Inputs(row))
			{
				var got      = Answer(braced, input, row.Kind);
				var expected = Answer(bare, input, row.Kind);

				if (got != expected && differ.Count < 10)
					differ.Add($"{row.Name}, {door}, \"{input}\": without the braces {expected} | with them {got}");

				// From a place as well: the second character, where the input has one.
				if (row.Positional && input.Length > 1 && Answer(braced, input, 1) is var fromGot && Answer(bare, input, 1) is var fromExpected &&
					fromGot != fromExpected && differ.Count < 10)
					differ.Add($"{row.Name}, {door}, \"{input}\" from 1: without the braces {fromExpected} | with them {fromGot}");

				if (reference is not { } held)
					continue;

				var parses = ReferenceInterpreter.Parses(held.Graph, held.Start, input);

				if (!got.StartsWith(parses ? "True" : "False", StringComparison.Ordinal) && differ.Count < 10)
					differ.Add($"{row.Name}, {door}, \"{input}\": the reference says {parses}, the parser {got}");
			}
		}

		return differ;
	}

	/// <summary>The rule entries of a chain of 64, 128, 256 and 512 turns and what ends it, refused.</summary>
	static long[] Ladder(Assembly parser, (string Turn, string Last) chain)
	{
		return [.. new[] { 64, 128, 256, 512 }.Select(n => Entries(parser, string.Concat(Enumerable.Repeat(chain.Turn, n)) + chain.Last))];
	}

	static IEnumerable<double> Growth(long[] ladder)
	{
		for (var i = 1; i < ladder.Length; i++)
			yield return (double)ladder[i] / ladder[i - 1];
	}

	/// <summary>The renderings every input is read by: the reader and the engine, each with both carriers.</summary>
	static readonly (bool Direct, CarrierKind Carrier)[] Doors =
	[
		(true,  CarrierKind.Immediate),
		(true,  CarrierKind.Deferred),
		(false, CarrierKind.Immediate),
		(false, CarrierKind.Deferred),
	];

	/// <summary>What a positional publication answers read from <paramref name="at"/>, as one line.</summary>
	static string Answer(Assembly assembly, string input, int at)
	{
		var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string), typeof(int)])!.Invoke(null, [input, at])!;

		return string.Join(" ", new[] { "IsSuccess", "Position", "Value", "Error" }.Select(name => match.GetType().GetProperty(name)!.GetValue(match)));
	}

	/// <summary>What a publication of the row's kind answers, as one line.</summary>
	static string Answer(Assembly assembly, string input, string kind)
	{
		try
		{
			switch (kind)
			{
				case "find":
					return string.Join(" ", EmittedCode.FoundAt(assembly, "Grammar", "FindStart", input)) + " | " +
						string.Join(" ", EmittedCode.Found(assembly, "Grammar", "FindStart", input));

				case "yield":
					return string.Join(" ", EmittedCode.Streamed(assembly, "Grammar", "Elements", input));

				case "segments":
				{
					var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(IReadOnlyList<string>)])!
						.Invoke(null, [input.Split('|')])!;

					return string.Join(" ", new[] { "IsSuccess", "Position", "Value", "Error" }.Select(name => match.GetType().GetProperty(name)!.GetValue(match)));
				}

				default:
					return Answer(assembly, input);
			}
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is FormatException refused)
		{
			return "refused: " + refused.Message;
		}
		catch (FormatException refused)
		{
			// A yield refuses while it is enumerated, outside the call that made the sequence.
			return "refused: " + refused.Message;
		}
	}

	/// <summary>Everything a publication answers, as one line: whether, how far, the value and the message.</summary>
	static string Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return $"{match.IsSuccess} {match.Position} {match.Value} {match.Error}";
	}

	/// <summary>The entries to every rule, reading one input that is refused.</summary>
	static long Entries(Assembly assembly, string input)
	{
		var type     = assembly.GetType("Grammar")!;
		var counters = new[] { type }
			.Concat(type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
			.SelectMany(static one => one.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && field.Name.StartsWith("CountEntered_", StringComparison.Ordinal))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

		return counters.Sum(static one => (long)one.GetValue(null)!);
	}

	/// <summary>Every piece alone and around a term, a few known shapes, and random runs of the pieces.</summary>
	static IEnumerable<string> Inputs(Row row)
	{
		var random = new Random(20261210 + row.Name.Length);
		var made   = new HashSet<string>(StringComparer.Ordinal)
		{
			"", "1;", "1+2*3;", "2*3^2;", "(2*3)^2;", "2*(3^2);", "1-2-3;", "1^2^3;", "-1^2;", "1+;", "1+1)", "(1;",
			"a OR b AND c;", "NOT a OR b;", "a OR;", "1<1+1*1;", "(1<1)*1;", "1->1-1;", "1+7+1;", "1+1+!;",
			"1*-1+1;", "2*-1+2;", "1*-1+1;;", "-1*1+1;", "1+-1*1;",
			"1 + 1 +", "(1 + 2) * 3 - 4 / 5 ^ 2 + 6", "(1", "1 + (2 * 3", "- - 1 ^ 2", "1 ^ 2 ^",
			"xy", "xy;", "xy+;x", "xy+xy;", "x+xy;", "1--1;", "1-1;", "1---1;", "1+1|;", "1|;", "1+|1;", "1 + 2 x 1+2", "1+2;3;", "1;2+;",
			"1<=1;", "1< =1;", "1<<=1;", "1<<1<1==1&&1;", "a!=a;", "a!=b!=a;", "a!!=b!=a;", "a!!=a;", "a! =a;", "1->2;", "1- >2;", "1&&1;", "1& &1;", "1-#2;",
			"1-#ab2;", "1--1;", "a OrElse b;", "a Or Else b;", "a OrElseb;", "a ORELSE b;", "abs->bs;", "as<<bs;",
		};

		foreach (var piece in row.Pieces)
		{
			made.Add(piece);
			made.Add(piece + ";");
			made.Add("1" + piece + "1;");
		}

		for (var i = 0; i < 1200; i++)
		{
			var built = new StringBuilder();

			for (var length = random.Next(1, 9); length > 0; length--)
				built.Append(row.Pieces[random.Next(row.Pieces.Length)]);

			made.Add(built.ToString());
		}

		return made;
	}

	/// <param name="again">Whether a replay calls every turn of a repetition again instead of stepping over those it could.</param>
	static string Source(
		string grammar, bool direct, bool counts, bool commit, bool ceilings = true, CarrierKind carrier = CarrierKind.Auto,
		bool again = false)
	{
		var flag = (AsyncLocal<bool>)typeof(GramCompiler).Assembly.GetType("DotGram.Grammar.Emit.Machine", throwOnError: true)!
			.GetField("CallsOpeningTurnsAgain", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

		flag.Value = again;

		try
		{
			var result = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName        = "Grammar",
				CSharpScanner    = RoslynCSharpScanner.Instance,
				Direct           = direct,
				CountRules       = counts,
				CommitClimbCalls = commit,
				WriteCeilings    = ceilings,
				Carrier          = carrier,
			});

			EmittedCode.Quiet(result.Diagnostics);

			return Assert.Single(result.Sources).Text;
		}
		finally
		{
			flag.Value = false;
		}
	}

	static RecognitionGraph Normalized(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}
}
