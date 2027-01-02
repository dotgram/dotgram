using System;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Block bindings and the block line step in the recognition graph (<c>docs/internal/design/line-blocks.md</c> §2, §4):
/// what lowering makes of them, what the analyses answer about them, that nothing is rewritten across a block, and
/// that a grammar with them passes every stage but the emitter, where it is refused for now.
/// </summary>
public sealed class LineBlockGraphTests
{
	const string Rules = "X = 'x'\nY = 'y'\nA = 'a'\nB = 'b'\nC = 'c'\nP = 'p'\n";

	public static TheoryData<string, string> Lowered { get; } = new()
	{
		// The short form: the rest of the sequence is the body.
		{
			"R = A & use X as prefix & B & C",
			"""
			R:
			  Sequence
			    Call A
			    Block Prefix #0
			      Call X
			      Sequence
			        Call B
			        Call C
			"""
		},

		// The long form: exactly the operand after `in`.
		{
			"R = use X as indent in B & C",
			"""
			R:
			  Sequence
			    Block Indent #0
			      Call X
			      Call B
			    Call C
			"""
		},

		// A pattern role, with the width.
		{
			"R = use X as (P | indent) & B",
			"""
			R:
			  Block General #0
			    Call X
			    Choice
			      Call P
			      BlockWidth
			    Call B
			"""
		},

		// Nesting: the second binding in the first's scope.
		{
			"R = use '>' as prefix & A & use '>' as prefix & B",
			"""
			R:
			  Block Prefix #1
			    Literal '>'
			    Sequence
			      Call A
			      Block Prefix #0
			        Literal '>'
			        Call B
			"""
		},

		// Siblings.
		{
			"R = use '>' as prefix in A & use '>' as prefix in B",
			"""
			R:
			  Sequence
			    Block Prefix #0
			      Literal '>'
			      Call A
			    Block Prefix #1
			      Literal '>'
			      Call B
			"""
		},

		// The grouped form.
		{
			"R = use '>' as prefix in (A & use '>' as prefix & B)",
			"""
			R:
			  Block Prefix #1
			    Literal '>'
			    Sequence
			      Call A
			      Block Prefix #0
			        Literal '>'
			        Call B
			"""
		},

		// The alternative form: the second binding governs only its alternative.
		{
			"R = use '>' as prefix & (A | use '>' as prefix & B)",
			"""
			R:
			  Block Prefix #1
			    Literal '>'
			    Choice
			      Call A
			      Block Prefix #0
			        Literal '>'
			        Call B
			"""
		},

		// A group ends the short form's scope.
		{
			"R = (use X as prefix & A) & C",
			"""
			R:
			  Sequence
			    Block Prefix #0
			      Call X
			      Call A
			    Call C
			"""
		},

		// Each turn of a repetition has its own.
		{
			"R = (use X as prefix & A)*",
			"""
			R:
			  Repeat 0..*
			    Block Prefix #0
			      Call X
			      Call A
			"""
		},

		// A construction stays outside the block.
		{
			"R : @string = use X as prefix & a: A => @(a)",
			"""
			R:
			  Construct => (a)
			    Block Prefix #0
			      Call X
			      Capture 'a'
			        Call A
			"""
		},

		// Captures in the opener and in the body.
		{
			"R = use m: X as indent & kids: B",
			"""
			R:
			  Block Indent #0
			    Capture 'm'
			      Call X
			    Capture 'kids'
			      Call B
			"""
		},
	};

	[Theory]
	[MemberData(nameof(Lowered))]
	public void A_binding_lowers_to_a_block(string rule, string expected)
	{
		var graph = Graph(rule + "\n" + Rules + "parse R");

		Assert.Equal(expected.ReplaceLineEndings("\n") + "\n", graph.Dump(Rule(graph, "R")).ReplaceLineEndings("\n"));
	}

