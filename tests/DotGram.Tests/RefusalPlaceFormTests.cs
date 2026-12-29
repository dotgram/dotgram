using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Where a refusal was, said one way in every form of a publication (docs/syntax.md §7.5): an
/// offset where the form reads a text whose lines it does not count, a line and a column where it
/// does, and the same place wherever two forms read the same text. And what a <c>yield</c> says of
/// an element it could not read: what the parse of the whole collection says at that place.
/// </summary>
public sealed partial class RefusalPlaceFormTests
{
	/// <summary>Rows of letters, each ended by a semicolon; the third of the input below is a digit.</summary>
	const string Rows = """
		Rows : @int[] = Row*
		Row  : @int   = ['a'..'z']+ & ';' => @(1)
		parse Rows
		parse Rows as Lazy yield : @int
		""";

	const string Refused = "ab;c;1";

	/// <summary>The offset where every form of <see cref="Rows"/> refuses <see cref="Refused"/>.</summary>
	const int RefusedAt = 5;

	/// <summary>
	/// Every form over a text without lines says the offset, the same one, after its sentence and
	/// before its full stop: the parse, the reader streamed and buffered, and the yield over each.
	/// The <c>Try</c> form says it as <c>Match.Position</c>, and its message carries none.
	/// </summary>
	[Fact]
	public void Every_form_says_one_offset_one_way()
	{
		var streamed = Build(Rows, buffered: false);
		var buffered = Build(Rows, buffered: true);
		var said     = new List<(string Form, string Message)>();

		var match = EmittedCode.Match(streamed, "Grammar", "TryParseRows", Refused);

		Assert.False(match.IsSuccess);
		Assert.Equal(RefusedAt, match.Position);
		Assert.DoesNotMatch(@" at \d", match.Error!);

		said.Add(("parse", Thrown(() => Call(streamed, "ParseRows", typeof(string), Refused))));
		said.Add(("yield", Thrown(() => Call(streamed, "Lazy", typeof(string), Refused))));
		said.Add(("parse, streamed", Thrown(() => Call(streamed, "ParseRows", typeof(TextReader), new StringReader(Refused)))));
		said.Add(("parse, buffered", Thrown(() => Call(buffered, "ParseRows", typeof(TextReader), new StringReader(Refused)))));
		said.Add(("yield, buffered", Thrown(() => Call(buffered, "Lazy", typeof(TextReader), new StringReader(Refused)))));

		foreach (var (form, message) in said)
		{
			var at = Offset().Match(message);

			Assert.True(at.Success, $"{form}: {message}");
			Assert.Equal(RefusedAt.ToString(CultureInfo.InvariantCulture), at.Groups[1].Value);
		}
	}

	/// <summary>
	/// A refused element of a <c>yield</c> says what was expected there, with the same text the parse
	/// of the whole collection gives at that place, over a string and over a reader, in every
	/// rendering: a character no element begins with, a character inside one, the input ending inside
	/// one, and the end of the input said beside the element where the collection could have ended.
	/// </summary>
	[Theory]
	[MemberData(nameof(Renderings))]
	public void A_refused_element_says_what_the_parse_of_the_collection_says_there(string rendering, bool direct, CarrierKind carrier)
	{
		var wrong = new List<string>();

		foreach (var (shape, grammar) in ElementShapes)
		{
			var overString = Build(grammar, buffered: false, direct, carrier);
			var overReader = Build(grammar, buffered: true, direct, carrier);

			foreach (var input in new[] { "ab;1", "ab;;", "ab;cd", "ab;c", "1", ";", "ab;c;-" })
			{
				// The buffered parse of the collection says only the end of the input where it refuses at
				// the very start, which the one over a string does not: both yields say what that one says.
				var whole    = Thrown(() => Call(overString, "ParseRows", typeof(string), input));
				var yielded  = Thrown(() => Call(overString, "Lazy", typeof(string), input));
				var buffered = Thrown(() => Call(overReader, "Lazy", typeof(TextReader), new StringReader(input)));

				// A direct buffered yield says its refusal by the rule, where the forms over a string are read by a recognizer
				// that words it as it did: the same place, not the same words.
				var alike = direct
					? buffered.StartsWith("Expected ", StringComparison.Ordinal) && Offset().Match(buffered).Value == Offset().Match(whole).Value
					: buffered == whole;

				if (!whole.StartsWith("Expected ", StringComparison.Ordinal) || yielded != whole || !alike)
					wrong.Add($"{shape}, {input}: parse {whole} | yield {yielded} | buffered yield {buffered}");
			}
		}

		Assert.True(wrong.Count == 0, rendering + ": " + string.Join("; ", wrong));
	}

