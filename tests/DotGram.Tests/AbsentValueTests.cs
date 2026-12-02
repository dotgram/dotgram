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
/// <c>T</c> leaves out the nulls of such a rule, and an array of <c>T?</c> keeps them. A string that may be absent is a
/// string all the same, null only where an alternative reads nothing.
/// </summary>
public sealed class AbsentValueTests
{
	const string Pieces =
		"Key  : @string  = k: ['a'..'z']+ => @(\"K\" + k)\n" +
		"Num  : @string  = d: ['0'..'9']+ => @(\"N\" + d)\n" +
		"Item : @string? = Key | Num | '-' => @(null)\n";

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
		("Key : @System.Text.StringBuilder = k: ['a'..'z']+ => @(new System.Text.StringBuilder(k))\n" +
			"Opt : @System.Text.StringBuilder? = Key? & ';'\n", "Opt", [("ab;", "ab"), (";", "null")]),

		// A string that may be absent is the string it would be without the '?': its text, or its pieces joined; null only where
		// an alternative reads nothing, and a run of no turns is "".
		("Word : @string = ['a'..'z']+\nKw : @string? = \"abc\" | '#' & Word | none\nStart : @string = k: Kw & ';' => @(k ?? \"null\")\n",
			"Start", [("abc;", "abc"), ("#xy;", "#xy"), (";", "null")]),
		("Word : @string = w: ['a'..'z']+ => @(w.ToUpperInvariant())\nP : @string? = Word & '=' & Word | none\nStart : @string = p: P & ';' => @(p ?? \"null\")\n",
			"Start", [("a=b;", "A=B"), (";", "null")]),
		("Z : @string? = ['a'..'z']*\nStart : @string = z: Z & ';' => @(z ?? \"null\")\n", "Start", [("ab;", "ab"), (";", "")]),
		("Opt : @string? = ['a'..'z']+ | none\nLine : @string = '<' & Opt & '>'\n", "Line", [("<ab>", "<ab>"), ("<>", "<>")]),
		("Opt : @string? = ['a'..'z']+ | none\nLine : @string = '<' & Opt & ',' & Opt & ',' & Opt & '>'\n", "Line",
			[("<a,,b>", "<a,,b>"), ("<,,>", "<,,>")]),
		// A span that may be absent likewise: the bounds of what it matched, null only where nothing is read.
		("Sp : @SourceSpan? = ['a'..'z']+ | none\nStart : @string = s: Sp & ';' => @(s?.ToString() ?? \"null\")\n", "Start",
			[("ab;", "[0..2)"), (";", "null")]),
		("Sp : @SourceSpan? = ['a'..'z']*\nStart : @string = s: Sp & ';' => @(s?.ToString() ?? \"null\")\n", "Start",
			[("ab;", "[0..2)"), (";", "[0..0)")]),
		("Sp : @SourceSpan? = ['a'..'z']+ | none\n", "Sp", [("ab", "[0..2)"), ("", "null")]),
		("S : @string? = ['a'..'z']+ | none\nSs : @string[] = S & (',' & S)*\n", "Ss", [("a,,b", "[a,b]")]),
		("S : @string? = ['a'..'z']+ | none\nSs : @string?[] = S & (',' & S)*\n", "Ss", [("a,,b", "[a,null,b]")]),

		// Beside the author's `=>`, an alternative that yields nothing; and the author's own null.
		(Numbers, "Num", [("7", "7"), ("-", "null")]),
		("Num : @int? = d: ['0'..'9']+ => @(int.Parse(d)) | '-' => @(null)\n", "Num", [("7", "7"), ("-", "null")]),

		// An array of the value leaves the nulls out, one alone and in a repetition alike; an array of the optional keeps them.
		(Pieces + "Items : @string[] = Item & (';' & Item)*\n", "Items", [("ab;-;12", "[Kab,N12]"), ("-", "[]"), ("-;-", "[]")]),
		(Pieces + "Items : @string?[] = Item & (';' & Item)*\n", "Items", [("ab;-;12", "[Kab,null,N12]"), ("-", "[null]")]),
		(Pieces + "Items : @string[] = (Item & ';')*\n", "Items", [("ab;-;12;", "[Kab,N12]"), ("-;", "[]")]),
		(Pieces + "Items : @string[] = (Key & ',' | Item & ';')*\n", "Items", [("ab,-;cd,12;", "[Kab,Kcd,N12]")]),

		// A string and a string that may be absent gathered into one array, and the string read alone beside it.
		("W : @string = ['a'..'z']+\nS : @string? = W | none\nMix : @string[] = (W & '.' | S & ';')* & '$'\n", "Mix",
			[("ab.;cd;$", "[ab,cd]"), ("$", "[]")]),
		("W : @string = ['a'..'z']+\nS : @string? = W | none\nMix : @string[] = (W & '.' | S & ';')* & '$'\nparse Mix\n", "W",
			[("ab", "ab")]),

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

