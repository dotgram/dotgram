using System;
using System.IO;
using System.Linq;

using DotGram.Grammar;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Generated code names the framework by its full name, from <c>global::</c>: a host whose own
/// namespace declares a type called <c>System</c>, <c>Math</c>, <c>Span</c>, <c>String</c> or
/// <c>Exception</c>, or whose class declares one of them, builds its parser as any other host does.
/// </summary>
/// <remarks>
/// A name the generated code wrote as <c>System.ReadOnlySpan&lt;char&gt;</c> found the host's
/// <c>System</c> first, and the consumer's build failed with CS0234 in a file they did not write; a
/// <c>Math.Max</c> found a <c>Math</c> of theirs. Every snapshot grammar, in every rendering it is taken
/// in, is compiled beside such a host.
/// </remarks>
public sealed class ShadowedNameTests
{
	/// <summary>Types a host may well declare, whose names the framework also has.</summary>
	const string Shadows = "class System { } class Math { } class Span { } class String { } class Exception { } class Array { } class Buffer { }";

	[Theory]
	[MemberData(nameof(SnapshotTests.Snapshots), MemberType = typeof(SnapshotTests))]
	public void A_host_that_declares_framework_names_builds_its_parser(string name)
	{
		var text = File.ReadAllText(Path.Combine(SnapshotTests.Directory, name + ".gram"));

		foreach (var (options, declarations) in SnapshotTests.Renderings(name, text))
		{
			// What C# 11 is asked for is compiled at C# 11 (SnapshotTests), which this harness does not.
			if (options.Utf8Literals)
				continue;

			var result = GramCompiler.Compile(text, options);
			var sources = result.Sources;

			// The host's namespace declares them, and so does the host's class: both are looked in before the
			// framework by a name that is not written from `global::`.
			var errors = EmittedCode.Errors(
				sources[0].Text, options.ClassName, options.Namespace,
				(declarations ?? "") + " " + Shadows.Replace("class System { } ", "", StringComparison.Ordinal),
				sources.Skip(1).Select(static source => source.Text).Append($"namespace {options.Namespace} {{ {Shadows} }}"));

			Assert.True(
				errors.Length == 0,
				$"{name}: " + string.Join(Environment.NewLine, errors.Select(static one => one.ToString()).Distinct().Take(40)));
		}
	}

	/// <summary>
	/// The same through the generator a build runs, which spells what it reads of the host — a recognizer's
	/// signature, a rule's type, the context — as the host's symbols say it: in a host that declares them,
	/// the generated file builds.
	/// </summary>
	[Fact]
	public void A_host_that_declares_framework_names_builds_through_the_generator()
	{
		const string source = """"
			using System;
			using System.Collections.Generic;

			namespace Host
			{
				class System { }
				class Math { }
				class Span { }
				class String { }
				class Exception { }
				class Array { }
				class Buffer { }

				[DotGram.Gram("""
					@using System;
					@using System.Collections.Generic;
					@using Pairs = System.Collections.Generic.KeyValuePair<string, int>;
					Num   : @int    = d: ['0'..'9']+ => @(int.Parse(d))
					Item  : @int    = n: Num & ';' => @(n)
					Items : @int[]  = Item*
					Word  : @string = w: @Letters:+ => @(w)
					Words : @List<string> = ws: Word* => @(new List<string>(ws))
					Pair  : @KeyValuePair<string, int> = k: Word & '=' & v: Num & when @(v >= 0) => @(new KeyValuePair<string, int>(k, v))
					parse Items
					parse Items as Each yield
					parse Items as Bytes stream bytes
					parse Items as Lines stream
					parse Words
					parse Pair
					parse Pair as Aliased : @Pairs
					find Num
					""")]
				public partial class Parser
				{
					static bool Letters(ReadOnlySpan<char> input, ref int position)
					{
						var start = position;

						while (position < input.Length && char.IsLetter(input[position]))
							position++;

						return position > start;
					}
				}
			}
			"""";

		var run    = GeneratorDriverTests.RunGenerator(source, out var output);
		var errors = output.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(static one => one.Severity == DiagnosticSeverity.Error)
			.ToArray();

		Assert.DoesNotContain(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);
		Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(static one => one.ToString()).Distinct().Take(40)));
	}
}