	/// <summary>The seam between the opener and the body is an ordinary seam of the namespace's trivia.</summary>
	[Fact]
	public void The_seam_after_the_opener_is_woven()
	{
		var graph = Graph("namespace N\n{\n\ttrivia = ' '*\n\tR = use '>' as prefix & 'a' & 'b'\n}\nparse N.R");
		var block = Assert.Single(NodeWalk.Descendants(graph.Bodies[Rule(graph, "R")]).OfType<Node.Block>());

		Assert.Equal("use '>' as prefix in (trivia & 'a' & trivia & 'b')", block.ToString());
	}

	/// <summary>The recursive quote: one binding, read again at every level by the rule that reaches it.</summary>
	[Fact]
	public void A_recursive_quote_is_one_block()
	{
		var graph = Graph(
			"Quote = use QuoteMark as prefix & Blocks\nQuoteMark = '>'\nBlocks = Entry & (blockline & Entry)*\n" +
			"Entry = Quote | 'e'\nparse Blocks");

		Assert.Single(NodeWalk.Descendants(graph.Bodies[Rule(graph, "Quote")]).OfType<Node.Block>());
		Assert.IsType<Node.LineStep>(graph.Bodies[Rule(graph, "blockline")]);
	}

	/// <summary>A grammar argument is a group: the short form's scope ends with it.</summary>
	[Fact]
	public void A_grammar_argument_ends_the_scope()
	{
		var graph = Graph("Quoted(body) = body & C\nR = Quoted(use X as prefix & B)\n" + Rules + "parse R");
		var made  = graph.Rules.Single(static rule => rule.Name.StartsWith("Quoted", StringComparison.Ordinal));
		var block = Assert.Single(NodeWalk.Descendants(graph.Bodies[made]).OfType<Node.Block>());

		Assert.Equal("use X as prefix in (B)", block.ToString());
	}

	/// <summary>A bound stays outside the block, as a construction does.</summary>
	[Fact]
	public void A_bound_stays_outside_the_block()
	{
		var graph = Graph("E : @int = l: E & '+' & r: E => @(l + r) | use X as prefix & '1' => @(1)\n" + Rules + "parse E");

		Assert.Contains(NodeWalk.Descendants(graph.Bodies[Rule(graph, "E")]), static node => node is Node.Construct(Node.Block, _) or Node.Construct(Node.Sequence([Node.Block]), _));
	}

	[Theory]
	[InlineData("R = A & use X as prefix\n", "use X as prefix")]
	[InlineData("R = (use X as prefix) & B\n", "use X as prefix")]
	[InlineData("R = use X as prefix\n", "use X as prefix")]
	[InlineData("R = A | use X as prefix\n", "use X as prefix")]
	public void A_short_binding_that_governs_nothing_is_refused(string rule, string at)
	{
		var text = rule + Rules + "parse R";
		var told = Assert.Single(Bound(text).Diagnostics);

		Assert.Equal(GrammarBinder.BindingGovernsNothing, told.Id);
		Assert.Equal(at, text.Substring(told.Position, told.Length));
		Assert.Contains("use … in Body", told.Message, StringComparison.Ordinal);
	}

	/// <summary>The way to name the construct: a rule with a grammar parameter.</summary>
	[Fact]
	public void A_rule_with_a_grammar_parameter_names_the_construct()
	{
		var text = "Quoted(body) = use X as prefix in body\nR = Quoted(B)\n" + Rules + "parse R";

		Assert.Empty(Bound(text).Diagnostics);
		Assert.DoesNotContain(Graph(text).Diagnostics, static one => one.Severity == GramSeverity.Error);
	}

