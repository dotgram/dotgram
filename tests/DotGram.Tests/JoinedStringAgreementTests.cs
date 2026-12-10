using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A string value built from pieces — a string nested in a string of its own rule, a list joined with what lies between
/// its items, a run whose separator may be missing, a name a guard compares after an element was read again — is the
/// same string in every reading: by methods, by the flat machine and by the engine, on every carrier, from a string and
/// from a reader.
/// </summary>
/// <remarks>
/// A string read as a part of another is held as it stands and written once where it leaves the joins, and a rule that
/// hands back the text it captured is held as the text its call stood on; both are decided by the carrier and by whether
/// the reading reads its text again, so each reading is asked here, beside the exact strings. What they cost as they
/// grow is DotGram.Tests.Slow's <c>JoinedStringGrowthTests</c>.
/// </remarks>
public sealed class JoinedStringAgreementTests
{
	const string Grammar = """
		trivia = { ' '* }

		namespace L
		{
			trivia = none

			Letters  = ['a'..'z']+
			NameText = ['a'..'z'] & ['a'..'z' | '-']*
			Space    = ' '*
		}

		Word   : @string = w: L.Letters => @("W:" + w)
		Nest   : @string = Word & ('<' & Nest & '>')?
		Seams  : @string = Word & (',' & Word)*
		Marked : @string = (Word & ';'?)+

		Element : @string = '<' & name: Name & { attributes: Attribute* } & L.Space & '>' & "</" & close: Name & '>' & when @(name == close)
		                        => @(name + "[" + string.Join(",", attributes) + "]")
		                  | '<' & name: Name & { attributes: Attribute* } & L.Space & "/>" => @(name + "/" + string.Join(",", attributes))
		Attribute : @string = L.Space & name: Name & '=' & value: Name => @(name + "=" + value)
		Name      : @string = text: L.NameText => @(text)

		parse Nest
		parse Seams
		parse Marked
		parse Element
		""";

	/// <summary>A publication, an input, and the string it builds; null where it is refused.</summary>
	public static TheoryData<string, string, string?> Rows()
	{
		var rows = new TheoryData<string, string, string?>();

		foreach (var depth in new[] { 0, 1, 3, 20 })
			rows.Add("Nest", Nested(depth), NestedValue(depth));

		rows.Add("Seams",   "ab",                    "W:ab");
		rows.Add("Seams",   "ab , ab , ab",          "W:ab , W:ab , W:ab");
		rows.Add("Seams",   "ab,cd ,  ef",           "W:ab,W:cd ,  W:ef");
		rows.Add("Seams",   "ab , ",                 null);
		rows.Add("Marked",  "ab; ab ab; ab",         "W:ab; W:ab W:ab; W:ab");
		rows.Add("Marked",  "ab;;",                  null);
		rows.Add("Element", "<ab></ab>",             "ab[]");
		rows.Add("Element", "<ab/>",                 "ab/");
		rows.Add("Element", "<ab x=y z=w ></ab>",    "ab[x=y,z=w]");
		rows.Add("Element", "<a-b c=d/>",            "a-b/c=d");
		rows.Add("Element", "<ab></ac>",             null);
		rows.Add("Element", "<abc x=y/>",            "abc/x=y");

		return rows;
	}

	sealed record Reading(string Name, bool Direct, CarrierKind Carrier);

	static readonly Reading[] Readings =
	[
		new("methods",             true,  CarrierKind.Auto),
		new("methods immediate",   true,  CarrierKind.Immediate),
		new("methods tape",        true,  CarrierKind.Deferred),
		new("engine",              false, CarrierKind.Auto),
		new("engine immediate",    false, CarrierKind.Immediate),
		new("engine tape",         false, CarrierKind.Deferred),
	];

	static readonly Lazy<(string Name, Type Parser)[]> Built = new(() => [.. Readings.Select(static one => (one.Name, Build(one)))]);

	[Theory]
	[MemberData(nameof(Rows))]
	public void A_joined_string_is_the_same_string_in_every_reading(string publication, string input, string? expected)
	{
		var answers = new List<string>();

		foreach (var (name, parser) in Built.Value)
		{
			answers.Add($"{name}, string: {Read(parser, publication, input, buffered: false) ?? "refused"}");
			answers.Add($"{name}, reader: {Read(parser, publication, input, buffered: true) ?? "refused"}");
		}

		Assert.True(
			answers.All(one => one.EndsWith(": " + (expected ?? "refused"), StringComparison.Ordinal)),
			$"{publication} \"{input}\", expected {expected ?? "refused"}:\n  " + string.Join("\n  ", answers));
	}

	static Type Build(Reading reading)
	{
		var options = new GramCompilerOptions
		{
			ClassName      = "Joined",
			Direct         = reading.Direct,
			Carrier        = reading.Carrier,
			BufferedInput  = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		};

		var result = MachineAxis.Compile(Grammar, options, lowers: reading.Direct);

		EmittedCode.Quiet(result.Diagnostics, GramCompiler.BufferedUnsupported);

		if (!reading.Direct)
			Assert.Equal(["engine"], MachineAxis.Machines(result));

		return EmittedCode.Compile(
			result.Sources[0].Text, "Joined", sourceParts: result.Sources.Skip(1).Select(static one => one.Text)).GetType("Joined")!;
	}

	/// <summary>The string a publication built, or null where it refused.</summary>
	static string? Read(Type parser, string publication, string input, bool buffered)
	{
		var match = buffered
			? parser.GetMethod("TryParse" + publication, [typeof(TextReader), typeof(int?), typeof(int?)])!.Invoke(null, [new StringReader(input), 1, null])!
			: parser.GetMethod("TryParse" + publication, [typeof(string)])!.Invoke(null, [input])!;

		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)! ? (string?)match.GetType().GetProperty("Value")!.GetValue(match) : null;
	}

	static string Nested(int depth)
	{
		return string.Concat(Enumerable.Repeat("ab <", depth)) + "ab" + new string('>', depth);
	}

	/// <summary>Every level's word, the space after it and the bracket, the innermost word, and the brackets closing.</summary>
	static string NestedValue(int depth)
	{
		return string.Concat(Enumerable.Repeat("W:ab <", depth)) + "W:ab" + new string('>', depth);
	}
}
