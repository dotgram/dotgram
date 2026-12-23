using System;
using System.Collections;
using System.IO;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A grammar that names <c>Carrier = GramCarrier.Immediate</c> because its answers depend on it, read
/// by every machine it can be read by: methods, which carry it as asked; the engine, which builds what
/// a reading read only once the reading is accepted; and the engine reading one element a step.
/// </summary>
/// <remarks>
/// <para>
/// The grammar is FIX's length-and-data pair (<c>DotGram.Finance.Fix.FixGrammar</c>) in small: a
/// length field's construction records, in <c>context</c>, that the next field is data of that
/// length, and the next field's <c>switch</c> reads it to decide how the field is read. Carried
/// immediately the selector sees the length; carried deferred it sees the context as it was before,
/// and the data — which holds the separator the length is there to protect — is read as text and cut
/// at it.
/// </para>
/// <para>
/// So the engine is refused for the whole parse (GRAM5025) rather than written to answer otherwise
/// than the grammar asks, and its answer is what <see cref="The_tape_named_misreads_the_pair"/> shows.
/// A <c>yield</c> read by the engine builds each field before the next is read, which is the order
/// the immediate carrier has, and is written and answers as the methods do. The pair is never read
/// flat: its recognizer and its recovery keep it off the flat path, so there is no third reading to
/// hold the methods to.
/// </para>
/// </remarks>
public sealed class ImmediateCarrierAnswersTests
{
	const string Grammar = """
		context : @Pair

		Sep = ';'

		Tag  : @int = t: ['0'..'9']+ => @(int.Parse(t.ToString()))
		Size : @int = t: ['0'..'9']+ => @(int.Parse(t.ToString()))
		Text = (?!Sep & any)+

		Field : @string =
			wire: (tag: Tag & '=' & switch @(context.Kind(tag)) {
				case 0: Text
				case 1: Size
				case 2: @ReadData
			}) & end: (Sep | eof)
			=> @(context.Built(tag, wire))

		Fields : @string[] = Field* recover Sep => @("bad:" + parserText.ToString())

		parse Fields as ParseFields
		parse Fields as ReadFields yield : @string
		""";

	// Tag 9 is a length, and the field after it is data of that length (FIX's RawDataLength and
	// RawData), which may hold the separator itself. The recognizer reads the length from a field of
	// the host, not from the context: one handed the context reads a window (docs/syntax.md §7.1),
	// which only the host's generated input type gives. What decides the reading is the selector.
	const string Members = """
		public sealed class Pair
		{
			int _expected;

			public int Kind(int tag)
			{
				var expected = _expected;

				_expected = 0;

				if (tag == expected)
					return 2;

				return tag == 9 ? 1 : 0;
			}

			public string Built(int tag, string wire)
			{
				var value = wire.Substring(wire.IndexOf('=') + 1);

				if (tag == 9)
				{
					_expected = 10;
					_size     = int.Parse(value);
				}

				return tag + "=" + value;
			}
		}

		static int _size;

		static bool ReadData(System.ReadOnlySpan<char> input, ref int position)
		{
			if (position + _size > input.Length)
				return false;

			position += _size;

			return true;
		}
		""";

	public static TheoryData<string, string> Samples => new()
	{
		{ "9=5;10=ab;cd;",          "9=5 | 10=ab;cd" },
		{ "9=5;10=ab;cd",           "9=5 | 10=ab;cd" },
		{ "1=x;9=1;10=;;2=y;",      "1=x | 9=1 | 10=; | 2=y" },
		{ "9=3;10=9=1;9=2;10=;;",   "9=3 | 10=9=1 | 9=2 | 10=;;" },
	};

	[Theory]
	[MemberData(nameof(Samples))]
	public void Methods_and_the_engine_a_step_at_a_time_read_the_pair_alike(string wire, string expected)
	{
		var compiled = Compile(CarrierKind.Immediate, direct: true);

		Assert.Contains(compiled.Plan!.Machines, one => one.Publications.Any(publication => publication.MethodName == "ReadFields") &&
			one.Strategy == ReadingStrategy.Jump);
		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);

		var host = Host(compiled);

