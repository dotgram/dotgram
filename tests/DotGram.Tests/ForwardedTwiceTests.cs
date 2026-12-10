﻿using System;
using System.Globalization;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A source a forwarding rule reaches twice — written twice among its alternatives, or reached through two of the rules it
/// forwards to — is read once where nothing a reading runs is handed the grammar's context, and once for every way to it
/// where something is.
/// </summary>
/// <remarks>
/// <para>
/// An ordered choice reads the same source from the same place a second time only after the first reading failed, with
/// everything read after it. What a hook answers depends on its arguments and the text (docs/syntax.md §7.2), so the
/// second reading fails as the first did and says nothing the first has not said: the alternative is left out, and a
/// diamond of forwarding rules costs its rules and not its paths (<see cref="DiamondGrowthTests"/>).
/// </para>
/// <para>
/// The context is what that does not hold of (§7.7): a hook handed it may read and write it, and no reading given up
/// puts it back. A second reading of the source may then find what the first one wrote, or a source between the two, or
/// what was read after either, and read on where the first did not. So where any hook of the grammar is handed the
/// context, every way to a source is read, in the order the grammar wrote them: the forwarding rule is left a rule, read
/// as it is written, and a left recursion made direct through it has a step for every way back.
/// </para>
/// </remarks>
public sealed class ForwardedTwiceTests
{
	/// <summary>
	/// The context: a switch one hook turns on and another reads, and a question that is answered no the first time it
	/// is asked and yes ever after.
	/// </summary>
	const string Host = """
		public sealed class Ctx
		{
			public bool On;
			public bool Set() { On = true; return true; }
			public bool Probe() { var was = On; On = true; return was; }
		}
		""";

	/// <summary>
	/// The grammars, each read only if a source its forwarding rule reaches twice is read a second time, and the input
	/// that is read so.
	/// </summary>
	static readonly (string Name, string Rules, string Input, string Value)[] Shapes =
	[
		// Between the two readings of S, T turns on what S reads; what follows refuses T's own answer.
		(
			"a source between the two writes what it reads",
			"""
			S : @string = 'x' & when @(context.On) => @("ok")
			T : @string = 'x' & when @(context.Set()) => @("retry")
			F : @string = s: S => @(s) | t: T => @(t) | s: S => @(s)
			Start : @string = f: F & when @(f == "ok") & eof => @(f)
			""",
			"x", "ok"),

		// The first reading of S writes what the second reads.
		(
			"it writes what it reads",
			"""
			S : @string = 'x' & when @(context.Probe()) => @("ok")
			F : @string = s: S => @(s) | t: S => @(t)
			Start : @string = f: F & eof => @(f)
			""",
			"x", "ok"),

		// S reads nothing but the text; what is read after the forwarding rule writes and reads.
		(
			"what follows it reads the context",
			"""
			S : @string = 'x' => @("ok")
			F : @string = s: S => @(s) | t: S => @(t)
			Start : @string = f: F & when @(context.Probe()) & eof => @(f)
			""",
			"x", "ok"),

		// Written once in each of two rules the forwarding rule forwards to.
		(
			"through two rules",
			"""
			S : @string = 'x' & when @(context.Probe()) => @("ok")
			A : @string = s: S => @(s)
			B : @string = s: S => @(s)
			F : @string = a: A => @(a) | b: B => @(b)
			Start : @string = f: F & eof => @(f)
			""",
			"x", "ok"),

		// A left recursion through the forwarding rule, made direct: the step is read once for each way back.
		(
			"a recursion through it",
			"""
			N : @string = 'n' & when @(context.Probe()) => @("+n")
			Q : @string = 'q' => @("q")
			P : @string = e: E => @(e) | q: Q => @(q) | f: E => @(f)
			E : @string = l: P & '+' & n: N => @(l + n) | 'n' => @("n")
			Start : @string = e: E & eof => @(e)
			""",
			"n+n", "n+n"),

		// The same where the rules build nothing.
		(
			"a recursion through it, nothing built",
			"""
			N = 'n' & when @(context.Probe())
			Q = 'q'
			P = E | Q | E
			E = P & '+' & N | 'n'
			Start = E & eof
			""",
			"n+n", "n+n"),
	];

	public static TheoryData<string, bool, CarrierKind> Readings()
	{
		var readings = new TheoryData<string, bool, CarrierKind>();

		foreach (var shape in Shapes)
			foreach (var direct in new[] { false, true })
				foreach (var carrier in new[] { CarrierKind.Deferred, CarrierKind.Immediate })
					readings.Add(shape.Name, direct, carrier);

		return readings;
	}