		const string Strings = "S : @string? = ['a'..'z']+ | none\nSs : @string[] = S & (',' & S)*\nparse Ss";

		Assert.Equal(2, Compile(Strings).Diagnostics.Count(static one => one.Id == GrammarNormalizer.AbsentElement));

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

	// ── Built the way a project builds them: the generator, the questions it asks its host, nullable annotations on and
	//    every warning an error ────────────────────────────────────────────────────────────────────────────────────────

	const string Model = """
		#nullable enable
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

			public sealed class PairN
			{
				public PairN(Rule left, Rule? right)
				{
					Left  = left;
					Right = right;
				}

				public Rule  Left  { get; }
				public Rule? Right { get; }

				public override string ToString()
				{
					return "(" + Left + "," + (Right?.ToString() ?? "NULL") + ")";
				}
			}

			public sealed class Bag
			{
				public Bag(Rule[] items)
				{
					Items = items;
				}

				public Rule[] Items { get; }
			}

			public sealed class Kept
			{
				public Kept(Rule?[] items)
				{
					Items = items;
				}

				public Rule?[] Items { get; }

				public override string ToString()
				{
					return string.Join("|", System.Array.ConvertAll(Items, static one => one?.ToString() ?? "NULL"));
				}
			}

			public readonly struct Mark
			{
				public Mark(string at)
				{
					At = at;
				}

				public string At { get; }
			}

			public sealed class Boxed
			{
				public Boxed(Mark m, int n)
				{
				}
			}
		}

		""";

	const string Rules =
		"Word : @string      = ['a'..'z']+\n" +
		"KeyR : @Model.Rule  = text: Word => @(new Model.Key(text))\n" +
		"Item : @Model.Rule? = KeyR | '-'\n";

	/// <summary>Each host grammar, the publication, and inputs with the value each is read as.</summary>
	static readonly (string Grammar, string Rule, (string Input, string Value)[] Reads)[] HostCases =
	[
		(Rules + "Items : @Model.Rule[] = Item & (';' & Item)*", "Items", [("ab;-;cd", "[Kab,Kcd]")]),
		(Rules + "Kept : @Model.Rule?[] = Item & (';' & Item)*", "Kept", [("ab;-;cd", "[Kab,null,Kcd]")]),

		// An array of values that may be absent, called in an array of the values: its values in place, the nulls left out;
		// called in an array of its own type, all of them.
		(Rules + "Kept : @Model.Rule?[] = Item & (';' & Item)*\nOuter : @Model.Rule[] = Kept & '.'", "Outer", [("ab;-;cd.", "[Kab,Kcd]")]),
		(Rules + "Kept : @Model.Rule?[] = Item & (';' & Item)*\nOuter : @Model.Rule?[] = Kept & '.'", "Outer",
			[("ab;-;cd.", "[Kab,null,Kcd]")]),
		("N : @int? = d: ['0'..'9']+ => @(int.Parse(d)) | '-'\nKept : @int?[] = N & (';' & N)*\nOuter : @int[] = Kept & '.'", "Outer",
			[("1;-;2.", "[1,2]")]),
		("W : @string = ['a'..'z']+\nS : @string? = W | none\nKept : @string?[] = S & (';' & S)*\nOuter : @string[] = Kept & '.'",
			"Outer", [("ab;;cd.", "[ab,cd]")]),

		// A class and the same class that may be absent gathered into one array: the nulls left out, or kept.
		(Rules + "Mix : @Model.Rule[] = (KeyR & '.' | Item & ';')* & '$'", "Mix", [("ab.-;cd;$", "[Kab,Kcd]"), ("$", "[]")]),
		(Rules + "Mix : @Model.Rule?[] = (KeyR & '.' | Item & ';')* & '$'", "Mix", [("ab.-;cd;$", "[Kab,null,Kcd]")]),
		(Rules + "Mix : @Model.Rule[] = (KeyR & '.' | Item & ';')* & '$'\nparse Mix", "KeyR", [("ab", "Kab")]),

		// A parameterized rule handed one that may be absent: its array is of values that may be absent.
		(Rules + "List(item, sep) : item[] = item & (sep & item)*\nItems : @Model.Rule[] = List(Item, ';') & '.'", "Items",
			[("ab;-;cd.", "[Kab,Kcd]")]),
		(Rules + "List(item, sep) : item[] = item & (sep & item)*\nItems : @Model.Rule?[] = List(Item, ';')", "Items",
			[("ab;-;cd", "[Kab,null,Kcd]")]),

		// Handed to a constructor whose parameter can be null, or whose array's elements can.
		(Rules + "PairQ : @Model.PairN? = left: KeyR & '=' & right: Item | '~'", "PairQ", [("a=b", "(Ka,Kb)"), ("a=-", "(Ka,NULL)"), ("~", "null")]),
		(Rules + "Kept : @Model.Rule?[] = Item & (';' & Item)*\nK : @Model.Kept = items: Kept & '.'", "K", [("ab;-.", "Kab|NULL")]),

		// A guarded left recursion whose last alternative is null without a '=>': folded as one with it would be.
		("D : @int = d: ['0'..'9']+ => @(int.Parse(d))\n" +
			"G : @int? = @Ws & g: G & '+' & d: D => @((g ?? 0) + d) | d: D => @(d) | '-'", "G", [("1+2+3", "6"), ("-", "null")]),

		// A string that may be absent: the string, null only where nothing is read.
		("W : @string = ['a'..'z']+\nKw : @string? = \"abc\" | '#' & W | none\nStart : @string = k: Kw & ';' => @(k ?? \"null\")", "Start",
			[("abc;", "abc"), ("#xy;", "#xy"), (";", "null")]),
		("Sp : @SourceSpan? = ['a'..'z']+ | none\nStart : @string = s: Sp & ';' => @(s?.ToString() ?? \"null\")", "Start",
			[("ab;", "[0..2)"), (";", "null")]),
		("Key : @string = k: ['a'..'z']+ => @(k.ToUpperInvariant())\nItem : @string? = Key | '-' => @(null)\n" +
			"Items : @string[] = Item & (';' & Item)*", "Items", [("a;-;b", "[A,B]")]),
	];

