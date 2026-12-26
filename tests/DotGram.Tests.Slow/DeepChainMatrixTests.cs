using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every way one rule can refer to the next, as a chain thousands long, declared both ways round,
/// with and without a seam, read over characters and cut in two, and published plainly, under a
/// repetition and behind a look: each compiled on a stack of half a megabyte.
/// </summary>
/// <remarks>
/// <para>
/// A chain of rules is walked by many passes, and a pass that follows a reference by recursion
/// takes a frame per rule of it. The passes were found one by one, by a shape someone thought to
/// try — and the shape that found the next one was always one nobody had: the rules declared
/// from the top down rather than from the bottom up, a reference through a type rather than a
/// call, the reader of a rebinding, a lookahead cut in two. So the shapes are generated here as a
/// cross product, and a pass that follows some kind of reference by recursion takes the process
/// down on one of them.
/// </para>
/// <para>
/// <b>Half a megabyte and four thousand levels</b> rather than a megabyte and ten thousand: the
/// question is whether a walk's depth grows with the chain, and a smaller stack asks it of a
/// shorter chain — any walk with a frame of more than about a hundred and thirty bytes a level
/// overflows here — in a fraction of the time. The walks that move to a fresh stack
/// (<c>DeepStack</c>) move as they would on any other.
/// </para>
/// <para>
/// <b>Alone, though no number is read:</b> a walk down a chain thousands of rules deep leaves that many
/// frames on the stack of every thread in one, and every collection, whichever thread's allocation asks
/// for it, stops the process and scans all of those stacks. Beside other classes the cases cost many
/// times what they cost by themselves (measured: five of these classes together took twice the wall time
/// of the same classes one after another, on no more work).
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
[Trait("Stack", "small")]
public sealed class DeepChainMatrixTests
{
	const int Depth = 4000;

	const int StackBytes = 512 * 1024;

	/// <summary>A way one rule refers to the one below: the bottom rule, a level, and what publishes the top.</summary>
	/// <remarks>
	/// <paramref name="Depth"/> where a kind costs time that grows faster than the chain — a chain of
	/// rebindings, each specializing what is below it, and the readers a rebinding has to check — so
	/// that it is asked on a shorter chain and a smaller stack, which asks the same question.
	/// </remarks>
	/// <param name="Head">The publication's head, <c>R = </c> or a typed one; <c>TOP</c> in it is the top of the chain.</param>
	/// <param name="Use">What the publication reads of the top of the chain, given its name; the wrappers go in front.</param>
	/// <param name="Chain">The letter the chain's rules are named with.</param>
	/// <param name="Extra">Rules the publication reads besides the chain.</param>
	/// <param name="Lexical">Whether the kind may be cut in two at all: a grammar that names <c>eos</c> may not (GRAM4049).</param>
	sealed record Kind(
		string Name, string Bottom, Func<int, string> Level, string Head, Func<string, string> Use, string Chain = "A",
		string Extra = "", bool Lexical = true, int Depth = DeepChainMatrixTests.Depth, int Stack = StackBytes);

	static readonly Kind[] Kinds =
	[
		new("call", "A0 = 'x'", static i => $"A{i} = 'x' & A{i - 1}", "R = ", static x => $"{x} & 'z'"),
		new("alias", "A0 = 'x'", static i => $"A{i} = A{i - 1}", "R = ", static x => $"{x} & 'z'"),
		new("forwarder", "A0 : @int = 'b' => @(1)", static i => $"A{i} : @int = v:A{i - 1} => @(v)",
			"R : @int = ", static x => $"v:{x} => @(v)"),
		new("transparent", "A0 : @int = 'b' => @(1)", static i => $"A{i} : A{i - 1} = v:A{i - 1} => @(v)",
			"R : @int = ", static x => $"v:{x} => @(v)"),
		new("with", "B = 'b'\nC = 'c'\nA0 = B", static i => $"A{i} = A{i - 1} with (B = C)", "R = ", static x => $"{x} & 'z'",
			Depth: 1500, Stack: 256 * 1024),
		new("reader", "B : @int = 'b' => @(1)\nD : @string = 'd' => @(\"d\")\nA0 : B = when @(true) & B",
			static i => $"A{i} : A{i - 1} = when @(true) & A{i - 1}", "R : TOP = ", static x => $"v:{x} => @(v)",
			Depth: 1500, Stack: 256 * 1024),
		new("guard", "A0 = when @(true)", static i => $"A{i} = when @(true) & A{i - 1}", "R = ", static x => $"{x} & 'z'"),
		new("guard after", "A0 = \"a\" | \"ab\"", static i => $"A{i} = A{i - 1} & when @(true)",
			"R : @string[] = ", static x => $"{x} & 'b' & Row*", Extra: "Row : @string = 'r' => @(\"r\")\n"),
		new("lookahead", "A0 = 'x'", static i => $"A{i} = (?!'q' & A{i - 1}) & 'x'", "R = ", static x => $"{x} & 'z'"),
		new("condition", "L0 = 'x'", static i => $"L{i} = L{i - 1}", "R = ", static x => $"when {x} is 'x' & 'z'", Chain: "L"),
		new("values", "A0 : @int = 'x' => @(0)", static i => $"A{i} : @int = 'x' & v:A{i - 1} => @(v + 1)",
			"R : @int = ", static x => $"v:{x} => @(v)"),
		new("negative look over values",
			"Word : @string = 'a' => @(\"a\")\nA0 : @string[] = (?!('a' & 'b') & Word)* & when @(true)",
			static i => $"A{i} : A{i - 1} = A{i - 1} & when @(true)", "R : @string[] = ", static x => $"v:{x} & 'a' & 'b' => @(v)"),
		new("segment", "A0 = 'x'", static i => $"A{i} = 'x' & A{i - 1}", "R : @int = ", static x => $"{x} & eos => @(1)",
			Lexical: false),
	];

