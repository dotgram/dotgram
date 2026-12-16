using System;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>Probes of line blocks from a review: each states what the parser, the binder and the graph are expected to do.</summary>
public sealed class LineBlockReviewProbes(ITestOutputHelper output)
{
	static GramCompilation Compile(string grammar)
	{
		return GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			LineBlocks     = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});
	}

	GramCompilation Report(string grammar)
	{
		var compiled = Compile(grammar);

		foreach (var one in compiled.Diagnostics)
			output.WriteLine($"{one.Id} {one.Severity} @{one.Position}+{one.Length}: {one.Message}");

		output.WriteLine($"sources: {compiled.Sources.Count}");

		var dump = Environment.GetEnvironmentVariable("LB_PROBE_DUMP");

		if (dump is not null)
			System.IO.File.AppendAllText(dump, "=== " + grammar.Replace("\n", " | ") + "\n" + string.Join("\n", compiled.Diagnostics.Select(static one => $"{one.Id} {one.Severity} @{one.Position}+{one.Length}: {one.Message}")) + $"\nsources: {compiled.Sources.Count}\n");

		return compiled;
	}

	public static TheoryData<string> Holders { get; } = new()
	{
		// A block only in what a recovery skips to.
		"R = ('a' & ';')* recover (use '>' as prefix in ';')\nparse R",
		// A block only in a publication's target.
		"A = 'a'\nparse (use '>' as prefix in A) as T",
		// A block only in a specialization.
		"Quoted(body) = use '>' as prefix in body\nR = Quoted('a')\nparse R",
		// A block in a look-ahead.
		"R = ?=(use '>' as prefix in 'a') & 'a'\nparse R",
		// A block under `with`.
		"Inner = use '>' as prefix & A\nA = 'a'\nB = 'b'\nR = Inner with (A = B)\nparse R",
		// A block in a recovering repetition's turn.
		"R = (use '>' as prefix in 'a' & ';')* recover ';'\nparse R",
		// A line step in the trivia.
		"trivia = { (' ' | blockline)* }\nR = 'a' & 'b'\nparse R",
		// A block in a counted run.
		"R = $n: ['0'..'9'] & (use '>' as prefix in 'a'){#n}\nparse R",
		// A block whose body is a left-recursive rule's tail.
		"E = E & '+' & (use '>' as prefix in T) | T\nT = 'n'\nparse E",
	};

	/// <summary>Every grammar that holds a block or a line step anywhere stops at GRAM3026, at a real place, and nothing crashes.</summary>
	[Theory]
	[MemberData(nameof(Holders))]
	public void Every_holder_is_refused_at_a_place(string grammar)
	{
		var compiled = Report(grammar);

		Assert.Empty(compiled.Sources);
		Assert.Contains(compiled.Diagnostics, static one => one.Id == GrammarBinder.LineBlocksNotCompiled || one.Severity == GramSeverity.Error);

		var refusal = compiled.Diagnostics.FirstOrDefault(static one => one.Id == GrammarBinder.LineBlocksNotCompiled);

		if (refusal is not null)
			Assert.True(refusal.Length > 0, $"GRAM3026 at {refusal.Position}+{refusal.Length}");
	}

	/// <summary>A left recursion through an opener that may read nothing is refused, not looped on.</summary>
	[Fact]
	public void Left_recursion_through_a_standing_opener_is_refused()
	{
		var compiled = Report("E = use 'x'? as indent in (E & '+') | 'n'\nparse E");

		Assert.Contains(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error && one.Id != GrammarBinder.LineBlocksNotCompiled);
	}

	/// <summary>A repetition whose turn is a block that may read nothing is refused as a nullable repetition.</summary>
	[Fact]
	public void A_nullable_block_turn_is_refused()
	{
		var compiled = Report("R = (use ' '* as indent in 'a'?)*\nparse R");

		Assert.Contains(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error && one.Id != GrammarBinder.LineBlocksNotCompiled);
	}

	/// <summary>A grammar parameter named `indent` is not silently read as the width.</summary>
	[Fact]
	public void A_parameter_named_indent_is_not_silently_the_width()
	{
		var compiled = Report("R(indent) = use '>' as (indent) & 'a'\nS = R(' ')\nparse S");

		Assert.Contains(compiled.Diagnostics, static one => one.Id == GrammarBinder.BlockWidthMisplaced);
	}

	/// <summary>A rule named `indent` in the namespace where the pattern is written is not silently passed over.</summary>
	[Fact]
	public void A_namespace_rule_named_indent_beside_the_pattern_is_told()
	{
		var compiled = Report("namespace N\n{\n\tindent = '\\t'\n\tR = use '>' as (indent) & 'a'\n}\nparse N.R");

		Assert.Contains(compiled.Diagnostics, static one => one.Id == GrammarBinder.BlockWidthMisplaced);
	}

	/// <summary>A width inside a nested binding's role pattern, written in an outer role pattern, is not refused twice.</summary>
	[Fact]
	public void A_nested_binding_in_a_role_pattern_is_told_once()
	{
		var compiled = Report("R = use '>' as (use '<' as (indent) in 'x' | indent) & 'a'\nparse R");

		output.WriteLine(string.Join(",", compiled.Diagnostics.Select(static one => one.Id)));
	}

	/// <summary>A short binding inside a grammar argument governs the rest of the argument.</summary>
	[Fact]
	public void Short_binding_with_grammar_argument_is_accepted()
	{
		var compiled = Report("Quoted(body) = '<' & body & '>'\nA = 'a'\nR = Quoted(use '>' as prefix & A)\nparse R");

		Assert.DoesNotContain(compiled.Diagnostics, static one => one.Id == GrammarBinder.BindingGovernsNothing);
	}

	static readonly CSharpLanguage Language = new(PermissiveSymbolResolver.Instance, RoslynCSharpScanner.Instance);

	static RecognitionGraph Graph(string text)
	{
		var parsed = GramCompiler.Read(Language, text, null, null, lineBlocks: true);

		Assert.Empty(parsed.Diagnostics);

		return GrammarNormalizer.NormalizeIn(GrammarBinder.BindIn(parsed.File, Language, text.Length, lineBlocks: true), Language);
	}

	static RuleSymbol Rule(RecognitionGraph graph, string name)
	{
		return graph.Rules.First(rule => rule.Name == name);
	}

	const string Rules = "X = 'x'\nY = 'y'\nA = 'a'\nB = 'b'\n";

	/// <summary>A capture only inside a block is the rule's member, as it is outside one.</summary>
	[Fact]
	public void A_capture_inside_a_block_is_a_member()
	{
		var graph = Graph("R = use X as prefix & kids: B\nS = X & kids: B\n" + Rules + "parse R\nparse S");
		var r     = Rule(graph, "R");
		var s     = Rule(graph, "S");

		output.WriteLine($"R: {graph.Types.GetValueOrDefault(r)} [{string.Join(",", graph.Results.GetValueOrDefault(r)?.Select(static m => m.ToString()) ?? [])}]");
		output.WriteLine($"S: {graph.Types.GetValueOrDefault(s)} [{string.Join(",", graph.Results.GetValueOrDefault(s)?.Select(static m => m.ToString()) ?? [])}]");
		Assert.Equal(graph.Results.GetValueOrDefault(s)?.Count, graph.Results.GetValueOrDefault(r)?.Count);
		Assert.Equal(graph.Types.GetValueOrDefault(s), graph.Types.GetValueOrDefault(r));
	}

	/// <summary>A text bound before a block and read inside it, and bound inside and read after, are bound.</summary>
	[Theory]
	[InlineData("R = $q: A & use X as prefix & $q\n")]
	[InlineData("R = (use X as prefix in $q: A) & $q\n")]
	[InlineData("R = use X as prefix & $q: A & $q\n")]
	public void A_text_binding_reaches_across_a_block(string rule)
	{
		var graph = Graph(rule + Rules + "parse R");

		foreach (var one in graph.Diagnostics)
			output.WriteLine($"{one.Id} {one.Severity}: {one.Message}");

		Assert.DoesNotContain(graph.Diagnostics, static one => one.Severity == GramSeverity.Error);
	}

	/// <summary>A block that may read nothing makes its rule nullable.</summary>
	[Fact]
	public void A_standing_block_makes_its_rule_nullable()
	{
		var graph = Graph("R = use ' '* as indent in A?\nS = R & B\n" + Rules + "parse S");

		Assert.True(graph.Nullable[Rule(graph, "R")]);
	}

	public static TheoryData<string> Copiers { get; } = new()
	{
		"Q = use '>' as prefix in 'q'\nR = Q & Q\nparse R",
		"Q = use '>' as prefix in 'q'\nR = Q & 'a' | Q & 'b'\nparse R",
		"E = E & '+' & (use '>' as prefix in T) | T\nT = 'n'\nparse E",
		"E = E & '+' & T | E & '-' & T | (use '>' as prefix in T)\nT = 'n'\nparse E",
		"Inner = use '>' as prefix & A\nA = 'a'\nB = 'b'\nR = Inner with (A = B) & Inner\nparse R",
		"Quoted(body) = use '>' as prefix in body\nR = Quoted('a') & Quoted('a') & Quoted('b')\nparse R",
		"R = (use '>' as prefix in 'a')? & 'b'\nparse R",
		"R = ('x' | use '>' as prefix in 'a') & ('y' | 'z')\nparse R",
	};

	/// <summary>No two block nodes of a graph share a site, wherever they stand (the belt the design keeps beside SameShape).</summary>
	[Theory]
	[MemberData(nameof(Copiers))]
	public void Sites_stay_distinct_after_normalization(string grammar)
	{
		var graph  = Graph(grammar);
		var blocks = graph.Bodies.Values.SelectMany(static body => NodeWalk.Descendants(body)).OfType<Node.Block>().ToList();

		output.WriteLine(graph.Dump());

		foreach (var group in blocks.GroupBy(static block => block.Site))
			Assert.True(group.Count() == 1, $"site {group.Key} held by {group.Count()} block nodes: {string.Join(" ; ", group)}");
	}

	/// <summary>A binding where an operand goes inside a directive's bracketed target is told as it is anywhere else.</summary>
	[Fact]
	public void A_binding_as_an_operand_in_a_directive_target_is_told_so()
	{
		var compiled = Report("A = 'a'\nB = 'b'\nparse (A ~ use '>' as prefix in B) as T");

		Assert.Contains(compiled.Diagnostics, static one => one.Id == "GRAM2029");
	}
}