	/// <summary>
	/// Where a hook is handed the context, a source reached twice is read twice: each grammar reads its input, which it
	/// reads only on the second reading of the source, in the engine and by methods, on either carrier.
	/// </summary>
	[Theory]
	[MemberData(nameof(Readings))]
	public void A_source_reached_twice_is_read_twice_where_a_hook_is_handed_the_context(string name, bool direct, CarrierKind carrier)
	{
		var shape = Shapes.Single(one => one.Name == name);
		var match = Read(Compiled("context : @Ctx\n" + shape.Rules + "\nparse Start\n", direct, carrier), shape.Input);

		Assert.True(match.IsSuccess, $"{name}, {(direct ? "methods" : "engine")}, {carrier}: {match.Error}");
		Assert.Equal(shape.Value, match.Value);
	}

	/// <summary>A source that reads nothing but the text, and a rule that forwards to it twice.</summary>
	const string Twice = """
		S : @string = 'x' => @("ok")
		F : @string = s: S => @(s) | t: S => @(t)
		Start : @string = f: F & eof => @(f)
		parse Start
		""";

	/// <summary>
	/// The second way to a source is left out exactly where no hook is handed the context: none is declared, or the one
	/// declared is named by nothing, or what is named <c>context</c> is a capture of the author's where none is declared.
	/// There the rule is written into its caller as the one source. A hook that is handed the context keeps both ways,
	/// wherever in the grammar it stands, on the way to the source or not — a guard, a construction, a selector, a
	/// recognizer of the host that takes it, and one a recovery finds its place by: the rule is left a rule, which its
	/// caller calls, and reads its source twice as it is written.
	/// </summary>
	[Theory]
	[InlineData("", false, false)]
	[InlineData("context : @Ctx\n", false, false)]
	[InlineData("Elsewhere : @string = context: 'e' => @(context)\nparse Elsewhere\n", false, false)]
	[InlineData("context : @Ctx\nElsewhere = 'e' & when @(context.On)\nparse Elsewhere\n", false, true)]
	[InlineData("context : @Ctx\nElsewhere : @bool = 'e' => @(context.On)\nparse Elsewhere\n", false, true)]
	[InlineData("context : @Ctx\nElsewhere = switch @(context.On ? 1 : 0) { case 1: 'e' default: 'f' }\nparse Elsewhere\n", false, true)]
	[InlineData("context : @Ctx\nElsewhere = 'e' & @Probed\nparse Elsewhere\n", true, true)]
	[InlineData("context : @Ctx\nElsewhere = 'e'* recover @Probed & eof\nparse Elsewhere\n", true, true)]
	[InlineData("Elsewhere = 'e' & @Probed\nparse Elsewhere\n", false, false)]
	public void The_second_way_to_a_source_is_left_out_only_where_no_hook_is_handed_the_context(string before, bool taken, bool handed)
	{
		var graph = Graph(before + Twice, taken ? ReentryTests.ContextResolver.Instance : null);

		if (handed)
		{
			Assert.Equal(["F"], Called(graph, "Start", "F", "S"));
			Assert.Equal(["S", "S"], Called(graph, "F", "F", "S"));
		}
		else
		{
			Assert.Equal(["S"], Called(graph, "Start", "F", "S"));
		}
	}

	/// <summary>
	/// A diamond of forwarding rules comes to its base once where nothing is handed the context. Where a hook is, every
	/// way down is read, two to its depth of them — and none is written out: each rule of the diamond is left a rule that
	/// calls the one below twice, as it is written, so that what is generated grows with the rules and not with the ways.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void A_diamond_keeps_every_way_down_only_where_a_hook_is_handed_the_context(bool handed)
	{
		const int depth = 4;

		var guard = handed ? " & when @(context.On)" : "";
		var rules = string.Concat(Enumerable.Range(1, depth).Select(static level =>
			string.Create(CultureInfo.InvariantCulture, $"B{level} : @string = x: B{level - 1} => @(x) | y: B{level - 1} => @(y)\n")));
		var graph = Graph(
			$"context : @Ctx\nB0 : @string = 'a'{guard} => @(\"a\") | 'b' => @(\"b\")\n{rules}" +
			string.Create(CultureInfo.InvariantCulture, $"Start : @string = b: B{depth} & eof => @(b)\nparse Start\n"),
			null);

		string[] diamond = [.. Enumerable.Range(0, depth + 1).Select(static level => string.Create(CultureInfo.InvariantCulture, $"B{level}"))];

		if (!handed)
		{
			Assert.Equal(["B0"], Called(graph, "Start", diamond));

			return;
		}

		Assert.Equal([diamond[depth]], Called(graph, "Start", diamond));

		for (var level = depth; level > 0; level--)
			Assert.Equal([diamond[level - 1], diamond[level - 1]], Called(graph, diamond[level], diamond));
	}

