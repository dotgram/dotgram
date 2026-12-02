using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule whose value may be absent, <c>: @T?</c> (§4.1): an alternative that yields no value yields null, an array of
/// <c>T</c> leaves out the nulls of such a rule, and an array of <c>T?</c> keeps them.
/// </summary>
public sealed class AbsentValueTests
{
	const string Pieces =
		"Key  : @string  = k: ['a'..'z']+ => @(\"K\" + k)\n" +
		"Num  : @string  = d: ['0'..'9']+ => @(\"N\" + d)\n" +
		"Item : @string? = Key | Num | '-'\n";

	const string Numbers = "Num : @int? = d: ['0'..'9']+ => @(int.Parse(d)) | '-'\n";

	const string Counted = "Num : @int = d: ['0'..'9']+ => @(int.Parse(d))\nItem : @int? = Num | '-'\n";

	/// <summary>Each grammar, the rule it publishes, and inputs with the value each is read as.</summary>
	static readonly (string Grammar, string Rule, (string Input, string Value)[] Reads)[] Cases =
	[
		// An operand on each alternative but one, which yields nothing: null.
		(Pieces, "Item", [("ab", "Kab"), ("12", "N12"), ("-", "null")]),
		(Counted, "Item", [("12", "12"), ("-", "null")]),

		// `none` reads nothing, and so yields nothing.
		("Key : @string = k: ['a'..'z']+ => @(k)\nItem : @string? = Key | none\nStart : @string? = i: Item & ';' => i\n", "Start",
			[("ab;", "ab"), (";", "null")]),

		// An operand that may be skipped is the operand where it was read and null where it was not.
		("Key : @string = k: ['a'..'z']+ => @(k)\nOpt : @string? = Key? & ';'\n", "Opt", [("ab;", "ab"), (";", "null")]),

		// Beside the author's `=>`, an alternative that yields nothing; and the author's own null.
		(Numbers, "Num", [("7", "7"), ("-", "null")]),
		("Num : @int? = d: ['0'..'9']+ => @(int.Parse(d)) | '-' => @(null)\n", "Num", [("7", "7"), ("-", "null")]),

		// An array of the value leaves the nulls out, one alone and in a repetition alike; an array of the optional keeps them.
		(Pieces + "Items : @string[] = Item & (';' & Item)*\n", "Items", [("ab;-;12", "[Kab,N12]"), ("-", "[]"), ("-;-", "[]")]),
		(Pieces + "Items : @string?[] = Item & (';' & Item)*\n", "Items", [("ab;-;12", "[Kab,null,N12]"), ("-", "[null]")]),
		(Pieces + "Items : @string[] = (Item & ';')*\n", "Items", [("ab;-;12;", "[Kab,N12]"), ("-;", "[]")]),
		(Pieces + "Items : @string[] = (Key & ',' | Item & ';')*\n", "Items", [("ab,-;cd,12;", "[Kab,Kcd,N12]")]),

		// Through a rule that declares no type, read in place.
		(Pieces + "Wrap = Item & ';'\nItems : @string[] = Wrap*\n", "Items", [("ab;-;12;", "[Kab,N12]")]),
		(Numbers + "Nums : @int[] = Num & (',' & Num)*\n", "Nums", [("1,-,2", "[1,2]"), ("-", "[]")]),
		(Numbers + "Nums : @int?[] = Num & (',' & Num)*\n", "Nums", [("1,-,2", "[1,null,2]")]),

		// `?` inside a generic argument is C#'s as well.
		("L : @System.Collections.Generic.List<int?> = 'x' => @(new System.Collections.Generic.List<int?> { null, 1 })\n", "L",
			[("x", "[null,1]")]),

		// A capture of a rule that may be absent, itself optional: declared as the type it is, not `int??`.
		(Numbers + "Item : @string = n: Num? & ';' => @(n?.ToString() ?? \"none\")\n", "Item", [("4;", "4"), ("-;", "none"), (";", "none")]),
	];

	public static TheoryData<int, CarrierKind, bool, bool> Readings()
	{
		var data = new TheoryData<int, CarrierKind, bool, bool>();

		for (var i = 0; i < Cases.Length; i++)
		{
			data.Add(i, CarrierKind.Immediate, true,  false);
			data.Add(i, CarrierKind.Deferred,  true,  false);
			data.Add(i, CarrierKind.Deferred,  false, false);
			data.Add(i, CarrierKind.Deferred,  true,  true);
			data.Add(i, CarrierKind.Deferred,  false, true);
		}

		return data;
	}

