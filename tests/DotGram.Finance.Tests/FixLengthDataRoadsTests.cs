using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Finance.Fix;

using Xunit;

using Fix44 = DotGram.Finance.Fix.Fix44;

namespace DotGram.Finance.Tests;

/// <summary>
/// A length field decides how the data field after it is read, so every road FixGrammar is read by
/// must carry the length's construction before the data field's <c>switch</c> runs: the reader by
/// methods over a string and over octets, the buffered readers over a reader and a stream, and the
/// engine, which reads the lazy form over a string (<c>ReadFields(string)</c>) one field a step and
/// builds each field before the next is read.
/// </summary>
/// <remarks>
/// The data in these samples holds the separator, a digit run and an <c>=</c>, which a field read as
/// text would be cut at or misread by: a road that read the length late answers <c>Invalid</c> for
/// the data and what follows it instead of <c>Data</c>.
/// </remarks>
public sealed class FixLengthDataRoadsTests
{
	public static TheoryData<string, string> Samples => new()
	{
		{ "35=D|95=3|96=a|b|",                       "Text, Integer, Data:a|b" },
		{ "35=D|95=3|96=a|b",                        "Text, Integer, Data:a|b" },
		{ "95=0|96=|55=X|",                          "Integer, Data:, Text" },
		{ "95=7|96=1=2|3=4|55=X|",                   "Integer, Data:1=2|3=4, Text" },
		{ "90=1|91=||212=5|213=<a|/>|354=1|355=||",  "Integer, Data:|, Integer, Data:<a|/>, Integer, Data:|" },
		{ "95=2|96=ab|95=2|96=||",                   "Integer, Data:ab, Integer, Data:||" },

		// A field refused before the pair and between its two halves, and a length past the end: each
		// road steps over the refused field alike.
		{ "x|95=3|96=a|b|",                          "Invalid, Integer, Data:a|b" },
		{ "95=3|x|96=a|b|",                          "Integer, Invalid, Data:a|b" },
		{ "95=9|96=ab|",                             "Integer, Invalid" },
	};

	[Theory]
	[MemberData(nameof(Samples))]
	public void Every_road_reads_the_data_by_the_length_before_it(string log, string expected)
	{
		var wire = log.Replace('|', '\u0001');

		foreach (var (road, fields) in Roads(wire, log))
		{
			var separator = road.StartsWith("log", StringComparison.Ordinal) ? '|' : '\u0001';

			Assert.True(expected == Show(fields, separator), $"{road}: {Show(fields, separator)}");
		}
	}

	static IEnumerable<(string Road, FixField[] Fields)> Roads(string wire, string log)
	{
		var framings = new[]
		{
			("wire", wire, Fix44.Fix44Context.Default),
			("log",  log,  Fix44.Fix44Context.Log),
		};

		foreach (var (framing, text, context) in framings)
		{
			var octets  = Encoding.Latin1.GetBytes(text);
			var reading = new FixGrammar.FixReading(context);

			yield return ($"{framing} string, methods",  Fix44.FixParser.ParseFields(text, context));
			yield return ($"{framing} octets, methods",  Fix44.FixParser.ParseFields(octets, context));
			yield return ($"{framing} reader, buffered", [.. Fix44.FixParser.ReadFields(new StringReader(text), context)]);
			yield return ($"{framing} stream, buffered", [.. Fix44.FixParser.ReadFields(new MemoryStream(octets), context)]);

			// The lazy form over a string is read by the engine, a field a step.
			var lazily = context.Framing == FixFraming.Log
				? FixGrammar.ReadLogFields(text, reading)
				: FixGrammar.ReadFields(text, reading);

			yield return ($"{framing} string, engine", [.. lazily]);
		}
	}

	/// <summary>Each field's kind, and a data field's octets with the separator shown as '|'.</summary>
	static string Show(FixField[] fields, char separator)
	{
		return string.Join(", ", fields.Select(field => field is FixField.Data data
			? "Data:" + Encoding.Latin1.GetString(data.Value.Span).Replace(separator, '|')
			: field.GetType().Name));
	}
}
