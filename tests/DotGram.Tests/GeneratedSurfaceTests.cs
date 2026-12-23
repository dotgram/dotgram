using System;
using System.Runtime.CompilerServices;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What the generator writes into a host that a caller outside the assembly can see: no more than
/// the grammar publishes and the host raises.
/// </summary>
public sealed class GeneratedSurfaceTests
{
	/// <summary>
	/// A span the grammar's own C# is handed, and a rule's value nothing public returns, leave
	/// <c>SourceSpan</c> internal — a property of a rule's type that holds one too, where that type is
	/// internal.
	/// </summary>
	[Theory]
	[InlineData("Word : @SourceSpan = ['a'..'z']+\nItem = Word & ';' & when @(parserSpan.Length > 1)\ninternal parse Item")]
	[InlineData("Word : @SourceSpan = ['a'..'z']+\nItem = w: Word & ';'\ninternal parse Item")]
	public void A_span_no_public_signature_names_is_internal(string grammar)
	{
		var span = Span(grammar, "");

		Assert.True(span.IsNestedAssembly);
		Assert.True(span.IsDefined(typeof(IsReadOnlyAttribute), false));
	}

	/// <summary>A public publication whose value is a span, or a property of a public rule's type that holds one, makes it public.</summary>
	[Theory]
	[InlineData("Word : @SourceSpan = ['a'..'z']+\nparse Word")]
	[InlineData("Word : @SourceSpan = ['a'..'z']+\nItem = w: Word & ';'\nparse Item")]
	[InlineData("Word : @SourceSpan = ['a'..'z']+\nItem = w: Word & ';'\nList = items: Item+\nparse List")]
	public void A_span_a_public_signature_names_is_public(string grammar)
	{
		Assert.True(Span(grammar, "").IsNestedPublic);
	}

	/// <summary>
	/// A host that declares its part of the span says who may see it, and the generated part says
	/// nothing of its own: raised to public, and readonly from the generated part alone.
	/// </summary>
	[Theory]
	[InlineData("public partial struct SourceSpan { }", true)]
	[InlineData("internal partial struct SourceSpan { }", false)]
	public void A_host_that_declares_the_span_decides_who_sees_it(string declared, bool @public)
	{
		var span = Span("""
			Word = ['a'..'z']+ & when @(parserSpan.Length > 0)
			parse Word
			""", declared + "\n" + (@public ? "public" : "internal") + " static SourceSpan Measure() { return new SourceSpan(1, 2); }");

		Assert.Equal(@public, span.IsNestedPublic);
		Assert.True(span.IsDefined(typeof(IsReadOnlyAttribute), false));
	}

	/// <summary>
	/// A host with several readings has what they read from it written once, and only what at
	/// least one of them needs: a traced reading beside a plain one adds no span and no input.
	/// </summary>
	[Fact]
	public void A_second_reading_adds_to_the_host_only_what_it_needs()
	{
		var plain = GeneratorDriverTests.Build("""
			[DotGram.Gram("W = 'w'\nparse W")]
			[DotGram.GramParserVariant("Traced", Trace = true)]
			public static partial class Probe { }
			""");

		Assert.NotNull(plain.GetType("Probe+Match`1"));
		Assert.Null(plain.GetType("Probe+Traced+Match`1"));
		Assert.Null(plain.GetType("Probe+SourceSpan"));
		Assert.Null(plain.GetType("Probe+ParserInput`1"));

		var buffered = GeneratorDriverTests.Build("""
			[DotGram.Gram("W = 'w'\nparse W")]
			[DotGram.GramParserVariant("Buffered", BufferedText = true)]
			public static partial class Probe { }
			""");

		Assert.NotNull(buffered.GetType("Probe+IParserInputSource_DotGram`1"));
		Assert.Null(buffered.GetType("Probe+ParserInput`1"));
		Assert.Null(buffered.GetType("Probe+Buffered+ParserInput`1"));
	}

	/// <summary>
	/// The view of the input is written only where a recognizer of the host takes it: a buffered
	/// reading without one, and a reading over a string whose recognizer takes a span, have no
	/// <c>ParserInput&lt;T&gt;</c>.
	/// </summary>
	[Theory]
	[InlineData("W = 'w'\nparse W", "", ", BufferedText = true", true)]
	[InlineData("W = @Digits\nparse W", "static bool Digits(System.ReadOnlySpan<char> input, ref int position) { return position < input.Length && input[position++] == '1'; }", "", false)]
	public void A_reading_no_recognizer_reads_through_has_no_view(string grammar, string members, string options, bool buffered)
	{
		var assembly = Host(grammar, members, options);

		Assert.Equal(buffered, assembly.GetType("Probe+IParserInputSource_DotGram`1") is not null);
		Assert.Null(assembly.GetType("Probe+ParserInput`1"));
	}

