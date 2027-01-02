using System;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What every rule does with line blocks (<see cref="LineReach"/>), and the limits of this version on them
/// (<c>docs/internal/design/line-blocks.md</c> §5, §7): each refusal with its test, and what stays allowed.
/// </summary>
public sealed class LineBlockLimitsTests
{
	const string Rules = "X = 'x'\nA = 'a'\nB = 'b'\nP = 'p'\n";

	[Fact]
	public void A_rule_reaches_what_it_calls()
	{
		var graph = Graph(
			"Doc = Lines & eol?\nLines = Line & (blockline & Line)*\nLine = A+\nQuote = use '>' as prefix & Lines\n" +
			"Top = Quote | Doc\nEnd = A & blockline\n" + Rules + "parse Top\nparse End");
		var facts = LineReach.Of(graph);

		Assert.True(facts.ReachesStep(Rule(graph, "Lines")));
		Assert.True(facts.ReachesStep(Rule(graph, "Doc")));
		Assert.False(facts.ReachesBlock(Rule(graph, "Doc")));
		Assert.True(facts.ReachesBlock(Rule(graph, "Quote")));
		Assert.True(facts.ReachesBlock(Rule(graph, "Top")));
		Assert.True(facts.Reaches(Rule(graph, "Top")));
		Assert.False(facts.Reaches(Rule(graph, "Line")));
		Assert.False(facts.Reaches(Rule(graph, "A")));

		Assert.True(facts.TakesLineStepsRepeatedly(Rule(graph, "Lines")));
		Assert.True(facts.TakesLineStepsRepeatedly(Rule(graph, "Quote")));
		Assert.False(facts.TakesLineStepsRepeatedly(Rule(graph, "End")));

		Assert.True(facts.EndsWithLineStep(Rule(graph, "End")));
		Assert.False(facts.EndsWithLineStep(Rule(graph, "Lines")));
		Assert.False(facts.EndsWithLineStep(Rule(graph, "Line")));
	}

	[Fact]
	public void A_grammar_without_line_blocks_has_no_facts()
	{
		var graph = Graph(Rules + "R = A & eol & B\nparse R");

		Assert.True(LineReach.Of(graph).None);
		Assert.DoesNotContain(graph.Rules, rule => LineReach.Reaches(graph, rule));
	}