		Assert.Equal(expected, Read(host, "ParseFields", wire));
		Assert.Equal(expected, Read(host, "ReadFields", wire));
	}

	[Fact]
	public void The_engine_is_refused_the_whole_parse_where_the_immediate_carrier_is_named()
	{
		var compiled = Compile(CarrierKind.Immediate, direct: false);
		var refused  = Assert.Single(compiled.Diagnostics, one => one.Id == GramCompiler.CarrierRefusedAnswers);

		Assert.Equal(GramSeverity.Error, refused.Severity);
		Assert.Contains("ParseFields [whole]", refused.Message, StringComparison.Ordinal);
		Assert.Contains("'Field'", refused.Message, StringComparison.Ordinal);
		Assert.Empty(compiled.Sources);
	}

	/// <summary>
	/// What the refusal keeps from being written: the same machine, carried deferred because the
	/// author said so, cuts the data at the separator it holds.
	/// </summary>
	[Fact]
	public void The_tape_named_misreads_the_pair()
	{
		var compiled = Compile(CarrierKind.Deferred, direct: false);

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);

		Assert.Equal("9=5 | 10=ab | bad:cd", Read(Host(compiled), "ParseFields", "9=5;10=ab;cd;"));
	}

	/// <summary>
	/// The shipped FIX grammar itself: by methods it is written, and its lazy forms over a string are
	/// read by the engine a field a step, which carries the pair right; the engine for a whole parse is
	/// refused at each of its two whole publications.
	/// </summary>
	/// <remarks>
	/// Compiled here without its <c>stream bytes</c>: the buffered forms need the host's recognizer
	/// over a window, which only the host compilation shows, and they are read by methods anyway.
	/// </remarks>
	[Fact]
	public void The_shipped_FIX_grammar_is_refused_the_engine_for_its_whole_parses_only()
	{
		var source = File.ReadAllText(Path.Combine(SourceRoot.Directory, "src", "DotGram.Finance", "Fix", "FixGrammar.cs"));
		var start  = source.IndexOf("[Gram(\"\"\"", StringComparison.Ordinal) + "[Gram(\"\"\"".Length;
		var text   = source[start..source.IndexOf("\"\"\",", start, StringComparison.Ordinal)].Replace(" stream bytes", "");

		foreach (var direct in new[] { true, false })
		{
			var compiled = GramCompiler.Compile(text, new GramCompilerOptions
			{
				ClassName     = "FixGrammar",
				Carrier       = CarrierKind.Immediate,
				Direct        = direct,
				SpanCaptures  = true,
				CSharpScanner = RoslynCSharpScanner.Instance,
			});

			var refused = compiled.Diagnostics.Where(one => one.Id == GramCompiler.CarrierRefusedAnswers).ToList();
			var others  = compiled.Diagnostics.Where(one => one.Severity == GramSeverity.Error && one.Id != GramCompiler.CarrierRefusedAnswers);

			Assert.Empty(others);

			if (direct)
			{
				Assert.Empty(refused);
				Assert.Contains(compiled.Plan!.Machines, one => one.Strategy == ReadingStrategy.Jump);
			}
			else
			{
				Assert.Equal(
					["ParseFields [whole]", "ParseLogFields [whole]"],
					refused.Select(one => one.Message[..one.Message.IndexOf(']', StringComparison.Ordinal)] + "]").Order(StringComparer.Ordinal));
			}
		}
	}

	static GramCompilation Compile(CarrierKind carrier, bool direct)
	{
		return GramCompiler.Compile(Grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Carrier       = carrier,
			Direct        = direct,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});
	}

	static Type Host(GramCompilation compiled)
	{
		return EmittedCode.Compile(
			compiled.Sources[0].Text,
			declarationMembers: Members,
			sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text)).GetType("Grammar")!;
	}

	static string Read(Type host, string name, string wire)
	{
		var method  = host.GetMethods().Single(one => one.Name == name && one.GetParameters()[0].ParameterType == typeof(string));
		var context = Activator.CreateInstance(host.GetNestedType("Pair")!)!;
		var fields  = ((IEnumerable)method.Invoke(null, [wire, context])!).Cast<object?>();

		return string.Join(" | ", fields.Select(static one => one?.ToString() ?? "<null>"));
	}
}
