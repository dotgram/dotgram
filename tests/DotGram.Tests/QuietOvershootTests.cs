using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A refused input is read quietly, then again recording, with the turns behind shut doors tried only from where the
/// quiet reading got (<c>Failure.Doors</c>). The quiet reading of the methods' reader gives back nothing a call of a
/// rule the engine scans first recorded where it matched, so it may get further than the recording reading does; where
/// it did, the doors below where it got are shut to a reading that never gets there, and the recording reading is made
/// once more with its doors no further than where it ended. Whatever the quiet reading says it got to, a refusal is
/// then the one a reading with every door open says.
/// </summary>
/// <remarks>
/// No grammar is known on which the quiet reading gets further by itself: what a call gives back lies where the
/// reading goes on from, and what refuses there is recorded by both. So the quiet reading is told here that it got as
/// far as it could, by its failure beginning there: every door of the reading after it is shut, and only the reading
/// made once more opens them again. Without it the turns a loop could not begin go unsaid: <c>"cb;x"</c> below is
/// <c>Expected end of input.</c> where it is <c>Expected Item or end of input.</c>.
/// </remarks>
public sealed class QuietOvershootTests
{
	/// <summary>
	/// The quiet reading's failure as the entry writes it.
	/// </summary>
	const string Quiet = "new Failure { Quiet = true";

	/// <summary>
	/// The same failure, got as far as it could before the reading began.
	/// </summary>
	const string Overshot = "new Failure { Position = 1 << 24, Quiet = true";

	public static TheoryData<string, CarrierKind> Shapes()
	{
		var shapes = new TheoryData<string, CarrierKind>();

		foreach (var name in Grammars.Keys)
			foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Deferred, CarrierKind.Immediate })
				shapes.Add(name, carrier);

		return shapes;
	}

	/// <summary>
	/// What a refused input is told is the same whether the quiet reading got as far as it did or as far as it could,
	/// and an accepted input is accepted alike.
	/// </summary>
	[Theory]
	[MemberData(nameof(Shapes))]
	public void A_quiet_reading_that_got_further_leaves_the_refusal_as_it_was(string name, CarrierKind carrier)
	{
		var (grammar, alphabet) = Grammars[name];

		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Direct        = true,
			Carrier       = carrier,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var source = Assert.Single(result.Sources).Text;

		Assert.Contains(Quiet, source, StringComparison.Ordinal);

		var read     = EmittedCode.Compile(source, "Grammar");
		var overshot = EmittedCode.Compile(source.Replace(Quiet, Overshot, StringComparison.Ordinal), "Grammar");
		var refused  = 0;

		foreach (var input in Inputs(alphabet, 4))
		{
			var said = Answer(read, input);

			Assert.Equal(said, Answer(overshot, input));

			if (said.StartsWith("refused", StringComparison.Ordinal))
				refused++;
		}

		Assert.True(refused > 0, $"{name} refused nothing");
	}

	/// <summary>
	/// The one refusal the remarks name, said as it is said with every door open.
	/// </summary>
	[Fact]
	public void A_loop_that_could_not_begin_is_said_beside_what_followed_it()
	{
		var result = GramCompiler.Compile(Grammars["turnsBeforeTheEnd"].Grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Direct        = true,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		var source   = Assert.Single(result.Sources).Text;
		var overshot = EmittedCode.Compile(source.Replace(Quiet, Overshot, StringComparison.Ordinal), "Grammar");

		Assert.Equal("refused at 3: Expected Item or end of input.", Answer(overshot, "cb;x"));
	}

	/// <summary>
	/// The grammars, and the characters their inputs are made of. A loop whose turn a door keeps shut, before the
	/// end; a rule the engine scans first, whose call gives back what it recorded where it matched, at the start of
	/// the input and between two keywords.
	/// </summary>
	static readonly Dictionary<string, (string Grammar, string Alphabet)> Grammars = new()
	{
		["turnsBeforeTheEnd"] = (
			"""
			Lead  : @string   = ['c'..'z']+ => @("c") | none => @("")
			Item  : @string   = t: 'b' => @(t)
			Start : @string[] = Lead & (Item & ';')* & eof
			parse Start
			""",
			"cb;x"),

		["givenBackAtTheStart"] = (
			"""
			S     : @int   = ['a'..'z']+ => @(1) | none => @(0)
			Start : @int[] = S & (',' & S)*
			parse Start
			""",
			"a,*"),

		["keywords"] = (
			"""
			wordboundary = ['a'..'z']
			Kw    = "ab"
			Word  = ['a'..'z']+
			Start = Word & Kw & ';'
			      | 'a' & ('0' & 'x')* & ';'
			parse Start
			""",
			"ab0x;"),
	};

	static IEnumerable<string> Inputs(string alphabet, int longest)
	{
		var layer = new List<string> { "" };

		for (var length = 0; length <= longest; length++)
		{
			foreach (var input in layer)
				yield return input;

			layer = [.. layer.SelectMany(one => alphabet.Select(c => one + c))];
		}
	}

	/// <summary>
	/// What the parse of a string said: accepted, or refused at a place in words.
	/// </summary>
	static string Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return match.IsSuccess ? "accepted" : $"refused at {match.Position}: {match.Error}";
	}
}