	/// <summary>
	/// Where a recognizer takes the view it is written, <c>internal</c>, as the recognizer is the host's
	/// own; a host whose public recognizer takes it raises it by declaring its part, and the generated
	/// part then says nothing of who may see it.
	/// </summary>
	[Theory]
	[InlineData("", "", false, false)]
	[InlineData("", ", BufferedText = true", false, false)]
	[InlineData("public ref partial struct ParserInput<T> { }", "", true, true)]
	[InlineData("public ref partial struct ParserInput<T> { }", ", BufferedText = true", true, true)]
	public void A_view_a_recognizer_takes_is_internal_unless_the_host_raises_it(string declared, string options, bool recognizerPublic, bool @public)
	{
		var assembly = Host(
			"W = @{Digit:+}+\nparse W",
			declared + "\n" + (recognizerPublic ? "public " : "") + "static bool Digit(ParserInput<char> input, ref int position) " +
				"{ return input.Peek(position, out var c) && c >= '0' && c <= '9' && input.TryAdvance(ref position, 1); }",
			options);
		var view     = assembly.GetType("Probe+ParserInput`1")!;

		Assert.Equal(@public, view.IsNestedPublic);
		Assert.Equal(!@public, view.IsNestedAssembly);
		Assert.True(view.IsByRefLike);
		Assert.True(view.IsDefined(typeof(IsReadOnlyAttribute), false));
	}

	/// <summary>
	/// A host with several readings has the view in the host, where a part the author declared raises
	/// it; and a host whose one reading goes into a class of its own has it where the author declared
	/// it, as for the span.
	/// </summary>
	[Theory]
	[InlineData("[DotGram.GramParserVariant(\"Slow\", Carrier = DotGram.GramCarrier.Deferred)]", "", false)]
	[InlineData("[DotGram.GramParserVariant(\"Slow\", Carrier = DotGram.GramCarrier.Deferred)]", "public ref partial struct ParserInput<T> { }", true)]
	[InlineData("", "public ref partial struct ParserInput<T> { }", true)]
	public void A_view_of_a_host_with_readings_of_its_own_is_the_host_s(string variant, string declared, bool @public)
	{
		var assembly = GeneratorDriverTests.Build(
			"[DotGram.Gram(\"W = @{Digit:+}+\\nparse W\"" + (variant.Length == 0 ? ", Name = \"Fast\"" : "") + ")]\n" + variant + "\n" +
			"public static partial class Probe\n{\n" + declared + "\n" + (@public ? "public " : "") +
			"static bool Digit(ParserInput<char> input, ref int position) { return input.TryAdvance(ref position, 1); }\n}\n");
		var view     = assembly.GetType("Probe+ParserInput`1")!;

		Assert.Equal(@public, view.IsNestedPublic);
		Assert.Null(assembly.GetType("Probe+Slow+ParserInput`1"));
		Assert.Null(assembly.GetType("Probe+Fast+ParserInput`1"));
	}

	/// <summary>
	/// A part of the view declared in the class of a host's one reading is where the view is written, and
	/// raises it; in the class of a reading of a host with several it would be a second view, and is refused.
	/// </summary>
	[Theory]
	[InlineData("")]
	[InlineData(" stream")]
	public void A_view_declared_in_the_class_of_a_reading_is_written_there(string form)
	{
		var assembly = GeneratorDriverTests.Build(
			"[DotGram.Gram(\"W = @{Digit:+}+\\nparse W" + form + "\", Name = \"Fast\")]\n" +
			"public static partial class Probe\n{\npublic static partial class Fast\n{\npublic ref partial struct ParserInput<T> { }\n}\n" +
			"public static bool Digit(Fast.ParserInput<char> input, ref int position) { return input.TryAdvance(ref position, 1); }\n}\n");

		Assert.True(assembly.GetType("Probe+Fast+ParserInput`1")!.IsNestedPublic);
		Assert.Null(assembly.GetType("Probe+ParserInput`1"));

		var run = GeneratorDriverTests.RunGenerator(
			"[DotGram.Gram(\"W = @{Digit:+}+\\nparse W\")]\n[DotGram.GramParserVariant(\"Slow\", Carrier = DotGram.GramCarrier.Deferred)]\n" +
			"public static partial class Probe\n{\npublic static partial class Slow\n{\npublic ref partial struct ParserInput<T> { }\n}\n" +
			"static bool Digit(ParserInput<char> input, ref int position) { return input.TryAdvance(ref position, 1); }\n}\n");

		Assert.Contains(run.Diagnostics, static one => one.Id == "GRAM5018" && one.GetMessage().Contains("ParserInput"));
	}