	/// <summary>
	/// The question the forwarding rules are resolved by is asked while the grammar is normalized, of the nodes as they
	/// then stand; what the parser hands its context to is decided later, of the finished graph, by a test of the
	/// emitter's own (<c>Machine.NamesContext</c>). The first has to say yes wherever the second does, or a second way
	/// is left out under a hook that is handed the context. Held over every grammar of the repository that names a
	/// context, and over the shapes above: a forwarding rule added to each, which reaches its source twice, is left a
	/// rule wherever the emitter hands the context to anything.
	/// </summary>
	[Fact]
	public void The_second_way_is_kept_wherever_the_emitter_hands_the_context_over()
	{
		const string added = "\nZzS : @string = 'z' => @(\"z\")\nZzF : @string = s: ZzS => @(s) | t: ZzS => @(t)\nZzStart : @string = f: ZzF & eof => @(f)\nparse ZzStart\n";

		var grammars = ExponentialRepetitionTests.Grammars(SourceRoot.Directory)
			.Where(static grammar => grammar.Text.Contains("context", StringComparison.Ordinal) ||
				grammar.Included.Any(static one => one.Text.Contains("context", StringComparison.Ordinal)))
			.Concat(Shapes.Select(static shape => new ExponentialRepetitionTests.CorpusGrammar(shape.Name, "context : @Ctx\n" + shape.Rules + "\nparse Start\n", [], [false])))
			.ToList();
		var handed   = 0;

		foreach (var grammar in grammars)
			foreach (var lexical in grammar.Modes)
			{
				var graph = ExponentialRepetitionTests.Built(grammar with { Text = grammar.Text + added }, lexical, out _);

				// A grammar the added rules do not fit, a fixture that is refused on purpose among them.
				if (graph.Diagnostics.Any(static one => one.Severity == GramSeverity.Error) || graph.Rules.All(static rule => rule.Name != "ZzStart"))
					continue;

				var emitter = graph.Rules.Any(rule =>
					graph.Bodies.TryGetValue(rule, out var body) && NodeWalk.Reading(body, graph).Any(node => Machine.NamesContext(graph, node)));

				if (!emitter)
					continue;

				handed++;

				Assert.True(Called(graph, "ZzStart", "ZzF", "ZzS") is ["ZzF"], $"{grammar.Name}: the emitter hands the context over, and the second way to a source was left out.");
			}

		Assert.True(handed >= Shapes.Length, $"Only {handed} grammars hand their context to anything; the walk over the repository is broken.");
	}

	/// <summary>The rules of <paramref name="among"/> a rule's body calls, in the order it calls them.</summary>
	static string[] Called(RecognitionGraph graph, string rule, params string[] among)
	{
		var body = graph.Bodies[graph.Rules.Single(one => one.Name == rule)];

		return [.. NodeWalk.Descendants(body).OfType<Node.Call>().Select(static call => call.Rule.Name).Where(among.Contains)];
	}

	/// <summary>The graph a grammar normalizes to, with what the host answers about its recognizers.</summary>
	static RecognitionGraph Graph(string grammar, ISymbolResolver? resolver)
	{
		var parsed = GramCompiler.Read(grammar, RoslynCSharpScanner.Instance);

		Assert.DoesNotContain(parsed.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var graph = GrammarNormalizer.Normalize(GrammarBinder.Bind(parsed.File, resolver, grammar.Length), resolver, RoslynCSharpScanner.Instance);

		Assert.DoesNotContain(graph.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return graph;
	}

	static Assembly Compiled(string grammar, bool direct, CarrierKind carrier)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", Direct = direct, Carrier = carrier, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(Assert.Single(result.Sources).Text, declarationMembers: Host);
	}

	/// <summary>What a parse over a context of its own answers.</summary>
	static (bool IsSuccess, string? Value, string? Error) Read(Assembly parser, string input)
	{
		var context = Activator.CreateInstance(parser.GetType("Grammar+Ctx")!);
		var method  = parser.GetType("Grammar")!.GetMethods().Single(static one =>
			one.Name == "TryParseStart" && one.GetParameters() is [{ ParameterType: var text }, { ParameterType.Name: "Ctx" }] && text == typeof(string));
		var match   = method.Invoke(null, [input, context])!;

		object? Said(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return ((bool)Said("IsSuccess")!, Said("Value")?.ToString(), (string?)Said("Error"));
	}
}