	public static TheoryData<int, string> HostReadings()
	{
		var data = new TheoryData<int, string>();

		for (var i = 0; i < HostCases.Length; i++)
		{
			data.Add(i, "Immediate");
			data.Add(i, "Deferred");
		}

		return data;
	}

	/// <summary>Every host case built as a project builds it, nullable annotations on and warnings as errors, on both carriers.</summary>
	[Theory]
	[MemberData(nameof(HostReadings))]
	public void A_value_that_may_be_absent_builds_in_a_nullable_project(int index, string carrier)
	{
		var (grammar, rule, reads) = HostCases[index];
		var assembly               = HostBuild(grammar + "\nparse " + rule, carrier);

		foreach (var (input, expected) in reads)
			Assert.Equal(expected, Shown(Value(assembly, "Probe", rule, input)));
	}

	/// <summary>
	/// A value that may be absent handed to a constructor parameter that cannot be null is refused in the grammar, as a
	/// capture made on some paths only is, and not left to the C# compiler; and so is an array of such values handed to an
	/// array whose elements cannot be.
	/// </summary>
	[Theory]
	[InlineData("Spot : @Model.Mark? = at: ['0'..'9']+ | '#'\nNum : @int? = d: ['0'..'9']+ => @(int.Parse(d)) | '-'\nBox : @Model.Boxed = m: Spot & ':' & n: Num", "m", "n")]
	[InlineData(Rules + "Kept : @Model.Rule?[] = Item & (';' & Item)*\nBagR : @Model.Bag = items: Kept & '.'", "items", null)]
	[InlineData(Rules + "PairR : @Model.PairN = left: Item & '=' & right: KeyR", "left", null)]
	public void A_value_that_may_be_absent_is_refused_where_a_parameter_cannot_be_null(string grammar, string first, string? second)
	{
		var said = HostDiagnostics(grammar + "\nparse " + grammar.Split('\n')[^1].Split(' ')[0]);

		Assert.DoesNotContain(said, static one => one.Id is "GRAM0001" || one.Id.StartsWith("CS", StringComparison.Ordinal));

		var refused = said.Where(static one => one.Id == GrammarNormalizer.UnbuiltConstruction).Select(static one => one.GetMessage()).ToList();

		Assert.Contains(refused, message => message.StartsWith($"'{first}' holds", StringComparison.Ordinal));

		if (second is not null)
			Assert.Contains(refused, message => message.StartsWith($"'{second}' holds", StringComparison.Ordinal));
	}

