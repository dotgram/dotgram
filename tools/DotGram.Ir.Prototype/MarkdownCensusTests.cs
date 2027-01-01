using System;
using System.IO;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Ir;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// A probe, not a test of anything: the three Markdown grammars lowered into the tree, and what
/// the lowering leaves opaque in each, written out for a reader.
/// </summary>
public sealed class MarkdownCensusTests(ITestOutputHelper output)
{
	static string Markdown(string file)
	{
		return File.ReadAllText(Path.Combine(Graphs.Repository, "src", "DotGram.Markdown", file)).ReplaceLineEndings("\n");
	}

	/// <summary>A grammar with the HTML grammar spliced after it as <c>Html</c>, as the generator splices an include.</summary>
	internal static RecognitionGraph Spliced(string own, bool includesHtml)
	{
		var language = new CSharpLanguage(null, RoslynCSharpScanner.Instance);

		if (!includesHtml)
		{
			var alone = GramCompiler.Read(language, own, null, null);

			return GrammarNormalizer.NormalizeIn(GrammarBinder.BindIn(alone.File, language, own.Length), language);
		}

		var (text, joined) = GrammarSplice.Join(new GrammarSplice.Part(own, null, null), [new GrammarSplice.Part(Markdown("MarkdownHtml.gram"), "Html", null)]);
		var cuts           = GrammarSplice.Cuts(text, joined.Segments.Skip(1).Select(static one => (one.Start, one.Length)));
		var parsed         = GramCompiler.Read(language, text, own.Length, cuts);
		var model          = GrammarBinder.BindIn(parsed.File, language, text.Length);

		return GrammarNormalizer.NormalizeIn(model, language);
	}