	/// <summary>
	/// A rule's type is public where a public publication's value reaches it — the value itself, and from
	/// there the types of its properties, arrays and options among them — and internal where none does.
	/// </summary>
	[Fact]
	public void A_rule_s_type_is_public_only_where_a_public_signature_reaches_it()
	{
		var assembly = Host("""
			Doc     = head: Head & items: Item* & tail: Tail?
			Head    = word: Word & ':'
			Word    = n: ['a'..'z']+
			Item    = ',' & leaf: Leaf
			Leaf    = d: ['0'..'9']
			Tail    = '!' & mark: Mark
			Mark    = m: '!'
			Hidden  = h: 'h' & leaf: Leaf
			Private = p: 'p' & inner: Inner
			Inner   = i: 'i'
			parse Doc
			internal parse Private
			find Hidden
			""", "");

		foreach (var reached in new[] { "Doc", "Head", "Word", "Item", "Leaf", "Tail", "Mark", "Hidden" })
			Assert.True(assembly.GetType("Probe+" + reached)!.IsNestedPublic, reached);

		foreach (var unreached in new[] { "Private", "Inner" })
			Assert.True(assembly.GetType("Probe+" + unreached)!.IsNestedAssembly, unreached);
	}

	/// <summary>A rule's type nothing publishes publicly is internal, and its captures do not raise what they hold.</summary>
	[Fact]
	public void A_rule_s_type_no_public_publication_reaches_is_internal()
	{
		var assembly = Host("""
			Pair = a: Item & ',' & b: Item
			Item = d: ['0'..'9']
			Sum : @int = p: Pair => @(p.A.D.Length + p.B.D.Length)
			parse Sum
			""", "");

		Assert.True(assembly.GetType("Probe+Pair")!.IsNestedAssembly);
		Assert.True(assembly.GetType("Probe+Item")!.IsNestedAssembly);
	}

	/// <summary>
	/// A host that hands a rule's type out through a member of its own declares a part of it, and says
	/// who may see it; what that type's properties hold is raised with it.
	/// </summary>
	[Fact]
	public void A_host_that_declares_a_rule_s_type_decides_who_sees_it()
	{
		var assembly = Host("""
			Pair = a: Item & ',' & b: Item
			Item = d: ['0'..'9']
			Sum : @int = p: Pair => @(Count(p))
			parse Sum
			""", """
			public partial class Pair { }
			public static int Count(Pair pair) { return pair.A.D.Length + pair.B.D.Length; }
			""");

		Assert.True(assembly.GetType("Probe+Pair")!.IsNestedPublic);
		Assert.True(assembly.GetType("Probe+Pair")!.IsSealed);
		Assert.True(assembly.GetType("Probe+Item")!.IsNestedPublic);
	}

	/// <summary>
	/// A part the host declares that says nothing of who may see the type only places it: the generated
	/// part says what it would say without it, where a nested type would otherwise be private.
	/// </summary>
	[Fact]
	public void A_part_that_says_nothing_of_access_leaves_it_to_the_generated_part()
	{
		var assembly = Host(
			"Pair = a: Item & ',' & b: Item\nItem = d: ['0'..'9']\nWord : @SourceSpan = ['a'..'z']+\nparse Pair\nparse Word",
			"partial class Pair { public override string ToString() { return \"pair\"; } }\npartial struct SourceSpan { }");

		Assert.True(assembly.GetType("Probe+Pair")!.IsNestedPublic);
		Assert.True(assembly.GetType("Probe+SourceSpan")!.IsNestedPublic);

		var view = GeneratorDriverTests.Build(
			"[DotGram.Gram(\"W = @{Digit:+}+\\nparse W stream\", Name = \"Fast\")]\n" +
			"public static partial class Probe\n{\npublic static partial class Fast\n{\nref partial struct ParserInput<T> { }\n}\n" +
			"static bool Digit(Fast.ParserInput<char> input, ref int position) { return input.TryAdvance(ref position, 1); }\n}\n");

		Assert.True(view.GetType("Probe+Fast+ParserInput`1")!.IsNestedAssembly);
	}