	/// <summary>
	/// What is refused about a value that may be absent is refused by a diagnostic of the grammar's, never by the generator
	/// failing on a question it did not foresee (GRAM0001) nor by the C# compiler.
	/// </summary>
	[Theory]
	[InlineData("Word : @string = ['a'..'z']+\nKK : @Model.Key = text: Word\nQ : @Model.Key? = '<' & KK & '>' | text: Word & '!' | '-'\nQs : @Model.Key?[] = Q & (',' & Q)*", "GRAM4008")]
	[InlineData("N2 : @System.Nullable<int>? = d: ['0'..'9']+ => @(int.Parse(d)) | '-' => @(null)", "GRAM4011")]
	[InlineData(Rules + "Outer : @Model.Rule = Item & '!'", "GRAM4008")]
	[InlineData(Rules + "Q2 : @Model.Rule? = KeyR & '+' & KeyR | '-'", "GRAM4008")]
	public void What_is_refused_is_refused_by_the_grammar(string grammar, string id)
	{
		var said = HostDiagnostics(grammar + "\nparse " + grammar.Split('\n')[^1].Split(' ')[0]);

		Assert.DoesNotContain(said, static one => one.Id is "GRAM0001" || one.Id.StartsWith("CS", StringComparison.Ordinal));
		Assert.Contains(said, one => one.Id == id && one.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
		Assert.DoesNotContain(said, static one => one.GetMessage().Contains("'Model.Rule?' on every route", StringComparison.Ordinal));
	}

	/// <summary>
	/// A class and the same class that may be absent are one type to gather: the values are kept in one order, and the
	/// reading is not carried deferred for them (GRAM5007). A struct that may be absent is another type.
	/// </summary>
	[Theory]
	[InlineData("Mix : @Model.Rule[] = (KeyR & '.' | Item & ';')* & '$'")]
	[InlineData("Mix : @Model.Rule?[] = (KeyR & '.' | Item & ';')* & '$'")]
	public void A_class_that_may_be_absent_is_gathered_with_the_class(string rule)
	{
		var said = HostDiagnostics(Rules + rule + "\nparse Mix");

		Assert.DoesNotContain(said, static one => one.Id is "GRAM5007" or "GRAM0001" || one.Id.StartsWith("CS", StringComparison.Ordinal));
	}

	/// <summary>The generator's diagnostics and the compiler's for a host with the grammar, nullable annotations on.</summary>
	static Microsoft.CodeAnalysis.Diagnostic[] HostDiagnostics(string grammar)
	{
		var output = HostCompile(grammar, "Immediate", out var run);

		return [.. run.Diagnostics, .. output.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(static one => one.Severity >= Microsoft.CodeAnalysis.DiagnosticSeverity.Warning)];
	}

	/// <summary>The host built and loaded, where the generator said nothing above Information and the compiler nothing at all.</summary>
	static Assembly HostBuild(string grammar, string carrier)
	{
		var output = HostCompile(grammar, carrier, out var run);

		Assert.Empty(run.Diagnostics.Where(static one =>
			one.Severity > Microsoft.CodeAnalysis.DiagnosticSeverity.Info && one.Id != "GRAM5007"));

		using var stream = new MemoryStream();

		var emitted    = output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
		var complaints = emitted.Diagnostics.Where(static one => one.Severity >= Microsoft.CodeAnalysis.DiagnosticSeverity.Warning).ToList();

		Assert.True(
			complaints.Count == 0,
			string.Join("\n", complaints) + "\n\n" +
			string.Join("\n", run.Results.SelectMany(static one => one.GeneratedSources).Select(static one => one.SourceText.ToString())));

		return Assembly.Load(stream.ToArray());
	}

	static Microsoft.CodeAnalysis.Compilation HostCompile(
		string grammar, string carrier, out Microsoft.CodeAnalysis.GeneratorDriverRunResult run)
	{
		var parse  = Microsoft.CodeAnalysis.CSharp.CSharpParseOptions.Default.WithLanguageVersion(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest);
		var source = Model + "[DotGram.Gram(\"\"\"\n" + grammar + "\n\"\"\", Carrier = DotGram.GramCarrier." + carrier + ")]\n" +
			"public partial class Probe\n{\n\tstatic bool Ws(System.ReadOnlySpan<char> input, ref int at)\n\t{\n" +
			"\t\twhile (at < input.Length && input[at] == ' ')\n\t\t\tat++;\n\n\t\treturn true;\n\t}\n}\n";

		var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
			"DotGram.Tests.AbsentValue",
			[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source, parse, "Probe.cs", cancellationToken: TestContext.Current.CancellationToken)],
			[.. AppDomain.CurrentDomain.GetAssemblies()
				.Where(static assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
				.Select(static assembly => (Microsoft.CodeAnalysis.MetadataReference)Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(assembly.Location))],
			new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
				Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary,
				nullableContextOptions: Microsoft.CodeAnalysis.NullableContextOptions.Enable,
				generalDiagnosticOption: Microsoft.CodeAnalysis.ReportDiagnostic.Error));

		var driver = Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver
			.Create([Microsoft.CodeAnalysis.GeneratorExtensions.AsSourceGenerator(new Generation.GramGenerator())], parseOptions: parse)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken);

		run = driver.GetRunResult();

		return output;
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