	/// <summary>How the top of the chain is published: as written, under a repetition, behind a negative look.</summary>
	static readonly string[] Tops = ["plain", "repeated", "looked"];

	/// <summary>
	/// Every case: a kind, the order the rules are declared in, a seam or none, characters or cut in two, a top. At push
	/// depth the cases that hold every pair of those five (<see cref="TestDepth"/>): every kind still in both orders, with
	/// and without a seam, over characters and cut in two, under every top, on the same small stack.
	/// </summary>
	static readonly Lazy<HashSet<(string Kind, bool Descending, bool Trivia, bool Lexical, string Top)>> Cases = new(static () =>
	{
		(string Kind, bool Descending, bool Trivia, bool Lexical, string Top)[] all =
		[
			.. from kind in Kinds
			   from down in new[] { false, true }
			   from trivia in new[] { false, true }
			   from lexical in kind.Lexical ? new[] { false, true } : new[] { false }
			   from top in Tops
			   select (kind.Name, down, trivia, lexical, top),
		];

		return [.. TestDepth.Cells(nameof(DeepChainMatrixTests), all, static one => [one.Kind, one.Descending, one.Trivia, one.Lexical, one.Top])];
	});

	/// <summary>The kinds and orders that have a case to read.</summary>
	public static TheoryData<string, bool> Groups()
	{
		var data = new TheoryData<string, bool>();

		foreach (var (kind, descending) in Cases.Value.Select(static one => (one.Kind, one.Descending)).Distinct().Order())
			data.Add(kind, descending);

		return data;
	}

	/// <summary>One kind and one order, every other dimension of it at once.</summary>
	[Theory]
	[MemberData(nameof(Groups))]
	public void Every_shape_of_a_chain_compiles_on_a_small_stack(string kind, bool descending)
	{
		var cases = Cases.Value
			.Where(one => one.Kind == kind && one.Descending == descending)
			.Select(static one => (one.Trivia, one.Lexical, one.Top));

		var failures = new System.Collections.Concurrent.ConcurrentBag<string>();

		Parallel.ForEach(cases, new ParallelOptions { MaxDegreeOfParallelism = 4 }, one =>
		{
			var shape = Kinds.Single(k => k.Name == kind);

			if (one.Lexical && !shape.Lexical)
				return;

			var grammar = Grammar(shape, descending, one.Trivia, one.Top, shape.Depth);
			var name    = $"{shape.Chain}{shape.Depth}";

			// Each wrapper is in the text it names, so that no two cases are one grammar.
			if (!grammar.Contains(Head(shape, name) + Wrapper(one.Top, name) + shape.Use(name), StringComparison.Ordinal))
				failures.Add($"{kind}, {one.Top}: the publication was not built as named");
			var errors  = OnSmallStack(shape.Stack, () => GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				CSharpScanner = RoslynCSharpScanner.Instance,
				Lexical       = one.Lexical,
			}))
				.Diagnostics.Where(static d => d.Severity == GramSeverity.Error).Select(static d => d.ToString()).ToArray();

			if (errors.Length > 0)
				failures.Add($"{kind}, {(descending ? "descending" : "ascending")}, trivia {one.Trivia}, lexical {one.Lexical}, {one.Top}: {errors[0]}");
		});

		Assert.True(failures.IsEmpty, string.Join("\n", failures.Order(StringComparer.Ordinal)));
	}

	/// <summary>The grammar of one case, <paramref name="depth"/> rules long.</summary>
	static string Grammar(Kind kind, bool descending, bool trivia, string top, int depth)
	{
		var text   = new StringBuilder();
		var levels = Enumerable.Range(1, depth).Select(kind.Level).ToList();

		if (trivia)
			text.Append("trivia = { ' '* }\n");

		// From the top down, the bottom last: the order a reader of the grammar meets the rules
		// in is the order several passes resolve them in.
		if (descending)
		{
			levels.Reverse();
			levels.ForEach(level => text.Append(level).Append('\n'));
			text.Append(kind.Bottom).Append('\n');
		}
		else
		{
			text.Append(kind.Bottom).Append('\n');
			levels.ForEach(level => text.Append(level).Append('\n'));
		}

		var name = $"{kind.Chain}{depth}";

		text.Append(kind.Extra).Append(Head(kind, name)).Append(Wrapper(top, name)).Append(kind.Use(name)).Append('\n');

		return text.Append(kind.Name == "reader" ? "parse R with (B = D)\n" : "parse R\n").ToString();
	}

	static string Head(Kind kind, string name)
	{
		return kind.Head.Replace("TOP", name, StringComparison.Ordinal);
	}

	/// <summary>What stands in front of what the publication reads: nothing, a repetition of the top, or a look at it.</summary>
	static string Wrapper(string top, string name)
	{
		return top switch
		{
			"repeated" => $"({name} & 'q')* & ",
			"looked"   => $"(?!{name} & 'q') & ",
			_          => "",
		};
	}

	static T OnSmallStack<T>(int stack, Func<T> work)
	{
		var result = default(T);
		var thrown = default(Exception);

		var thread = new Thread(
			() =>
			{
				try
				{
					result = work();
				}
				catch (Exception caught)
				{
					thrown = caught;
				}
			},
			stack);

		thread.Start();
		thread.Join();

		if (thrown is not null)
			throw new InvalidOperationException("The work threw on the small stack.", thrown);

		return result!;
	}
}