	/// <summary>
	/// Empty input: a collection that must hold an element is refused by what the element wanted, as
	/// its parse refuses it, over a string, a reader, bytes and segments; one that may hold none is
	/// read as empty.
	/// </summary>
	[Theory]
	[MemberData(nameof(Renderings))]
	public void Empty_input_is_refused_as_the_parse_of_the_collection_refuses_it(string rendering, bool direct, CarrierKind carrier)
	{
		foreach (var (repeat, must) in new[] { ("+", true), ("*", false) })
		{
			var grammar    = $"Rows : @int[] = Row{repeat}\nRow : @int = ['a'..'z']+ & ';' => @(1)\nparse Rows\nparse Rows as Lazy yield : @int\n";
			var overString = Build(grammar, buffered: false, direct, carrier);
			var overBytes  = Build(grammar, buffered: true, direct, carrier, bytes: true);
			var segments   = Build(Segments.Replace("Row*", "Row" + repeat, StringComparison.Ordinal), buffered: false, direct, carrier);
			var forms      = new (string Form, Func<object?> Read, Func<object?> Parse)[]
			{
				("string", () => Call(overString, "Lazy", typeof(string), ""), () => Call(overString, "ParseRows", typeof(string), "")),
				("reader", () => Call(overBytes, "Lazy", typeof(TextReader), new StringReader("")), () => Call(overString, "ParseRows", typeof(string), "")),
				("stream", () => Call(overBytes, "Lazy", typeof(Stream), new MemoryStream()), () => Call(overString, "ParseRows", typeof(string), "")),
				("bytes", () => Call(overBytes, "Lazy", typeof(byte[]), Array.Empty<byte>()), () => Call(overString, "ParseRows", typeof(string), "")),
				("segments", () => Call(segments, "Lazy", typeof(IReadOnlyList<string>), Array.Empty<string>()),
					() => Call(segments, "ParseRows", typeof(IReadOnlyList<string>), Array.Empty<string>())),
			};

			foreach (var (form, read, parse) in forms)
				if (must)
					Assert.Equal((rendering, form, Thrown(parse)), (rendering, form, Thrown(read)));
				else
					Assert.Empty(((System.Collections.IEnumerable)read()!).Cast<object>());
		}
	}

	/// <summary>
	/// Collections of one element each, published whole and as a <c>yield</c>: an element whose value
	/// is its text, one built by a <c>=&gt;</c>, one made of another rule, and a collection that must
	/// hold one, where the end of the input is no answer at the start.
	/// </summary>
	static readonly (string Shape, string Grammar)[] ElementShapes =
	[
		("text", "Rows : @string[] = Row*\nRow : @string = ['a'..'z']+ & ';'\nparse Rows\nparse Rows as Lazy yield : @string\n"),
		("value", "Rows : @int[] = Row*\nRow : @int = ['a'..'z']+ & ';' => @(1)\nparse Rows\nparse Rows as Lazy yield : @int\n"),
		("made of a rule", "Rows : @int[] = Row*\nRow : @int = Word & ';' => @(1)\nWord = ['a'..'z']+\nparse Rows\nparse Rows as Lazy yield : @int\n"),
		("at least one", "Rows : @string[] = Row+\nRow : @string = ['a'..'z']+ & ';'\nparse Rows\nparse Rows as Lazy yield : @string\n"),
	];

	/// <summary>A rendering per carrier and reader the element may be read by.</summary>
	public static TheoryData<string, bool, CarrierKind> Renderings => new()
	{
		{ "direct",      true,  CarrierKind.Auto },
		{ "engine",      false, CarrierKind.Auto },
		{ "tape",        true,  CarrierKind.Deferred },
		{ "immediate",   true,  CarrierKind.Immediate },
		{ "engine-tape", false, CarrierKind.Deferred },
	};

	/// <summary>
	/// Rows of segments, a letter <c>a</c> and then letters or line breaks: a segment may hold a
	/// line break, which is a character of it and ends no line.
	/// </summary>
	const string Segments = """
		Rows : @int[] = Row*
		Row  : @int   = 'a' & (['a'..'z'] | '\n')* & eos => @(1)
		parse Rows
		parse Rows as Lazy yield : @int
		""";