	/// <summary>Every case on both carriers, read by methods and by the shared engine, over a string and over a reader.</summary>
	[Theory]
	[MemberData(nameof(Readings))]
	public void A_value_that_may_be_absent_is_null_or_left_out(int index, CarrierKind carrier, bool direct, bool reader)
	{
		var (grammar, rule, reads) = Cases[index];

		var result = GramCompiler.Compile(grammar + "parse " + rule, new GramCompilerOptions
		{
			Carrier       = carrier,
			Direct        = direct,
			BufferedInput = reader,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var source = Assert.Single(result.Sources).Text;

		Assert.DoesNotContain("int??", source);

		var assembly = EmittedCode.Compile(source, collectible: true);

		try
		{
			foreach (var (input, expected) in reads)
				Assert.Equal(expected, Shown(reader ? FromReader(assembly, rule, input) : FromString(assembly, rule, input)));
		}
		finally
		{
			EmittedCode.Unload(assembly);
		}
	}

	/// <summary>
	/// Each place a rule that may be absent joins an array of what it is when it is not is marked, because adding <c>?</c>
	/// to its type makes such arrays shorter; an array of the optional type keeps every value and is not marked.
	/// </summary>
	[Fact]
	public void Where_an_array_leaves_absent_values_out_is_marked()
	{
		const string Skipping = Pieces + "Items : @string[] = Item & (';' & Item)*\nparse Items";

		var marks = Compile(Skipping).Diagnostics.Where(static one => one.Id == GrammarNormalizer.AbsentElement).ToList();

		Assert.Equal(2, marks.Count);
		Assert.All(marks, static one => Assert.Equal(GramSeverity.Info, one.Severity));
		Assert.Equal(["Item", "Item"], marks.Select(static one => Skipping.Substring(one.Position, one.Length)));

		const string Through = Pieces + "Wrap = Item & ';'\nItems : @string[] = Wrap*\nparse Items";

		var through = Compile(Through).Diagnostics.Where(static one => one.Id == GrammarNormalizer.AbsentElement).ToList();

		Assert.Equal("Item", Through.Substring(Assert.Single(through).Position, through[0].Length));
		Assert.Equal(Through.IndexOf("Wrap = Item", StringComparison.Ordinal) + "Wrap = ".Length, through[0].Position);

		var keeping = Compile(Pieces + "Items : @string?[] = Item & (';' & Item)*\nparse Items");

		Assert.DoesNotContain(keeping.Diagnostics, static one => one.Id == GrammarNormalizer.AbsentElement);
	}

	/// <summary>
	/// Outside a type that may be absent, an alternative that yields nothing is refused as before. (A string is the text its
	/// pieces read, which a literal has.)
	/// </summary>
	[Fact]
	public void An_alternative_that_yields_nothing_is_refused_where_the_type_may_not_be_absent()
	{
		var result = Compile(Counted.Replace("@int?", "@int ") + "parse Item");

		Assert.Contains(result.Diagnostics, static one => one.Id == GrammarNormalizer.UnbuiltConstruction);
	}

	/// <summary>Only a C# type may be absent: a rule's type taken by another is the other's value, which is never absent.</summary>
	[Fact]
	public void A_rule_type_written_optional_is_refused()
	{
		var result = Compile("Key = k: ['a'..'z']+\nItem : Key? = Key | '-'\nparse Item");
		var told   = Assert.Single(result.Diagnostics, static one => one.Id == GrammarNormalizer.UnbuiltRuleType);

		Assert.Contains("'@T?'", told.Message);
	}

	/// <summary>A stream hands on each element as it is read, and cannot leave a null out of an array of the value.</summary>
	[Fact]
	public void A_stream_keeps_absent_elements_and_refuses_to_leave_them_out()
	{
		const string Elements = "Num : @int? = d: ['0'..'9']+ & ';' => @(int.Parse(d)) | '-' & ';'\n";

		var kept = GramCompiler.Compile(Elements + "Feed : @int?[] = Num*\nparse Feed yield : @int?", Options());

		EmittedCode.Quiet(kept.Diagnostics);

		var assembly = EmittedCode.Compile(Assert.Single(kept.Sources).Text, collectible: true);

		try
		{
			var found = (IEnumerable)assembly.GetType("Grammar")!.GetMethod("ParseFeed", [typeof(string)])!.Invoke(null, ["1;-;2;"])!;

			Assert.Equal("[1,null,2]", Shown(found));
		}
		finally
		{
			EmittedCode.Unload(assembly);
		}

		var left = GramCompiler.Compile(Elements + "Feed : @int[] = Num*\nparse Feed yield", Options());

		Assert.Contains(left.Diagnostics, static one => one.Id == GrammarNormalizer.UnsafeYield && one.Message.Contains("int?"));
	}

	/// <summary>
	/// With a host: a class and a struct that may be absent, built by their constructors on one alternative and null on
	/// another, and an array of the class that leaves the nulls out.
	/// </summary>
	[Theory]
	[InlineData("Immediate")]
	[InlineData("Deferred")]
	public void A_host_type_that_may_be_absent_is_built_or_null(string carrier)
	{
		const string Host = """
			namespace Model
			{
				public abstract class Rule
				{
				}

				public sealed class Key : Rule
				{
					public Key(string text)
					{
						Text = text;
					}

					public string Text { get; }

					public override string ToString()
					{
						return "K" + Text;
					}
				}

				public sealed class Pair
				{
					public Pair(string left, string right)
					{
						Left  = left;
						Right = right;
					}

					public string Left  { get; }
					public string Right { get; }

					public override string ToString()
					{
						return Left + "=" + Right;
					}
				}

				public readonly struct Mark
				{
					public Mark(string at)
					{
						At = at;
					}

					public string At { get; }

					public override string ToString()
					{
						return "@" + At;
					}
				}
			}

			""";

		const string Grammar = """
			Word  : @string       = ['a'..'z']+
			KeyR  : @Model.Rule   = text: Word => @(new Model.Key(text))
			Item  : @Model.Rule?  = KeyR | none
			Items : @Model.Rule[] = Item & (';' & Item)*
			Pair  : @Model.Pair?  = left: Word & '=' & right: Word | '-'
			Spot  : @Model.Mark?  = at: ['0'..'9']+ | '-'
			Num   : @int?         = d: ['0'..'9']+ & ',' => @(int.Parse(d)) | '-' & ','
			Nums  : @int?[]       = Num*
			parse Items
			parse Pair
			parse Spot
			parse Nums as Streamed yield : @int?
			""";

		var assembly = GeneratorDriverTests.Build(
			Host + "[DotGram.Gram(\"\"\"\n" + Grammar + "\n\"\"\", Carrier = DotGram.GramCarrier." + carrier + ")]\n" +
			"public partial class Probe { }");

		Assert.Equal("[Kab,Kcd]", Shown(Value(assembly, "Probe", "Items", "ab;;cd")));
		Assert.Equal("a=b",       Shown(Value(assembly, "Probe", "Pair",  "a=b")));
		Assert.Equal("null",      Shown(Value(assembly, "Probe", "Pair",  "-")));
		Assert.Equal("@42",       Shown(Value(assembly, "Probe", "Spot",  "42")));
		Assert.Equal("null",      Shown(Value(assembly, "Probe", "Spot",  "-")));

		var streamed = (IEnumerable)assembly.GetType("Probe")!.GetMethod("Streamed", [typeof(string)])!.Invoke(null, ["1,-,2,"])!;

		Assert.Equal("[1,null,2]", Shown(streamed));
	}

	static GramCompilerOptions Options()
	{
		return new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance };
	}

	static GramCompilation Compile(string grammar)
	{
		return GramCompiler.Compile(grammar, Options());
	}

	static object? FromString(Assembly assembly, string rule, string input)
	{
		return Value(assembly, "Grammar", rule, input);
	}

	static object? Value(Assembly assembly, string type, string rule, string input)
	{
		var match = EmittedCode.Match(assembly, type, "TryParse" + rule, input);

		Assert.True(match.IsSuccess, match.Error);

		return match.Value;
	}

	static object? FromReader(Assembly assembly, string rule, string input)
	{
		var method = assembly.GetType("Grammar")!.GetMethod("TryParse" + rule, [typeof(TextReader), typeof(int?), typeof(int?)])!;

		using var reader = new StringReader(input);

		var match   = method.Invoke(null, [reader, 1, 16])!;
		var success = (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!;

		Assert.True(success, input);

		return match.GetType().GetProperty("Value")!.GetValue(match);
	}

	static string Shown(object? value)
	{
		return value switch
		{
			null                    => "null",
			string text             => text,
			IEnumerable sequence    => "[" + string.Join(",", sequence.Cast<object?>().Select(Shown)) + "]",
			_                       => value.ToString()!,
		};
	}
}
