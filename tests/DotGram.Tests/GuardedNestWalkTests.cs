using System;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What the walk that builds values for a guard costs on the deferred carrier, where the guard reads a value built inside a
/// recursion: a guard at every level of a nest asks for the level's whole subtree, nearly all of it built for the guards
/// inside, and each walk has to cost what it builds and not the nest below it. Counted by the records the walks list and
/// reach, under <c>DOTGRAM_COUNTS</c>, and not timed; the values are held to the default carrier's, which builds as it reads
/// and has no walk.
/// </summary>
/// <remarks>
/// <para>
/// The walk listed the log from the guard's rule's mark, which on a nest is the whole nest below, at every level: 2.4 billion
/// instructions on 16 KB of an accepted tower. A grammar large enough to divide its walk followed references from the root
/// and was linear; a small one was not, and nor was one with sixteen arms or more, whose one-record path stopped at the first
/// record nobody had asked for yet — a sibling read at every level. Over tokens, where no record strays, the walk stepped over
/// every built record since the mark.
/// </para>
/// <para>
/// Every grammar here builds strings that spell the tree back, and its guards refuse at some levels, so that a reading is
/// given back after the walk has built and indexed what it read, and another alternative writes new records where those stood.
/// </para>
/// </remarks>
public sealed class GuardedNestWalkTests
{
	public enum Shape
	{
		/// <summary>A guard on the inner value at every level.</summary>
		Tower,

		/// <summary>The same with a valued sibling read before the inner value, which no guard asks for.</summary>
		Sibling,

		/// <summary>The sibling tower in a rule with seventeen more alternatives, so that the arms are methods of their own.</summary>
		Padded,

		/// <summary>A right-recursive list whose guard reads the rest of the list.</summary>
		List,

		/// <summary>The tower read over tokens, where every valued call is captured and no record strays.</summary>
		Tokens,

		/// <summary>The tower whose leaf is read under a mark and hands its factory the marks standing over it.</summary>
		Marks,

		/// <summary>The tower as the statement of a repetition that recovers.</summary>
		Recovery,

		/// <summary>The tower under a mark at every level, every level's factory handed the marks standing over it.</summary>
		NestedMarks,
	}

	/// <summary>
	/// The guard refuses a short value whose length is a multiple of eleven. The alternative after it reads the same text
	/// with a rule of its own, so that the records the walk built and indexed for the guard are given back and others are
	/// written where they stood; that rule has no second way to read a level, since an alternative that called the guarded
	/// rule again at the same place would be read again on every level a refused input gives back, a doubling a level,
	/// which is a cost of its own and not the walk's.
	/// </summary>
	const string Host = """
		static bool Fine(string v) { return v.Length > 40 || v.Length % 11 != 0; }
		""";