	[Theory]
	[InlineData("R = use X as (indent & P) & B\n")]
	[InlineData("R = use X as (indent | P) & B\n")]
	[InlineData("R = use X as (P | (indent & P)) & B\n")]
	[InlineData("R = use X as (P | Q(indent)) & B\nQ(a) = a\n")]
	public void A_misplaced_width_is_refused(string rule)
	{
		var text = rule + Rules + "parse R";
		var told = Assert.Single(Bound(text).Diagnostics);

		Assert.Equal(GrammarBinder.BlockWidthMisplaced, told.Id);
		Assert.Equal("indent", text.Substring(told.Position, told.Length));
		Assert.Contains("misplaced", told.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void A_top_level_rule_named_indent_hides_the_width()
	{
		var text = "R = use X as (P | indent) & B\nindent = ' '\n" + Rules + "parse R";
		var told = Assert.Single(Bound(text).Diagnostics);

		Assert.Equal(GrammarBinder.BlockWidthMisplaced, told.Id);
		Assert.Contains("Rename the rule", told.Message, StringComparison.Ordinal);
	}

	/// <summary>A rule named <c>indent</c> in a namespace is reached qualified, which is never the width.</summary>
	[Fact]
	public void A_namespace_rule_named_indent_is_reached_qualified()
	{
		var text = "namespace N\n{\n\tindent = ' '\n}\nR = use X as (P | N.indent) & B\nS = use X as (P | indent) & B\n" + Rules + "parse R\nparse S";

		Assert.Empty(Bound(text).Diagnostics);

		var graph = Graph(text);
		var named = Assert.Single(NodeWalk.Descendants(graph.Bodies[Rule(graph, "R")]).OfType<Node.Block>());
		var width = Assert.Single(NodeWalk.Descendants(graph.Bodies[Rule(graph, "S")]).OfType<Node.Block>());

		Assert.Contains(NodeWalk.Descendants(named.RolePattern!), static node => node is Node.Call { Rule.Name: "indent" });
		Assert.Contains(NodeWalk.Descendants(width.RolePattern!), static node => node is Node.BlockWidth);
	}

	/// <summary>A rule or a parameter named <c>indent</c> in view from the pattern could be meant as well as the width.</summary>
	[Theory]
	[InlineData("namespace N\n{\n\tindent = '\\t'\n\tR = use X as (P | indent) & B\n}\n", "parse N.R")]
	[InlineData("Q(indent) = use X as (P | indent) & B\nR = Q(' ')\n", "parse R")]
	public void A_rule_or_parameter_named_indent_in_view_hides_the_width(string rules, string publication)
	{
		var told = Assert.Single(Bound(rules + Rules + publication).Diagnostics);

		Assert.Equal(GrammarBinder.BlockWidthMisplaced, told.Id);
		Assert.Contains("Rename the rule or the parameter", told.Message, StringComparison.Ordinal);
	}

	/// <summary>Outside <c>as (P)</c> the word is an ordinary name.</summary>
	[Fact]
	public void Outside_a_role_pattern_indent_is_a_name()
	{
		var told = Assert.Single(Bound("R = indent\nparse R").Diagnostics);

		Assert.Equal(GrammarBinder.UndefinedName, told.Id);
	}

	[Fact]
	public void A_line_step_is_never_nullable()
	{
		var graph = Graph("R = blockline & 'a'\nparse R");

		Assert.False(FirstSets.Nullable(new Node.LineStep(LineStepKind.Block), graph));
		Assert.False(graph.Nullable[Rule(graph, "blockline")]);
	}

	[Fact]
	public void A_rule_beginning_with_a_line_step_begins_with_a_line_break()
	{
		var graph = Graph("R = blockline & 'a'\nparse R");
		var first = FirstSets.Of(graph.Bodies[Rule(graph, "R")], graph);

		Assert.False(first.Anything);
		Assert.Equal([new CharRange('\n', '\n'), new CharRange('\r', '\r')], first.Ranges);
	}

	[Theory]
	[InlineData(true, true, true)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	[InlineData(false, false, false)]
	public void A_block_is_nullable_only_where_its_opener_and_its_body_are(bool opener, bool body, bool nullable)
	{
		var graph = Graph("R = 'r'\nparse R");
		var block = new Node.Block(
			opener ? Node.Empty.Instance : new Node.Literal("x"), BlockRole.Prefix, null,
			body ? Node.Empty.Instance : new Node.Literal("b"), 0);

		Assert.Equal(nullable, FirstSets.Nullable(block, graph));
	}

	[Fact]
	public void A_block_begins_as_its_opener_and_as_its_body_where_the_opener_may_read_nothing()
	{
		var graph    = Graph("R = 'r'\nparse R");
		var reads    = new Node.Block(new Node.Literal("x"), BlockRole.Prefix, null, new Node.Literal("b"), 0);
		var optional = new Node.Block(new Node.Repeat(new Node.Literal("x"), 0, 1), BlockRole.Prefix, null, new Node.Literal("b"), 1);

		Assert.Equal([new CharRange('x', 'x')], FirstSets.Of(reads, graph).Ranges);
		Assert.Equal([new CharRange('b', 'b'), new CharRange('x', 'x')], FirstSets.Of(optional, graph).Ranges);
	}

	/// <summary>
	/// Two alternatives that bind alike are two blocks after every pass: nothing is shared across a block's boundary.
	/// </summary>
	[Fact]
	public void Alternatives_that_bind_alike_keep_two_blocks()
	{
		var graph  = Graph("R = use X as prefix & A & C | use X as prefix & A & B\n" + Rules + "parse R");
		var blocks = NodeWalk.Descendants(graph.Bodies[Rule(graph, "R")]).OfType<Node.Block>().ToList();

		Assert.Equal(2, blocks.Count);
		Assert.NotEqual(blocks[0].Site, blocks[1].Site);
		Assert.All(blocks, static block => Assert.Contains("A", block.Body.ToString(), StringComparison.Ordinal));
	}

	/// <summary>And what stands before a block may still be shared; the block stays whole in its alternative.</summary>
	[Fact]
	public void A_prefix_before_a_block_may_be_shared()
	{
		var graph = Graph("R = P & use X as prefix in A | P & B\n" + Rules + "parse R");
		var block = Assert.Single(NodeWalk.Descendants(graph.Bodies[Rule(graph, "R")]).OfType<Node.Block>());

		Assert.Equal("use X as prefix in (A)", block.ToString());
	}

	/// <summary>
	/// The left factoring never takes two blocks for one shape: its sharing test has no case for a block, and must
	/// not gain one, since the body of each is read under the frame its own opener made.
	/// </summary>
	[Fact]
	public void Two_blocks_are_never_the_same_shape()
	{
		var same = typeof(GrammarNormalizer).GetMethod("SameShape", BindingFlags.NonPublic | BindingFlags.Static)!;
		var one  = new Node.Block(new Node.Literal("x"), BlockRole.Prefix, null, new Node.Literal("a"), 0);

		Assert.False((bool)same.Invoke(null, [one, one])!);
		Assert.False((bool)same.Invoke(null, [one, one with { Site = 1 }])!);
	}

	/// <summary>The same grammar numbers its blocks the same way every time it is compiled.</summary>
	[Fact]
	public void Blocks_are_numbered_the_same_every_time()
	{
		const string text =
			"Quoted(body) = use '>' as prefix in body\nR = Quoted(A) & Quoted(B) & use X as indent & (use Y as prefix in C)*\n" +
			Rules + "parse R";

		Assert.Equal(Graph(text).Dump(), Graph(text).Dump());
	}

	/// <summary>A message quotes a block as it is written, without the compiler's number for it.</summary>
	[Fact]
	public void A_block_is_written_without_its_site()
	{
		var block = new Node.Block(new Node.Literal(">"), BlockRole.Prefix, null, new Node.Call(Rule(Graph(Rules + "parse A"), "A"), []), 7);

		Assert.Equal("use '>' as prefix in (A)", block.ToString());
		Assert.Equal("(use '>' as prefix in (A))*", new Node.Repeat(block, 0, null).ToString());
	}

	/// <summary>The design text's fragments go through every stage and stop at the emitter's refusal, and only there.</summary>
	[Theory]
	[InlineData(Markdown)]
	[InlineData(Python)]
	public void A_grammar_with_line_blocks_stops_only_where_the_parser_would_be_written(string grammar)
	{
		var compiled = Compile(grammar);
		var errors   = compiled.Diagnostics.Where(static one => one.Severity == GramSeverity.Error).ToList();

		Assert.Equal(GrammarBinder.LineBlocksNotCompiled, Assert.Single(errors).Id);
		Assert.Empty(compiled.Sources);
		Assert.Null(compiled.Names);
	}

	/// <summary>
	/// Every way a compilation reaches the emitter is refused the same way; one cut into a lexer and a parser is refused
	/// before it, as a form this version does not read line blocks in.
	/// </summary>
	[Theory]
	[InlineData(false, false, false, GrammarBinder.LineBlocksNotCompiled)]
	[InlineData(true, false, false, GrammarNormalizer.LineBlocksNotRead)]
	[InlineData(false, true, false, GrammarBinder.LineBlocksNotCompiled)]
	[InlineData(false, false, true, GrammarBinder.LineBlocksNotCompiled)]
	public void Every_way_into_the_emitter_is_refused(bool lexical, bool carriers, bool shared, string refused)
	{
		var compiled = Compile(
			"trivia = { ' '* }\nQuote = use '>' as prefix & Lines\nLines = Line & (blockline & Line)*\nLine = ['a'..'z']+\nparse Quote",
			lexical, carriers, shared);
		var told = Assert.Single(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal(refused, told.Id);
		Assert.Empty(compiled.Sources);
		Assert.Null(compiled.Names);
		Assert.True(compiled.Carriers is null or { Count: 0 });
	}

	/// <summary>
	/// A rewrite tried before it is offered is a compilation too, and refused the same way: a grammar that holds a
	/// block is offered no rewrite that compiles.
	/// </summary>
	[Fact]
	public void A_rewrite_tried_is_refused_the_same_way()
	{
		const string cycle =
			"D : @int = d: ['0'..'9']+ => @(int.Parse(d)) | '(' & g: G & ')' => @(g)\n" +
			"G : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G\n";
		const string offered = "Move @Ws after the call back";

		var without = Assert.Single(Compile(cycle).Diagnostics, static one => one.Id == Reentry.Reenters);
		var with    = Assert.Single(Compile(cycle + "Q = use '>' as prefix in 'q'\nparse Q\n").Diagnostics, static one => one.Id == Reentry.Reenters);

		Assert.Contains(offered, without.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(offered, with.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A climbing rule is sealed only where nothing after any call of it can begin a turn of its loop. A call inside a
	/// block is not proved, whatever follows it: here the <c>+</c> after it begins one, so the reading gives back, and the
	/// rule stays unsealed. The same rule called only before the end of the input is sealed.
	/// </summary>
	[Fact]
	public void A_climbing_rule_called_in_a_block_is_not_sealed()
	{
		const string expr = "Expr = Expr & '+' & Expr << 1 | Expr & '*' & Expr << 2 | ['0'..'9']\n";

		var plain = GrammarNormalizer.NormalizeIn(Bound("Doc = Expr & eof\n" + expr + "parse Doc"), Language, commitClimbs: true);
		var block = GrammarNormalizer.NormalizeIn(
			Bound("Doc = use '>' as prefix in (Expr & '+') & eof\n" + expr + "parse Doc"), Language, commitClimbs: true);

		Assert.Contains(Rule(plain, "Expr"), plain.SealedClimbs);
		Assert.DoesNotContain(Rule(block, "Expr"), block.SealedClimbs);
	}

	/// <summary>
	/// A capture of braces around a call of a rule that builds a value holds that value, taken inside the braces; inside a
	/// block as outside one.
	/// </summary>
	[Fact]
	public void A_capture_of_braces_at_a_valued_call_is_taken_inside_them_in_a_block()
	{
		var graph   = Graph("Doc = use '>' as prefix in (v: { Num }) & eof\nNum : @int = ['0'..'9'] => @(1)\nparse Doc");
		var capture = Assert.Single(NodeWalk.Descendants(graph.Bodies[Rule(graph, "Doc")]).OfType<Node.Capture>());

		Assert.IsType<Node.Call>(capture.Body);
	}

	/// <summary>
	/// A block's opener is read as braces read it: between two seams, an opener that may read nothing decides by where it
	/// stands, as <c>{ 'a'* }</c> does and a bare <c>'a'*</c> does not; one that always reads something does not.
	/// </summary>
	[Theory]
	[InlineData("R = 'b' & { 'a'* } & 'c'\n", true)]
	[InlineData("R = 'b' & 'a'* & 'c'\n", false)]
	[InlineData("R = 'b' & use 'a'* as prefix in 'c'\n", true)]
	[InlineData("R = 'b' & use 'a'* as prefix & 'c'\n", true)]
	[InlineData("R = 'b' & use 'a'+ as prefix & 'c'\n", false)]
	public void A_block_opener_is_read_as_braces_at_a_seam(string rule, bool matters)
	{
		var graph = Graph("trivia = ' '*\n" + rule + "parse R");

		Assert.Equal(matters, SeamSplits.Matter(graph));
	}

	/// <summary>
	/// An alternative never chosen because an earlier one cannot fail is told in a block's opener, which braces read, as
	/// in braces themselves, and in braces around a block.
	/// </summary>
	[Theory]
	[InlineData("R = { '>'? | '<' } & 'a'\n")]
	[InlineData("R = use ('>'? | '<') as prefix & 'a'\n")]
	[InlineData("R = { use '>' as prefix in ('x'? | 'y') }\n")]
	public void An_alternative_kept_from_in_a_block_is_told(string rule)
	{
		var graph = Graph(rule + "parse R");

		Assert.Contains(graph.Diagnostics, static one => one.Id == GrammarNormalizer.KeptAlternative);
	}

	/// <summary>Quotes, list items and paragraphs, as the design text writes them.</summary>
	const string Markdown = """
		Document  = Blocks & eol? & eof
		Blocks    = Entry & (blockline & Entry)*
		Entry     = Quote | Item | Para
		Quote     = use QuoteMark as prefix & kids: Blocks
		QuoteMark = '>' & ' '?
		Item      = use (Marker & Gap) as indent & kids: Blocks
		Marker    = '-' | '*'
		Gap       = ' '+
		Para      = Line & (blockline & ?!(QuoteMark | Marker) & Line)*
		Line      = [^ '\r' | '\n' | '>' | '-' | '*'] & [^ '\r' | '\n']*
		parse Document
		""";

	/// <summary>The Python block of the design text.</summary>
	const string Python = """
		namespace Py
		{
			trivia     = { ([' ' | '\t'] | Comment)* }
			Comment    = '#' & [^ '\r' | '\n']*
			Statements = Statement & (blockline ~ Statement)*
			Block      = ':' & blockline ~ (use ' '+ as indent & Statements)
			Statement  = Name & Block?
			Name       = ['a'..'z']+
		}
		parse Py.Statements
		""";

	static GramCompilation Compile(string grammar, bool lexical = false, bool carriers = false, bool shared = false)
	{
		return GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName              = "Grammar",
			LineBlocks             = true,
			Lexical                = lexical,
			ReportCarriers         = carriers,
			AnalyseSharedRecursion = shared,
			SymbolResolver         = PermissiveSymbolResolver.Instance,
			CSharpScanner          = RoslynCSharpScanner.Instance,
		});
	}

	static GrammarModel Bound(string text)
	{
		var parsed = GramCompiler.Read(Language, text, null, null, lineBlocks: true);

		Assert.Empty(parsed.Diagnostics);

		return GrammarBinder.BindIn(parsed.File, Language, text.Length, lineBlocks: true);
	}

	static RecognitionGraph Graph(string text)
	{
		return GrammarNormalizer.NormalizeIn(Bound(text), Language);
	}

	static readonly CSharpLanguage Language = new(PermissiveSymbolResolver.Instance, RoslynCSharpScanner.Instance);

	static RuleSymbol Rule(RecognitionGraph graph, string name)
	{
		return graph.Rules.First(rule => rule.Name == name);
	}
}