	[Theory]
	[InlineData("MarkdownBlocks.gram", true)]
	[InlineData("MarkdownInlines.gram", true)]
	[InlineData("MarkdownHtml.gram", false)]
	public void Census(string file, bool includesHtml)
	{
		var graph   = Spliced(Markdown(file), includesHtml);
		var text    = new StringBuilder();

		text.Append("# ").Append(file).Append('\n');
		text.Append("diagnostics: ").Append(graph.Diagnostics.Count(static one => one.Severity == GramSeverity.Error)).Append(" errors\n");

		foreach (var (label, program) in new[]
		{
			("reached from publications", Lowered(graph, everyRule: false)),
			("every rule with a body", Lowered(graph, everyRule: true)),
			("reached, with the probe's readings of what the tree lacks", IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true, Supplied: true))),
		})
		{
			text.Append("\n## ").Append(label).Append('\n');
			text.Append("functions ").Append(program.Functions.Count).Append(", graph nodes ").Append(program.GraphNodes)
				.Append(", unsupported ").Append(program.UnsupportedNodes).Append(", plan asked ").Append(program.PlanAsked)
				.Append(", plan misses ").Append(program.PlanMisses).Append('\n');

			text.Append("\nunsupported kinds:\n");

			foreach (var (kind, count) in program.UnsupportedKinds.OrderBy(static one => one.Key, StringComparer.Ordinal))
				text.Append("  ").Append(count).Append('\t').Append(kind).Append('\n');

			text.Append("\nentries:\n");

			foreach (var (name, entry) in program.Entries.OrderBy(static one => one.Key, StringComparer.Ordinal))
				text.Append("  ").Append(name).Append('\t').Append(Whole(entry, []) ? "whole" : "not whole").Append('\n');

			text.Append("\nfunctions not complete (opaque statements in each):\n");

			foreach (var function in program.Functions.Where(static one => !one.Complete || Opaques(one.Body).Any()))
				text.Append("  ").Append(function.Name).Append(": ").Append(string.Join("; ", Opaques(function.Body).GroupBy(static one => one).Select(static group => group.Count() + "x " + group.Key))).Append('\n');

			text.Append("\nfragments:\n");

			foreach (var fragment in program.Fragments.OrderBy(static one => one.Id))
				text.Append("  ").Append(fragment.Name).Append('\t').Append(fragment.Rule).Append('\t').Append(fragment.NamesParser ? "names-parser\t" : "\t")
					.Append('(').Append(string.Join(",", fragment.Parameters)).Append(")\t").Append(fragment.Text.ReplaceLineEndings(" ")).Append('\n');
		}

		// How the generator reads each publication, with the carrier the grammar's class asks for.
		var emitted = new EmitContext { Diagnostics = new List<GramDiagnostic>() };

		DotGram.Grammar.Emit.CSharpEmitter.Emit(graph, new GramCompilerOptions { Carrier = file == "MarkdownInlines.gram" ? CarrierKind.Immediate : CarrierKind.Auto }, emitted);

		text.Append("\n## the generator's machines\n");

		// And with the immediate carrier asked, for the block grammar whose class asks none.
		var immediate = new EmitContext { Diagnostics = new List<GramDiagnostic>() };

		DotGram.Grammar.Emit.CSharpEmitter.Emit(graph, new GramCompilerOptions { Carrier = CarrierKind.Immediate }, immediate);

		foreach (var machine in immediate.Plan!.Machines)
			text.Append("  immediate asked: ").Append(machine.Strategy).Append('\t').Append(string.Join(",", machine.Publications.Select(static one => one.MethodName))).Append('\t').Append(machine.Reason ?? "").Append('\n');

		foreach (var machine in emitted.Plan!.Machines)
			text.Append("  ").Append(machine.Strategy).Append('\t').Append(string.Join(",", machine.Publications.Select(static one => one.MethodName)))
				.Append("\twrites ").Append(machine.Writes is null ? "none" : "yes").Append("\t").Append(machine.Reason ?? "").Append('\n');

		text.Append("\n## host recognizers, lifts and externals\n");

		foreach (var rule in graph.Rules.Where(rule => graph.Lifted.ContainsKey(rule) || graph.Externals.ContainsKey(rule)))
			text.Append("  ").Append(rule.Name).Append(graph.Lifted.ContainsKey(rule) ? "\tlifted" : "").Append(graph.Externals.ContainsKey(rule) ? "\texternal" : "").Append('\n');

		text.Append("\n## constructions and externals in the graph, by rule\n");

		foreach (var rule in graph.Rules.Where(graph.Bodies.ContainsKey))
		{
			foreach (var node in NodeWalk.Descendants(graph.Bodies[rule]))
			{
				if (node is Node.Construct construct)
					text.Append("  ").Append(rule.Name).Append("\tconstruct ").Append(construct.How.GetType().Name).Append('\t')
						.Append(construct.How is Construction.Expression expression ? expression.Text.ReplaceLineEndings(" ") + " @" + expression.At : construct.How.ToString())
						.Append("\tresults ").Append(graph.Results.TryGetValue(rule, out var members) ? members.Count : -1).Append('\n');
				else if (node is not (Node.Sequence or Node.Choice or Node.Call or Node.Element or Node.Literal or Node.Repeat or Node.Capture or Node.Lookahead or Node.Atomic or Node.Empty or Node.Bind or Node.Same or Node.Guard or Node.Reading or Node.Counted))
					text.Append("  ").Append(rule.Name).Append('\t').Append(node.GetType().Name).Append('\t').Append(node).Append('\n');
			}
		}

		output.WriteLine(text.ToString());

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } folder)
			File.WriteAllText(Path.Combine(folder, "census-" + Path.GetFileNameWithoutExtension(file) + ".txt"), text.ToString());
	}

	/// <summary>
	/// A sequence of a leading operand and a repeated one, as <c>ParagraphLines</c> is: what the tree builds
	/// without and with the probe's reading of a sequence of several operands.
	/// </summary>
	[Fact]
	public void ASequenceOfTwoOperandsKeepsTheFirst()
	{
		const string grammar = """
			L : @string[] = A & (',' & A)*
			A : @string   = t: { ['a'..'z']+ } => t
			parse L
			""";

		var graph = Graphs.Of(grammar);
		var plain = new IrEvaluator(IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true)), new RecordingHost()).Parse("ParseL", "a,b,c");
		var read  = new IrEvaluator(IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true, Supplied: true)), new RecordingHost()).Parse("ParseL", "a,b,c");

		var said = "as the prototype lowers it: " + Twin.Canon(plain.Value) + "; with the probe's reading: " + Twin.Canon(read.Value);

		output.WriteLine(said);

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } folder)
			File.WriteAllText(Path.Combine(folder, "sequence-of-two-operands.txt"), said + "\n");

		Assert.True(plain.Accepted && read.Accepted);
	}

	static IrProgram Lowered(RecognitionGraph graph, bool everyRule)
	{
		if (!everyRule)
			return IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true));

		return IrLowering.Lower(graph, null, everyRule: true, IrLowering.Planned(graph));
	}

	internal static IEnumerable<string> Opaques(IrStmt stmt)
	{
		if (stmt is IrStmt.Opaque opaque)
			yield return opaque.What;

		foreach (var child in stmt.Children)
			foreach (var inner in Opaques(child))
				yield return inner;
	}

	static bool Whole(IrFunction function, HashSet<IrFunction> seen)
	{
		return !seen.Add(function) || function.Complete && Within(function.Body, seen);

		static bool Within(IrStmt stmt, HashSet<IrFunction> seen)
		{
			return stmt switch
			{
				IrStmt.Opaque    => false,
				IrStmt.Call call => Whole(call.Target, seen),
				_                => stmt.Children.All(child => Within(child, seen)),
			};
		}
	}
}
