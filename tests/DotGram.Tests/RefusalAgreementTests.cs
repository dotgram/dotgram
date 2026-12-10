using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// One refusal, one sentence: a grammar refuses an input in the same words whichever way it is read —
/// by methods, by the engine, on the tape or the immediate carrier, traced — and whatever it is read
/// from — a string, a reader, a stream, bytes held whole, a list of segments or a sequence of them —
/// and whether the collection is parsed whole or its elements are yielded.
/// </summary>
/// <remarks>
/// <para>
/// Each grammar here is compiled in every rendering, and each input is read through every form the
/// rendering publishes. Every refusal is then a sentence and a place: a match's <c>Error</c> and its
/// <c>Position</c>, or what a form that throws says before <c>at</c> and after it. The sentences of one
/// input are one sentence; its places are one place, as an offset where the form counts offsets and as
/// a line and a column where it counts segments; and an input every form accepts is the same value in
/// every form, a recovered element's message included.
/// </para>
/// <para>
/// The shapes are the ones the forms once worded differently: a choice whose literal run gave way to
/// the alternative after it, a choice that passed alternatives over on their first character, a
/// repetition that could not begin where a buffer was refused, a collection that ends where its
/// element is refused, offset 0, the fewest elements of <c>Row+</c>, a lexeme as the element a yield
/// hands over, a streamed parse over segments, and a recovered element's message.
/// </para>
/// </remarks>
public sealed partial class RefusalAgreementTests
{
	/// <summary>
	/// A refusal is one sentence in every form of a rendering, held over the inputs each shape is given, by methods and in
	/// the engine on the tape: DotGram.Tests.Slow reads every input over each shape's alphabet as well, in every rendering.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_refusal_is_one_sentence_in_every_rendering_and_carrier(string name)
	{
		OneSentence(name, whole: false);
	}

	/// <summary>
	/// A buffered yield over a trace build tells the sink of the refusal it throws, as every other form
	/// tells it, in the words it throws: the sink was handed nothing of an element a reader refused.
	/// </summary>
	[Fact]
	public void A_traced_yield_tells_its_sink_what_it_refused()
	{
		const string members = """
			public sealed class Heard : GramTrace
			{
				public string Said = "";

				public override void Rejected(long position, string message)
				{
					Said += position + " " + message + ";";
				}
			}

			public static string Rejections(global::System.Func<object?> read)
			{
				var heard = new Heard();

				using (Tracing(heard))
				{
					try
					{
						read();
					}
					catch (global::System.FormatException)
					{
					}
				}

				return heard.Said;
			}
			""";

		foreach (var direct in new[] { true, false })
		{
			var result = GramCompiler.Compile(Shapes["ties"].Grammar, Options(new Rendering("traced", direct, CarrierKind.Auto, true), buffered: true));

			Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

			var assembly = EmittedCode.Compile(
				result.Sources[0].Text, "Grammar", declarationMembers: "\n#nullable enable\n" + members,
				sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
			var host     = assembly.GetType("Grammar")!;
			var each     = host.GetMethods().Single(one => one.Name == "Each" && one.GetParameters()[0].ParameterType == typeof(TextReader));
			var heard    = (string)host.GetMethod("Rejections")!.Invoke(null, [new Func<object?>(() =>
			{
				var parameters = each.GetParameters();
				var arguments  = new object?[parameters.Length];

				arguments[0] = new StringReader("ab;1");

				for (var i = 1; i < arguments.Length; i++)
					arguments[i] = Type.Missing;

				return ((IEnumerable)each.Invoke(null, arguments)!).Cast<object>().ToList();
			})])!;

			Assert.Equal("3 Expected \"ab\", \"ac\", 'b' or end of input.;", heard);
		}
	}
}
