using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A reader writes a part whose text another part of it has already once: the second place calls
/// the first, in the same rule or in another, and a part that comes to the same text only once the
/// parts it calls are merged is merged too.
/// </summary>
/// <remarks>
/// <para>
/// The same construct stands in many places of a grammar — <c>('/' &amp; Segment)*</c> in four of
/// RFC 3986's paths — and each place wrote a method of its own with the same text under another
/// name: T-SQL's reader carried 461 of them among 2,158 parts, PostgreSQL's 142 of 672. Two
/// methods of one struct with the same parameters and the same text do the same thing, so the
/// second is a call to the first.
/// </para>
/// <para>
/// Here the run's turn is the same text in three rules, and <c>PathRooted</c> is
/// <c>PathAbsolute</c> under another name, whose outer part differs from the other's only by the
/// name of the turn it calls until the turns are merged. The answers are held to the rules each
/// of them stands for.
/// </para>
/// </remarks>
public sealed class RepeatedPartTests
{
	const string Paths =
		"""
		using Lexical;
		namespace Lexical
		{
			trivia = none
			Pchar        = ['a'..'z'] | '%' & ['0'..'9'] & ['0'..'9']
			Segment      = Pchar*
			SegmentNz    = Pchar+
			PathAbEmpty  = ('/' & Segment)*
			PathAbsolute = '/' & (SegmentNz & ('/' & Segment)*)?
			PathRooted   = '/' & (SegmentNz & ('/' & Segment)*)?
			PathRootless = SegmentNz & ('/' & Segment)*
		}
		Start : @string
			= "//" & a: PathAbEmpty  => @("e" + a)
			| b: PathAbsolute        => @("a" + b)
			| '~' & d: PathRooted    => @("r" + d)
			| c: PathRootless        => @("l" + c)
			| ""                     => @("")
		parse Start

		""";

	static IReadOnlyList<string> Sources(CarrierKind carrier, bool trace)
	{
		var result = GramCompiler.Compile(Paths, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Carrier       = carrier,
			Trace         = trace,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return [.. result.Sources.Select(static source => source.Text)];
	}

	/// <summary>Every part a reader writes, by name: its parameters and its body, its own name taken out.</summary>
	static Dictionary<string, string> Parts(string source)
	{
		var parts = new Dictionary<string, string>(StringComparer.Ordinal);

		foreach (Match part in Regex.Matches(source, @"^(\t+)public int (ReadPart\d+_\w+)(\(.*?\)\r?\n\1\{.*?\n\1\})", RegexOptions.Multiline | RegexOptions.Singleline))
			parts.Add(part.Groups[2].Value, part.Groups[3].Value.Replace(part.Groups[2].Value, "", StringComparison.Ordinal));

		return parts;
	}

	[Theory]
	[InlineData(CarrierKind.Auto, false)]
	[InlineData(CarrierKind.Immediate, false)]
	[InlineData(CarrierKind.Deferred, false)]
	[InlineData(CarrierKind.Auto, true)]
	public void A_part_of_the_same_text_is_written_once(CarrierKind carrier, bool trace)
	{
		var parts = Parts(string.Concat(Sources(carrier, trace)));

		Assert.NotEmpty(parts);

		foreach (var same in parts.GroupBy(static one => one.Value, StringComparer.Ordinal))
			Assert.True(same.Count() == 1, $"the same text under {string.Join(", ", same.Select(static one => one.Key))}");

		// The turn is PathAbEmpty's, and the outer part of the absolute path is PathAbsolute's:
		// the rules that repeat them write nothing of their own.
		Assert.DoesNotContain(parts.Keys, static name => name.EndsWith("_Lexical_PathRooted", StringComparison.Ordinal));
		Assert.DoesNotContain(parts.Keys, static name => name.EndsWith("_Lexical_PathRootless", StringComparison.Ordinal));
	}

	static readonly string[] Inputs =
	[
		"/", "/a", "/a/b", "/a//b", "/%12/a", "/%1", "/a/%", "/a/b/", "/A", "/a/B", "/ab/%1x/c",
	];

	[Theory]
	[InlineData(CarrierKind.Auto)]
	[InlineData(CarrierKind.Immediate)]
	[InlineData(CarrierKind.Deferred)]
	public void The_rules_that_share_a_part_answer_as_their_own(CarrierKind carrier)
	{
		var sources  = Sources(carrier, trace: false);
		var assembly = EmittedCode.Compile(sources[0], sourceParts: sources.Skip(1));

		foreach (var input in Inputs)
		{
			var absolute = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);
			var rooted   = EmittedCode.Match(assembly, "Grammar", "TryParseStart", "~" + input);

			// Every input is an absolute path: behind a '~' it is read the same, and refused one
			// character further on.
			Assert.Equal(absolute.IsSuccess, rooted.IsSuccess);

			if (absolute.IsSuccess)
				Assert.Equal("r" + ((string)absolute.Value!)[1..], rooted.Value);
			else
				Assert.Equal(absolute.Position + 1, rooted.Position);
		}
	}
}