	static System.Reflection.Assembly Host(string grammar, string members, string options = "")
	{
		return GeneratorDriverTests.Build(
			"[DotGram.Gram(\"\"\"\n" + grammar + "\n\"\"\"" + options + ")]\npublic static partial class Probe\n{\n" + members + "\n}\n");
	}

	/// <summary>
	/// A host with one reading keeps what it reads in the reading's own class; a second reading
	/// moves it to the host, where both read it.
	/// </summary>
	[Fact]
	public void The_match_of_one_reading_is_its_class_and_of_two_the_hosts()
	{
		var one = GeneratorDriverTests.Build("""
			[DotGram.Gram("W = 'w'\nparse W", Name = "Fast")]
			public static partial class Probe { }
			""");

		Assert.NotNull(one.GetType("Probe+Fast+Match`1"));
		Assert.Null(one.GetType("Probe+Match`1"));

		var two = GeneratorDriverTests.Build("""
			[DotGram.Gram("W = 'w'\nparse W", Name = "Fast")]
			[DotGram.GramParserVariant("Slow", Carrier = DotGram.GramCarrier.Deferred)]
			public static partial class Probe { }
			""");

		Assert.NotNull(two.GetType("Probe+Match`1"));
		Assert.Null(two.GetType("Probe+Fast+Match`1"));
	}

	/// <summary>
	/// A host whose one reading goes into a class of its own has its span declared where the author
	/// declared a part of it: in the host, which the reading's class reads it from, or in the reading's
	/// class. Either way there is one span, of the author's accessibility.
	/// </summary>
	[Theory]
	[InlineData("public partial struct SourceSpan { }\npublic static SourceSpan Measure() { return new SourceSpan(1, 2); }", "Probe+SourceSpan", "Probe+Fast+SourceSpan")]
	[InlineData("public static partial class Fast\n{\npublic partial struct SourceSpan { }\npublic static SourceSpan Measure() { return new SourceSpan(1, 2); }\n}", "Probe+Fast+SourceSpan", "Probe+SourceSpan")]
	public void A_span_declared_beside_a_reading_in_a_class_of_its_own_is_one_span(string members, string declared, string absent)
	{
		var assembly = GeneratorDriverTests.Build(
			"[DotGram.Gram(\"\"\"\nWord = ['a'..'z']+ & when @(parserSpan.Length > 0)\nparse Word\n\"\"\", Name = \"Fast\")]\n" +
			"public static partial class Probe\n{\n" + members + "\n}\n");

		Assert.True(assembly.GetType(declared)!.IsNestedPublic);
		Assert.Null(assembly.GetType(absent));
	}

	/// <summary>
	/// A host with several readings has one span, in the host: a part declared there raises it, and a
	/// part declared in the class of a reading would be a second span, which is refused.
	/// </summary>
	[Fact]
	public void A_shared_host_has_its_span_declared_in_the_host()
	{
		const string attributes =
			"[DotGram.Gram(\"\"\"\nWord = ['a'..'z']+ & when @(parserSpan.Length > 0)\nparse Word\n\"\"\")]\n" +
			"[DotGram.GramParserVariant(\"Slow\", Carrier = DotGram.GramCarrier.Deferred)]\n";

		var assembly = GeneratorDriverTests.Build(
			attributes + "public static partial class Probe\n{\npublic partial struct SourceSpan { }\npublic static SourceSpan Measure() { return new SourceSpan(1, 2); }\n}\n");

		Assert.True(assembly.GetType("Probe+SourceSpan")!.IsNestedPublic);
		Assert.Null(assembly.GetType("Probe+Slow+SourceSpan"));

		var run = GeneratorDriverTests.RunGenerator(
			attributes + "public static partial class Probe\n{\npublic static partial class Slow\n{\npublic partial struct SourceSpan { }\n}\n}\n");

		Assert.Contains(run.Diagnostics, static one => one.Id == "GRAM5018" && one.GetMessage().Contains("SourceSpan"));
	}

	static Type Span(string grammar, string members)
	{
		var assembly = GeneratorDriverTests.Build(
			"[DotGram.Gram(\"\"\"\n" + grammar + "\n\"\"\")]\npublic static partial class Probe\n{\n" + members + "\n}\n");

		return assembly.GetType("Probe+SourceSpan")!;
	}
}