	static string Grammar(Shape shape)
	{
		var padding = string.Concat(Enumerable.Range(0, 17).Select(static i => $"\n\t| \"x{i}\" & p: P{i} => @(p)")) +
			string.Concat(Enumerable.Range(0, 17).Select(static i => $"\nP{i} : @string = 'y' => @(\"y{i}\")"));

		return shape switch
		{
			Shape.Tower => """
				Start : @string = v: V & eof => @(v)
				V     : @string = '(' & v: V & when @(Fine(v)) & ')' => @("(" + v + ")") | '(' & w: W & ')' => @("[" + w + "]") | 'a' => @("a")
				W     : @string = '(' & w: W & ')' => @("<" + w + ">") | 'a' => @("a")
				parse Start
				""",
			Shape.Sibling => """
				Start : @string = v: V & eof => @(v)
				V     : @string = '(' & k: K & v: V & when @(Fine(v)) & ')' => @("(" + k + v + ")") | '(' & k: K & w: W & ')' => @("[" + k + w + "]") | 'a' => @("a")
				W     : @string = '(' & k: K & w: W & ')' => @("<" + k + w + ">") | 'a' => @("a")
				K     : @string = 'k' => @("k")
				parse Start
				""",
			Shape.Padded => """
				Start : @string = v: V & eof => @(v)
				K     : @string = 'k' => @("k")
				W     : @string = '(' & k: K & w: W & ')' => @("<" + k + w + ">") | 'a' => @("a")
				V     : @string = '(' & k: K & v: V & when @(Fine(v)) & ')' => @("(" + k + v + ")") | '(' & k: K & w: W & ')' => @("[" + k + w + "]") | 'a' => @("a")
				""" + padding + "\nparse Start",
			Shape.List => """
				Start : @string = v: L & eof => @(v)
				L     : @string = h: Item & ',' & t: L & when @(Fine(t)) => @(h + "," + t) | h: Item & ',' & t: M => @(h + ";" + t) | h: Item => @(h)
				M     : @string = h: Item & ',' & t: M => @(h + ":" + t) | h: Item => @(h)
				Item  : @string = 'a' => @("a")
				parse Start
				""",
			Shape.Tokens => """
				trivia = { ' '* }
				namespace Lexical
				{
					trivia = none
					Name = ['a'..'z']+
				}
				Start : @string = v: V & eof => @(v)
				V     : @string = '(' & v: V & when @(Fine(v)) & ')' => @("(" + v + ")") | '(' & w: W & ')' => @("[" + w + "]") | n: Lexical.Name => @(n)
				W     : @string = '(' & w: W & ')' => @("<" + w + ">") | n: Lexical.Name => @(n)
				parse Start
				""",
			Shape.Marks => """
				state : @int
				Start : @string = v: V & eof => @(v)
				V     : @string = '(' & v: V & when @(Fine(v)) & ')' => @("(" + v + ")") | '(' & w: W & ')' => @("[" + w + "]") | w: Word => @(w)
				W     : @string = '(' & w: W & ')' => @("<" + w + ">") | w: Word => @(w)
				Word  : @string = t: ['a'..'z']+ with state @(1) => @(t + string.Join(",", parserState.ToArray()))
				parse Start
				""",
			Shape.Recovery => """
				Start : @string = items: Stmt* recover ';' => @("!") & eof => @(string.Join("|", items))
				Stmt  : @string = v: V & ';' => @(v)
				V     : @string = '(' & v: V & when @(Fine(v)) & ')' => @("(" + v + ")") | '(' & w: W & ')' => @("[" + w + "]") | 'a' => @("a")
				W     : @string = '(' & w: W & ')' => @("<" + w + ">") | 'a' => @("a")
				parse Start
				""",
			Shape.NestedMarks => """
				state : @int
				Start : @string = v: V & eof => @(v)
				V     : @string = '(' & v: V with state @(1) & when @(Fine(v)) & ')' => @("(" + v + parserState.Length + ")") | '(' & w: W with state @(2) & ')' => @("[" + w + string.Join(",", parserState.ToArray()) + "]") | 'a' => @("a" + string.Join(",", parserState.ToArray()))
				W     : @string = '(' & w: W & ')' => @("<" + w + ">") | 'a' => @("a" + string.Join(",", parserState.ToArray()))
				parse Start
				""",
			_ => throw new ArgumentOutOfRangeException(nameof(shape)),
		};
	}

	static string Nest(Shape shape, int depth)
	{
		return shape switch
		{
			Shape.Sibling or Shape.Padded => string.Concat(Enumerable.Repeat("(k", depth)) + "a" + new string(')', depth),
			Shape.List                    => string.Concat(Enumerable.Repeat("a,", depth)) + "a",
			Shape.Recovery                => new string('(', depth) + "a" + new string(')', depth) + ";",
			_                             => new string('(', depth) + "a" + new string(')', depth),
		};
	}

	/// <summary>
	/// Twice the depth, at most a little over twice the records the walks list and reach, and the marks they put on the stack a
	/// factory is shown: linear. The walk that listed the log from the guard's mark listed four times as many at every doubling.
	/// </summary>
	[Theory]
	[InlineData(Shape.Tower)]
	[InlineData(Shape.Sibling)]
	[InlineData(Shape.Padded)]
	[InlineData(Shape.List)]
	[InlineData(Shape.Tokens)]
	[InlineData(Shape.Marks)]
	[InlineData(Shape.Recovery)]
	[InlineData(Shape.NestedMarks)]
	public void A_guarded_nest_on_the_deferred_carrier_lists_each_record_a_bounded_number_of_times(Shape shape)
	{
		var assembly = Compiled(shape, CarrierKind.Deferred, counts: true);
		var listed   = new[] { 200, 400, 800, 1600 }.Select(depth => Listed(assembly, Nest(shape, depth))).ToArray();

		Assert.True(
			listed[0] > 0 && listed[3] <= 2.2 * listed[2] && listed[2] <= 2.2 * listed[1] && listed[1] <= 2.2 * listed[0],
			$"{string.Join(", ", listed)} records listed and reached by the walks at 200, 400, 800 and 1,600 levels.");

		Assert.True(listed[3] <= 20 * 1600, $"{listed[3]} records listed and reached by the walks at 1,600 levels.");
	}