	[Theory]
	[InlineData("R = use '>' as prefix & Items\nItems = (A & ';')* recover ';'\n")]
	[InlineData("R = use (A* recover ';') as indent & B\n")]
	[InlineData("R = use '>' as prefix in Deep\nDeep = Items\nItems = (A & ';')* recover ';'\n")]
	public void Recover_under_a_block_is_refused(string rule)
	{
		var told = Assert.Single(Normalized(rule + Rules + "parse R"), static one => one.Severity == GramSeverity.Error);

		Assert.Equal(GrammarNormalizer.RecoverUnderBlock, told.Id);
		Assert.Contains("'recover' cannot be read under a block binding", told.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void Recover_outside_the_block_is_read()
	{
		Assert.DoesNotContain(
			Normalized("R = (use '>' as prefix in A) & Items\nItems = (A & ';')* recover ';'\n" + Rules + "parse R"),
			static one => one.Severity == GramSeverity.Error);
	}

	[Theory]
	[InlineData("R = use q: '>' as prefix & A\n", "holds a capture")]
	[InlineData("R = use ('>' & when @(true)) as prefix & A\n", "holds a guard")]
	[InlineData("R = use @Mark as prefix & A\n", "calls a recognizer of the host")]
	[InlineData("R = use ($q: '>' & $q) as prefix & A\n", "holds a text binding or reads one")]
	[InlineData("R = use '\\n' as prefix & A\n", "reads a line break")]
	[InlineData("R = use (any) as prefix & A\n", "reads a line break")]
	[InlineData("R = use (('>' & ' ')+) as prefix & A\n", "repeats without bound something other than one class")]
	[InlineData("R = use M as prefix & A\nM = '>' & M?\n", "reaches itself")]
	[InlineData("R = use (blockline) as prefix & A\n", "reaches a line step")]
	[InlineData("R = use ('>' & ?=eol) as prefix & A\n", "looks at a line break")]
	[InlineData("R = use X as (q: P) & A\n", "holds a capture")]
	[InlineData("R = use X as (?=(' '* & eol & 'y') | indent) & A\n", "looks past the end of a line")]
	[InlineData("R = use X as (P & (use '>' as prefix in A)) & A\n", "holds a block binding")]
	public void A_prefix_holding_what_a_prefix_may_not_is_refused(string rule, string fault)
	{
		var text = rule + Rules + "parse R";
		var told = Assert.Single(Normalized(text), static one => one.Id == GrammarNormalizer.PrefixNotAllowed);

		Assert.Contains("This one " + fault, told.Message, StringComparison.Ordinal);
		Assert.StartsWith("use", text.Substring(told.Position, told.Length), StringComparison.Ordinal);
	}

	/// <summary>What a prefix may hold: a run of one class, a look within the line in a pattern; an opener read once may capture.</summary>
	[Theory]
	[InlineData("R = use '>'+ as prefix & A\n")]
	[InlineData("R = use (' '* & '>') as prefix & A\n")]
	[InlineData("R = use [^ '\\r' | '\\n']* as prefix & A\n")]
	[InlineData("R = use X as (?=(' '* & (eol | eof)) | indent) & A\n")]
	[InlineData("R = use m: X as indent & kids: A\n")]
	[InlineData("R = use (m: X & $q: P & $q) as (indent) & A\n")]
	public void A_prefix_of_what_a_prefix_may_hold_is_read(string rule)
	{
		Assert.DoesNotContain(Normalized(rule + Rules + "parse R"), static one => one.Severity == GramSeverity.Error);
	}

	[Theory]
	[InlineData("trivia = ' '* & blockline?\n")]
	[InlineData("trivia = Gap\nGap = (' ' | blockline)*\n")]
	public void A_line_step_in_trivia_is_refused(string trivia)
	{
		var told = Assert.Single(Normalized(trivia + "R = A & B\n" + Rules + "parse R"), static one => one.Severity == GramSeverity.Error);

		Assert.Equal(GrammarNormalizer.LineBlockInTrivia, told.Id);
	}

	[Theory]
	[InlineData("parse Quote", true, false, "Lexical")]
	[InlineData("parse Quote", false, true, "buffer")]
	[InlineData("find Quote", false, false, "'find'")]
	[InlineData("positional parse Quote", false, false, "'positional'")]
	[InlineData("parse Lines yield : @string", false, false, "'yield'")]
	public void A_form_that_does_not_read_line_blocks_is_refused(string publication, bool lexical, bool buffered, string named)
	{
		var compiled = Compile(
			(lexical ? "trivia = { ' '* }\n" : "") + "Quote = use '>' as prefix & Lines\nLines : @string[] = Line*\n" +
			"Line : @string = ['a'..'z']+ & blockline\n" + publication,
			lexical, buffered);
		var told = Assert.Single(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal(GrammarNormalizer.LineBlocksNotRead, told.Id);
		Assert.Contains(named, told.Message, StringComparison.Ordinal);
	}

	/// <summary>A publication of a rule that reaches no line block keeps every form, beside one that does.</summary>
	[Fact]
	public void A_form_of_a_rule_without_line_blocks_is_not_refused()
	{
		var compiled = Compile("Quote = use '>' as prefix & Word\nWord = ['a'..'z']+\nparse Quote\nfind Word", lexical: false, buffered: false);

		Assert.Equal(GrammarBinder.LineBlocksNotCompiled, Assert.Single(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error).Id);
	}

	/// <summary>No window is offered over a reading that reaches line blocks.</summary>
	[Fact]
	public void No_stream_is_offered_over_line_blocks()
	{
		const string lines = "Lines : @string[] = Line*\nLine : @string = ['a'..'z']+ & eol\nparse Lines\n";

		var plain   = Graph(lines);
		var blocked = Graph(lines.Replace("eol", "blockline", StringComparison.Ordinal));

		Assert.True(Retention.Streams(plain, Assert.Single(plain.Publications)));
		Assert.False(Retention.Streams(blocked, Assert.Single(blocked.Publications)));
	}

	/// <summary>
	/// A <c>when … is …</c> among the operands after a short binding is the alternative's, as it is without the binding.
	/// </summary>
	[Fact]
	public void A_condition_after_a_short_binding_decides_its_alternative()
	{
		var compiled = Compile(
			"Version = \"a\" | \"b\"\nR = use '>' as prefix & when Version is \"a\" & 'x' | 'y'\n" +
			"parse R with (Version = \"a\") as ParseA\nparse R with (Version = \"b\") as ParseB",
			lexical: false, buffered: false);

		Assert.Equal(GrammarBinder.LineBlocksNotCompiled, Assert.Single(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error).Id);
		Assert.DoesNotContain(compiled.Diagnostics, static one => one.Id == GrammarNormalizer.ConditionOutOfPlace);
	}

	/// <summary>
	/// A rule that comes back to itself past a recognizer and an opener that may both stand still, its call back inside a block: the
	/// cycle is not cut by the count of entries at one position, since each level reads under a frame of its own.
	/// </summary>
	[Fact]
	public void A_cycle_through_a_block_is_refused()
	{
		var told = Assert.Single(
			Compile("R = @Still & use ' '* as indent in R & 'b' | 'x'\nparse R", lexical: false, buffered: false).Diagnostics,
			static one => one.Id == Reentry.Reenters);

		Assert.Contains("stands inside a block binding", told.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A rule that reaches a line step, read at one position under two different block frames in one parse, with every
	/// memo armed: the two answers differ and both are right. The answers a parser keeps by position are not kept for
	/// such a rule (<see cref="LineReach"/>), which this holds once a parser is written for line blocks.
	/// </summary>
	[Fact(Skip = "Enabled with the reader of line blocks: no parser is written for them yet (GRAM3026).")]
	public void One_position_under_two_frames_keeps_two_answers()
	{
		// `Para` is tried at the start of a line inside the item ("- a⏎  b" continues it), given back when the item's
		// closer fails, and read again at the same position at the outer level, where the line has no indentation
		// prefix to read and the paragraph ends one line earlier.
		const string grammar =
			"Doc = Entry & (blockline & Entry)* & eol? & eof\n" +
			"Entry = Item & '!' | Para\n" +
			"Item = use ('-' & ' ') as indent & Para\n" +
			"Para = Line & (blockline & Line)*\n" +
			"Line = ['a'..'z' | ' ' | '-']+\n" +
			"parse Doc";

		Assert.Equal(GrammarBinder.LineBlocksNotCompiled, Assert.Single(Compile(grammar, false, false).Diagnostics).Id);
	}

	/// <summary>
	/// What the memo keeps by position — the failures and successes of the recursion's entries, the cells of a look, the
	/// units — is kept for no rule that reaches a line step or a block binding: the reasons a machine over kinds gives of
	/// every rule it could keep anything for, and the units the analysis finds under them. A rule beside them that reaches
	/// neither is kept as it would be anywhere. Asked of the machine's own reasons, not of the graph: the machine reads no
	/// block yet, so it is built and asked without being settled.
	/// </summary>
	[Fact]
	public void The_memo_keeps_nothing_by_position_for_a_rule_that_reaches_line_blocks()
	{
		var graph   = Graph(MemoGrammar);
		var framed  = new[] { "Doc", "Item", "Para" }.Select(name => Rule(graph, name)).ToList();
		var plain   = Rule(graph, "Plain");
		var machine = KeepingAll(graph);
		var reach   = machine.MemoReach(graph.Rules);

		Assert.All(framed, rule => Assert.Equal("line blocks", reach[rule]));
		Assert.All(framed, rule => Assert.Equal("line blocks", machine.UnitRuleWhy(rule)));
		Assert.Null(reach[plain]);
		Assert.Null(machine.UnitRuleWhy(plain));

		var units = Machine.MemoUnits.Analyse(graph, graph.Rules, new Machine.MemoUnits.Facts
		{
			Entry     = static rule => rule.Name is "Item" or "Plain",
			EntryWhy  = rule => reach[rule],
			InPlace   = static _ => false,
			RuleWhy   = machine.UnitRuleWhy,
			NodeWhy   = static (_, _) => null,
			CalledWhy = rule => reach[rule],
			ReadsFold = static (_, _) => false,
		});

		Assert.Contains(units, unit => framed.Contains(unit.Rule) && unit.Kind != Machine.UnitKind.Entry);
		Assert.All(units.Where(unit => framed.Contains(unit.Rule)), static unit => Assert.Equal((Machine.UnitKey.None, "line blocks"), (unit.Key, unit.Why)));
		Assert.Contains(units, unit => ReferenceEquals(unit.Rule, plain) && unit.Kind != Machine.UnitKind.Entry && unit.Key == Machine.UnitKey.Plain);
	}

	/// <summary>
	/// A rule whose only block stands in what its recovery skips to reaches line blocks too: the memo's reach says so of
	/// it, though no node of its body reads a frame.
	/// </summary>
	[Fact]
	public void The_memo_reach_takes_a_block_in_a_recovery_synchronization()
	{
		var graph = Graph("R = ('a' & ';')* recover (use '>' as prefix in ';')\nparse R");

		Assert.Equal("line blocks", KeepingAll(graph).MemoReach(graph.Rules)[Rule(graph, "R")]);
	}

	/// <summary>
	/// A machine over kinds that keeps every answer it can, built and not compiled: its rules are not read until it is
	/// settled, and it reads no block yet.
	/// </summary>
	static Machine KeepingAll(RecognitionGraph graph)
	{
		return new Machine(graph, new ResultTypes(graph, "Grammar", null), new MachineSettings
		{
			OverKinds            = true,
			MemoisesFailures     = true,
			MemoisesSuccesses    = true,
			MemoisesWhileLooking = true,
			UnitBudget           = 0,
			DeferCompilation     = true,
		});
	}

	/// <summary>
	/// The same, asked of a machine that reads kinds and keeps every answer it can: nothing of the rules that reach line
	/// blocks is remembered, and the rule beside them is.
	/// </summary>
	[Fact(Skip = "Enabled with the reader of line blocks: the machine compiles no block yet.")]
	public void A_machine_keeps_nothing_by_position_for_a_rule_that_reaches_line_blocks()
	{
		var graph   = Graph(MemoGrammar);
		var machine = KeepingAll(graph);

		machine.Settle(graph.Publications);

		var framed = new[] { "Doc", "Item", "Para" }.Select(name => Rule(graph, name)).ToList();

		Assert.Contains(Rule(graph, "Plain"), machine.Memoised);
		Assert.DoesNotContain(machine.Memoised, framed.Contains);
		Assert.DoesNotContain(machine.LookedRules, framed.Contains);
		Assert.All(machine.Units.Where(unit => framed.Contains(unit.Rule)), static unit => Assert.Equal(Machine.UnitKey.None, unit.Key));
	}

	/// <summary>A recursion through a block, and one beside it that reaches no line block.</summary>
	const string MemoGrammar =
		"Doc = Item & eof\n" +
		"Item = '(' & Item & ')' | use '>' as prefix in Para | 'x'\n" +
		"Para = Item & (blockline & Item)*\n" +
		"Plain = '[' & Plain & ']' | 'y'\n" +
		"parse Doc\n" +
		"parse Plain";

	static GramCompilation Compile(string grammar, bool lexical, bool buffered)
	{
		return GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			LineBlocks     = true,
			Lexical        = lexical,
			BufferedInput  = buffered,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});
	}

	static readonly CSharpLanguage Language = new(PermissiveSymbolResolver.Instance, RoslynCSharpScanner.Instance);

	static RecognitionGraph Graph(string text)
	{
		var parsed = GramCompiler.Read(Language, text, null, null, lineBlocks: true);

		Assert.Empty(parsed.Diagnostics);

		var model = GrammarBinder.BindIn(parsed.File, Language, text.Length, lineBlocks: true);

		Assert.Empty(model.Diagnostics);

		return GrammarNormalizer.NormalizeIn(model, Language);
	}

	static System.Collections.Generic.IReadOnlyList<GramDiagnostic> Normalized(string text)
	{
		return Graph(text).Diagnostics;
	}

	static RuleSymbol Rule(RecognitionGraph graph, string name)
	{
		return graph.Rules.First(rule => rule.Name == name);
	}
}
