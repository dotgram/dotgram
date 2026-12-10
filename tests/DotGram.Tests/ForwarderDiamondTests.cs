using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A diamond of forwarding rules — each level two ways down to the same rule — is resolved once a rule, each source kept
/// once with the shortest way through it. Whatever it keeps, the parser answers as the one that calls every forwarder as
/// it is written: the same verdict, place and value on every input, with a value read through the diamond, a guard on
/// it after, the forwarders' own <c>on fail</c>, a choice that gives back, and a left recursion through a forwarder; and
/// it says one thing of a refusal by methods and by the engine, on both carriers.
/// </summary>
/// <remarks>
/// What the diamonds cost as they deepen is <c>DiamondGrowthTests</c>; what a refusal names where two ways reach a source
/// is <c>RejectionMessageTests</c>. The parser that calls the forwarders as written may order a refusal's expected list
/// otherwise (GramCompilerOptions.CollapseForwarders), so its words are not compared.
/// </remarks>
public sealed class ForwarderDiamondTests
{
	const int Depth = 5;

	/// <summary>A diamond of <see cref="Depth"/> levels over <paramref name="base"/>, each level written by <paramref name="level"/>.</summary>
	static string Diamond(string @base, Func<int, string> level)
	{
		return @base + "\n" + string.Join("\n", Enumerable.Range(1, Depth).Select(level)) + "\n";
	}

	public static TheoryData<string, string, string> Shapes()
	{
		var top = string.Create(CultureInfo.InvariantCulture, $"B{Depth}");

		return new TheoryData<string, string, string>
		{
			{
				"valued, a guard after",
				Diamond(
					"B0 : @string = 'a' & 'c' => @(\"ac\") | 'a' => @(\"a\") | 'b' => @(\"b\")",
					static l => string.Create(CultureInfo.InvariantCulture, $"B{l} : @string = x: B{l - 1} => @(x) | y: B{l - 1} => @(y)")) +
					$"Start : @string = v: {top} & when @(v != \"b\") on fail \"the base read b\" & ('c' | 'd') => @(v)",
				"abcd"
			},
			{
				"the forwarders' own on fail",
				Diamond(
					"B0 : @string = 'a' => @(\"a\") | 'b' & 'b' => @(\"bb\")",
					static l => string.Create(CultureInfo.InvariantCulture, $"B{l} : @string on fail \"no B{l}\" = x: B{l - 1} => @(x) | y: B{l - 1} => @(y)")) +
					$"Start : @string = v: {top} & ';' & w: {top} => @(v + w)",
				"ab;"
			},
			{
				"transparent, giving back",
				Diamond("B0 = 'a' & 'c' | 'a'", static l => string.Create(CultureInfo.InvariantCulture, $"B{l} = B{l - 1} | B{l - 1}")) +
					$"Start : @int = {top} & 'c' & n: Count => @(n)\nCount : @int = c: 'x'* => @(c.Length)",
				"acx"
			},
			{
				"a guard inside",
				Diamond(
					"B0 : @int = d: ['0'..'9']+ & when @(d.Length < 4) => @(d.Length)",
					static l => string.Create(CultureInfo.InvariantCulture, $"B{l} : @int = x: B{l - 1} => @(x) | y: B{l - 1} => @(y)")) +
					$"Start : @int = v: {top} & when @(v < 3) on fail \"too long\" & (';' & w: {top} => @(v * 10 + w) | ';'? => @(v))",
				"12;"
			},
			{
				"a left recursion through a forwarder",
				"""
				E : @string = l: E & '+' & r: T => @("(" + l + "+" + r + ")") | t: T => @(t)
				T : @string = f: F => @(f) | g: F => @(g)
				F : @string = 'n' => @("n") | '(' & e: E & ')' => @("[" + e + "]")
				Start : @string = e: E => @(e)
				""",
				"n+()"
			},
		};
	}

	sealed record Reading(string Name, bool Direct, CarrierKind Carrier, bool Collapses);

	static readonly Reading[] Readings =
	[
		new("as written",        true,  CarrierKind.Immediate, false),
		new("methods immediate", true,  CarrierKind.Immediate, true),
		new("methods tape",      true,  CarrierKind.Deferred,  true),
		new("engine immediate",  false, CarrierKind.Immediate, true),
		new("engine tape",       false, CarrierKind.Deferred,  true),
	];

	[Theory]
	[MemberData(nameof(Shapes))]
	public void A_diamond_answers_as_the_parser_that_calls_its_forwarders_as_written(string name, string grammar, string alphabet)
	{
		var built    = Readings.Select(reading => (reading, Type: Build(grammar + "\nparse Start\n", reading))).ToArray();
		var wrong    = new List<string>();
		var compared = 0;

		foreach (var input in Inputs(alphabet, 4))
		{
			var answers = built.Select(one => (one.reading, Answer: Answer(one.Type, input))).ToArray();
			var written = answers[0].Answer;

			foreach (var (reading, answer) in answers.Skip(1))
			{
				if (answer.Read != written.Read)
					wrong.Add($"\"{input}\": {reading.Name} {answer.Read}, as written {written.Read}");

				if (answer.Said != answers[1].Answer.Said)
					wrong.Add($"\"{input}\": {reading.Name} says \"{answer.Said}\", methods immediate \"{answers[1].Answer.Said}\"");
			}

			compared++;
		}

		Assert.True(wrong.Count == 0, $"{name}:\n" + string.Join("\n", wrong.Take(20)));
		Assert.True(compared > 80, $"{name}: {compared} inputs");
	}

	static Type Build(string grammar, Reading reading)
	{
		var options = new GramCompilerOptions
		{
			ClassName          = "Diamond",
			Direct             = reading.Direct,
			Carrier            = reading.Carrier,
			CollapseForwarders = reading.Collapses,
			SymbolResolver     = PermissiveSymbolResolver.Instance,
			CSharpScanner      = RoslynCSharpScanner.Instance,
		};

		var result = MachineAxis.Compile(grammar, options, lowers: reading.Direct);

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(
			result.Sources[0].Text, "Diamond", sourceParts: result.Sources.Skip(1).Select(static one => one.Text)).GetType("Diamond")!;
	}

	/// <summary>The verdict, the place and the value, and what a refusal says.</summary>
	static (string Read, string Said) Answer(Type parser, string input)
	{
		var match = parser.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;
		var type  = match.GetType();

		object? Get(string property)
		{
			return type.GetProperty(property)!.GetValue(match);
		}

		return (bool)Get("IsSuccess")!
			? ($"read {Get("Value")}", "")
			: ($"refused at {Get("Position")}", (string)Get("Error")!);
	}

	static IEnumerable<string> Inputs(string alphabet, int longest)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var length = 1; length <= longest; length++)
		{
			level = [.. level.SelectMany(prefix => alphabet.Select(c => prefix + c))];

			foreach (var input in level)
				yield return input;
		}
	}
}