	/// <summary>
	/// The deferred carrier reads what the default carrier reads, value and message alike, on nests whose guards refuse at
	/// some levels and on the same nests cut short or closed once too often; the generated code checks, as it walks, that the
	/// index of the log stands for what the log holds after every give-back.
	/// </summary>
	[Theory]
	[InlineData(Shape.Tower)]
	[InlineData(Shape.Sibling)]
	[InlineData(Shape.Padded)]
	[InlineData(Shape.List)]
	[InlineData(Shape.Tokens)]
	[InlineData(Shape.Marks)]
	[InlineData(Shape.Recovery)]
	[InlineData(Shape.NestedMarks)]
	public void A_guarded_nest_on_the_deferred_carrier_reads_what_the_default_carrier_reads(Shape shape)
	{
		var deferred = Compiled(shape, CarrierKind.Deferred, counts: false);
		var auto     = Compiled(shape, CarrierKind.Auto,     counts: false);

		foreach (var depth in new[] { 0, 1, 2, 3, 4, 5, 6, 9, 10, 11, 24, 25, 60 })
		{
			var nest = Nest(shape, depth);

			foreach (var input in new[] { nest, nest + ")", nest.Length > 1 ? nest[..^1] : "(", "x" + nest })
			{
				var expected = EmittedCode.Match(auto,     "Grammar", "TryParseStart", input);
				var actual   = EmittedCode.Match(deferred, "Grammar", "TryParseStart", input);

				Assert.Equal(expected, actual);
			}
		}
	}

	/// <summary>
	/// A mark in a rule written after the one the parse begins at. The walk at the end of a parse is
	/// named where that rule's reader is written, before the mark's site is counted, so the name must
	/// not depend on whether marks stand over the walk: the method it names is there either way.
	/// </summary>
	[Fact]
	public void A_guarded_nest_with_a_mark_in_a_later_rule_reads_what_the_default_carrier_reads()
	{
		const string Marked =
			"state : @int\n" +
			"Start : @string\n" +
			"\t= '(' & v: Start & when @(Fine(v)) & ')' => @(\"(\" + v + \")\")\n" +
			"\t| '(' & w: Word & ')' => @(\"[\" + w + \"]\")\n" +
			"\t| w: Word => @(w)\n" +
			"Word : @string = text: Letters with state @(1) => @(text + \":\" + string.Join(\",\", parserState.ToArray()))\n" +
			"Letters : @string = text: ['a'..'z']+ => @(text)\n" +
			"parse Start\n";

		Assembly Of(CarrierKind carrier)
		{
			var result = GramCompiler.Compile(Marked, new GramCompilerOptions
			{
				ClassName     = "Grammar",
				CSharpScanner = RoslynCSharpScanner.Instance,
				Carrier       = carrier,
			});

			EmittedCode.Quiet(result.Diagnostics);

			return EmittedCode.Compile(result.Sources[0].Text, declarationMembers: Host, symbols: ["DOTGRAM_CHECKS"]);
		}

		var deferred = Of(CarrierKind.Deferred);
		var auto     = Of(CarrierKind.Auto);

		foreach (var depth in new[] { 0, 1, 2, 9, 10, 11, 40 })
		{
			var nest = new string('(', depth) + "ab" + new string(')', depth);

			foreach (var input in new[] { nest, nest + ")", nest[..^1], "x" + nest })
			{
				var expected = EmittedCode.Match(auto,     "Grammar", "TryParseStart", input);
				var actual   = EmittedCode.Match(deferred, "Grammar", "TryParseStart", input);

				Assert.Equal(expected, actual);
			}
		}
	}

	static long Listed(Assembly assembly, string input)
	{
		var counters = assembly.GetTypes()
			.SelectMany(static type => type.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
			.Where(static field => field.Name is "CountListed" or "CountMarkSteps")
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		Assert.True(match.IsSuccess, match.Error);

		return counters.Sum(static counter => (long)counter.GetValue(null)!);
	}

	static Assembly Compiled(Shape shape, CarrierKind carrier, bool counts)
	{
		var result = GramCompiler.Compile(Grammar(shape), new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Carrier       = carrier,
			Lexical       = shape == Shape.Tokens,
			CountRules    = counts,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(
			result.Sources[0].Text,
			declarationMembers: Host,
			symbols: counts ? ["DOTGRAM_COUNTS", "DOTGRAM_CHECKS"] : ["DOTGRAM_CHECKS"]);
	}
}