	/// <summary>The same rows, recovering at the end of a segment and saying what each refused one was told.</summary>
	const string Recovering = """
		Rows : @string[] = Row* recover eos => @(parserMessage)
		Row  : @string   = 'a' & (['a'..'z'] | '\n')* & eos => @("ok")
		parse Rows
		""";

	/// <summary>
	/// Over segments, a line is a segment and a column an offset in it, in every form that reads them:
	/// the parse over a list and over a sequence it streams, the yield, and what a recovering
	/// repetition tells of an element it stepped over, whose line breaks inside a segment end no line.
	/// </summary>
	[Fact]
	public void Over_segments_every_form_says_one_line_and_column()
	{
		var refusing   = Build(Segments, buffered: false);
		var recovering = Build(Recovering, buffered: false);
		string[] input = ["a\nb", "a\n", "x"];
		var said       = new List<(string Form, string Message)>
		{
			("parse, list", Thrown(() => Call(refusing, "ParseRows", typeof(IReadOnlyList<string>), input))),
			("parse, streamed", Thrown(() => Call(refusing, "ParseRows", typeof(IEnumerable<string>), input.Select(static one => one)))),
			("yield", Thrown(() => Call(refusing, "Lazy", typeof(IReadOnlyList<string>), input))),
		};

		var listed = (string[])Call(recovering, "ParseRows", typeof(IReadOnlyList<string>), input)!;
		var told   = ((IEnumerable<string>)Call(recovering, "ParseRows", typeof(IEnumerable<string>), input.Select(static one => one))!).ToArray();

		Assert.Equal(["ok", "ok"], listed[..2]);
		Assert.Equal(["ok", "ok"], told[..2]);
		Assert.Equal(3, listed.Length);
		Assert.Equal(3, told.Length);

		said.Add(("recover, list", listed[2]));
		said.Add(("recover, streamed", told[2]));

		foreach (var (form, message) in said)
			Assert.True(message.EndsWith(" at " + Spoken(3, 1) + ".", StringComparison.Ordinal), $"{form}: {message}");

		// The yield's refused element says what the parse of the whole list says there.
		Assert.Equal(said[0].Message, said[2].Message);
	}

	/// <summary>
	/// A line and a column as the generator spells them (<c>CSharpEmitter.SpokenPlace</c>): <c>line:column</c>,
	/// the one place here that changes with it.
	/// </summary>
	static string Spoken(int line, int column)
	{
		return line.ToString(CultureInfo.InvariantCulture) + ":" + column.ToString(CultureInfo.InvariantCulture);
	}

	/// <summary>An offset, the last thing a message says before its full stop.</summary>
	[GeneratedRegex(@" at (\d+)\.$")]
	private static partial Regex Offset();

	static Assembly Build(
		string grammar, bool buffered, bool direct = true, CarrierKind carrier = CarrierKind.Auto, bool bytes = false)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Direct        = direct,
			Carrier       = carrier,
			BufferedInput = buffered,
			BufferedBytes = bytes,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	static object? Call(Assembly assembly, string method, Type over, object input)
	{
		var found = assembly.GetType("Grammar")!.GetMethods(BindingFlags.Public | BindingFlags.Static)
			.First(one => one.Name == method && one.GetParameters().Length >= 1 && one.GetParameters()[0].ParameterType == over &&
				one.GetParameters().Skip(1).All(static parameter => parameter.IsOptional));
		var arguments = new object?[found.GetParameters().Length];

		arguments[0] = input;

		for (var i = 1; i < arguments.Length; i++)
			arguments[i] = Type.Missing;

		return found.Invoke(null, BindingFlags.OptionalParamBinding, null, arguments, null);
	}

	/// <summary>What a form threw, through the reflection that called it, its answer enumerated where it is lazy.</summary>
	static string Thrown(Func<object?> read)
	{
		try
		{
			if (read() is System.Collections.IEnumerable lazy)
				foreach (var _ in lazy)
				{
				}
		}
		catch (TargetInvocationException invoked) when (invoked.InnerException is FormatException format)
		{
			return format.Message;
		}
		catch (FormatException format)
		{
			return format.Message;
		}

		throw new Xunit.Sdk.XunitException("The form read the input it was meant to refuse.");
	}
}
