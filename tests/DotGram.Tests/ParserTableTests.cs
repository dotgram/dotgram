using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The pooled parser's value tables: one for each type a machine running on it builds, and none
/// cleared by a reading that built nothing.
/// </summary>
/// <remarks>
/// A lexical grammar reads every terminal that builds a value twice, once measured by the lexer and
/// once for its value, and both readings end in the parser's <c>Reset</c>. Each table there was a
/// clear per reading, and the tables were the whole file's value types, the syntax's included, which
/// a syntax read by methods never touches. A grammar of 26 value types paid ten times what a grammar
/// of two did for the same string token.
/// </remarks>
public sealed class ParserTableTests
{
	const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

	/// <summary>A string terminal whose value is read again, under syntax of three other value types read by methods.</summary>
	const string Lexical = """
		namespace Lex
		{
			trivia = none
			Str   : @string = '"' & rest: Rest => @(rest)
			Rest  : @string = parts: Piece* & '"' => @(string.Concat(parts))
			Piece : @string = text: { [^ '"' | '\\']+ } => @(text)
			                | '\\' & c: any => @(c)
		}
		trivia = { ' '* }
		Item  : @int    = s: Lex.Str => @(s.Length)
		Pair  : @long   = a: Item & ':' & b: Item => @((long)a * 1000 + b)
		Start : @double = pairs: Pair+ => @(global::System.Linq.Enumerable.Sum(pairs) / 1.0)
		parse Start
		""";

	/// <summary>A grammar the engine reads itself, for <c>find</c>: its own types keep their tables.</summary>
	const string Engine = """
		trivia = { ' '* }
		Start : @int = items: Item+ => @(items.Length)
		Item : @int = "a" => @(1)
		parse Start
		find Item as AnyItem
		""";

	/// <summary>
	/// The parser holds a table for what the machines that run on it build, and not for a type only
	/// the syntax's methods carry.
	/// </summary>
	[Theory]
	[InlineData(Lexical, true, "String")]
	[InlineData(Engine, false, "Int32")]
	public void The_parser_holds_a_table_only_for_the_types_its_machines_build(string grammar, bool lexical, string tables)
	{
		var owner  = Owner(grammar, lexical);
		var parser = owner.GetNestedType("Parser_DotGram", Flags)!;

		var held = parser.GetFields(Flags)
			.Where(static field => !field.IsStatic && Regex.IsMatch(field.Name, @"^_values\d+$"))
			.Select(static field => field.FieldType.GetElementType()!.Name)
			.Order(StringComparer.Ordinal);

		Assert.Equal(tables, string.Join(",", held));
	}

	/// <summary>The lexical fixture still reads its values: the tables it dropped were never read.</summary>
	[Fact]
	public void A_lexical_grammar_without_the_syntax_tables_still_builds_its_values()
	{
		var owner = Owner(Lexical, true);
		var match = owner.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, ["\"ab\":\"c\\\"d\" \"\":\"xyz\""])!;

		Assert.True((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);
		Assert.Equal(2003.0 + 3.0, (double)match.GetType().GetProperty("Value")!.GetValue(match)!);
	}

	/// <summary>
	/// A reading that built nothing — a measure — leaves the tables as they are, and one that built
	/// something clears exactly what it wrote.
	/// </summary>
	/// <remarks>
	/// What is pinned is that the return comes before the clears: a measure writes no slot, so its
	/// reset reads no table. A clear over no slots would be the same values and the same cost per
	/// table that made a grammar of many types slow, so it is told apart here by the tables being
	/// absent. The second half is the old contract, unchanged —
	/// the slots used are emptied and the links put back to −1 — so that the early return is not
	/// mistaken for a reset that stopped clearing.
	/// </remarks>
	[Fact]
	public void Reset_returns_at_once_after_a_reading_that_built_nothing()
	{
		var owner  = Owner(Lexical, true);
		var type   = owner.GetNestedType("Parser_DotGram", Flags)!;
		var parser = owner.GetMethod("Recycled_DotGram", Flags)!.Invoke(null, null)!;
		var reset  = type.GetMethod("Reset", Flags)!;

		var values  = type.GetField("_values", Flags)!;
		var typed   = type.GetFields(Flags).Single(static field => !field.IsStatic && field.FieldType == typeof(string[]) && Regex.IsMatch(field.Name, @"^_values\d+$"));
		var heads   = type.GetField("_linkHeads", Flags)!;
		var nexts   = type.GetField("_linkNexts", Flags)!;
		var used    = type.GetField("_valuesUsed", Flags)!;
		var linked  = type.GetField("LinkedUpTo", Flags)!;
		var sentinel = new object();

		void Plant()
		{
			values.SetValue(parser, new object?[] { sentinel, sentinel });
			typed.SetValue(parser, new[] { "kept", "kept" });
			heads.SetValue(parser, new[] { 5, 5 });
			nexts.SetValue(parser, new[] { 7, 7 });
			linked.SetValue(parser, 2);
		}

		// A measure: nothing materialized, so no table is touched at all — not even cleared over
		// nothing, which a table that is not there would answer with an exception — and the
		// cursor still goes back.
		foreach (var table in new[] { values, typed, heads, nexts })
			table.SetValue(parser, null);

		used.SetValue(parser, 0);
		linked.SetValue(parser, 2);
		reset.Invoke(parser, null);

		Assert.Null(values.GetValue(parser));
		Assert.Equal(0, linked.GetValue(parser));

		// A materialization of one slot: that slot is emptied in every table, and only that one.
		Plant();
		used.SetValue(parser, 1);
		reset.Invoke(parser, null);

		Assert.Equal([null, sentinel], (object?[])values.GetValue(parser)!);
		Assert.Equal([null!, "kept"], (string[])typed.GetValue(parser)!);
		Assert.Equal([-1, 5], (int[])heads.GetValue(parser)!);
		Assert.Equal([-1, 7], (int[])nexts.GetValue(parser)!);
		Assert.Equal(0, used.GetValue(parser));
		Assert.Equal(0, linked.GetValue(parser));
	}

	static Type Owner(string grammar, bool lexical)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", Lexical = lexical, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(compiled.Diagnostics, static one => one.Severity != GramSeverity.Info);

		return EmittedCode.Compile(Assert.Single(compiled.Sources).Text).GetType("Grammar")!;
	}
}
