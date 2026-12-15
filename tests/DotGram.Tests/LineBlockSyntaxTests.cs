using System;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Block bindings, <c>use X as …</c>, and the block line step <c>blockline</c>, as the parser and the binder read
/// them with line blocks on (<see cref="GrammarOptions.LineBlocks"/>; <c>docs/internal/design/line-blocks.md</c>
/// §2 and §3): the trees, the messages for each mistake, and that <c>use</c> and the other words stay names
/// everywhere a grammar of today uses them.
/// </summary>
public sealed class LineBlockSyntaxTests
{
	static ParseResult Read(string grammar, bool lineBlocks = true)
	{
		return GramParser.Parse(GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance), lineBlocks);
	}

	public static TheoryData<string, string> Trees { get; } = new()
	{
		// The two forms, and the three roles.
		{
			"R = use X as prefix & A & B",
			"""
			File
				Rule "R"
					Sequence
						Use prefix
							Reference "X"
						Reference "A"
						Reference "B"
			"""
		},
		{
			"R = use X as indent in A",
			"""
			File
				Rule "R"
					Use indent in
						Reference "X"
						Reference "A"
			"""
		},
		{
			"R = use (M & G) as (Blank | indent) & A",
			"""
			File
				Rule "R"
					Sequence
						Use general
							Group
								Sequence
									Reference "M"
									Reference "G"
							Choice
								Reference "Blank"
								Reference "indent"
						Reference "A"
			"""
		},
		{
			"R = use ' '+ as indent",
			"""
			File
				Rule "R"
					Use indent
						OneOrMore
							Char " "
			"""
		},
		{
			"R = use m: Marker as indent & A",
			"""
			File
				Rule "R"
					Sequence
						Use indent
							Capture "m"
								Reference "Marker"
						Reference "A"
			"""
		},
		{
			"R = use Q with (T = U) as prefix & A",
			"""
			File
				Rule "R"
					Sequence
						Use prefix
							With
								Reference "Q"
								Rebinding "T" = "U"
						Reference "A"
			"""
		},
		{
			"R = use { ' '+ } as indent & A",
			"""
			File
				Rule "R"
					Sequence
						Use indent
							Atomic
								OneOrMore
									Char " "
						Reference "A"
			"""
		},

		// The scope: `in` takes one glued operand, the short form the rest of its sequence.
		{
			"R = use X as prefix in A & B",
			"""
			File
				Rule "R"
					Sequence
						Use prefix in
							Reference "X"
							Reference "A"
						Reference "B"
			"""
		},
		{
			"R = use X as prefix in A | B",
			"""
			File
				Rule "R"
					Choice
						Use prefix in
							Reference "X"
							Reference "A"
						Reference "B"
			"""
		},
		{
			"R = use X as prefix & A | B",
			"""
			File
				Rule "R"
					Choice
						Sequence
							Use prefix
								Reference "X"
							Reference "A"
						Reference "B"
			"""
		},
		{
			"R = (use X as prefix & A) & C",
			"""
			File
				Rule "R"
					Sequence
						Group
							Sequence
								Use prefix
									Reference "X"
								Reference "A"
						Reference "C"
			"""
		},
		{
			"R = use X as prefix & A => @(1)",
			"""
			File
				Rule "R"
					Alternative
						Sequence
							Use prefix
								Reference "X"
							Reference "A"
						CSharp "1"
			"""
		},
		{
			"R = use '>' as prefix & A & use '>' as prefix & B",
			"""
			File
				Rule "R"
					Sequence
						Use prefix
							Char ">"
						Reference "A"
						Use prefix
							Char ">"
						Reference "B"
			"""
		},
		{
			"R = Quoted(use X as prefix & B)",
			"""
			File
				Rule "R"
					Call
						Reference "Quoted"
						Sequence
							Use prefix
								Reference "X"
							Reference "B"
			"""
		},
		{
			"parse (use X as prefix & B) as Name",
			"""
			File
				Rule "Name"
					Group
						Sequence
							Use prefix
								Reference "X"
							Reference "B"
				Publication Parse "Name" as "Name"
			"""
		},
		{
			"parse X as Name",
			"""
			File
				Publication Parse "X" as "Name"
			"""
		},

		// What follows a role or a body applies to that operand by the ordinary rules.
		{
			"R = use X as prefix in A*",
			"""
			File
				Rule "R"
					Use prefix in
						Reference "X"
						ZeroOrMore
							Reference "A"
			"""
		},
		{
			"R = use X as (P)* & A",
			"""
			File
				Rule "R"
					Sequence
						Use general
							Reference "X"
							ZeroOrMore
								Group
									Reference "P"
						Reference "A"
			"""
		},

		// A rule named `in` on the line after a short binding is that rule.
		{
			"R = use X as prefix\nin = 'x'",
			"""
			File
				Rule "R"
					Use prefix
						Reference "X"
				Rule "in"
					Char "x"
			"""
		},
	};

	[Theory]
	[MemberData(nameof(Trees))]
	public void A_binding_is_read_into_the_tree(string grammar, string tree)
	{
		Assert.Equal(tree.ReplaceLineEndings("\n"), Read(grammar).ToString().ReplaceLineEndings("\n"));
	}

	/// <summary>Each mistake: its identifier, the text it is said at, and what it says; one message for each.</summary>
	[Theory]
	[InlineData("R = use Marker & Gap as indent & A",      "GRAM2028", "Marker & Gap", "reads one operand before 'as'")]
	[InlineData("R = use Marker | Gap as indent & A",      "GRAM2028", "Marker | Gap", "use (Marker & Gap) as indent")]
	[InlineData("R = use QuoteMark prefix & Blocks",       "GRAM2028", "prefix",       "Expected 'as' after the operand")]
	[InlineData("R = use QuoteMark & Blocks",              "GRAM2028", "&",            "Expected 'as' after the operand")]
	[InlineData("R = use X as prefx & A",                  "GRAM2028", "prefx",        "role is 'prefix', 'indent' or")]
	[InlineData("R = use X as prefix in\nNext = 'x'",      "GRAM2028", "Next",         "Expected the body after 'in'")]
	[InlineData("R = use X as prefix in & A",              "GRAM2028", "&",            "Expected the body after 'in'")]
	[InlineData("R = use X as prefix ~ Y",                 "GRAM2028", "~",            "write 'in': 'use X as prefix in Y'")]
	[InlineData("R = use X as prefix Y & Z",               "GRAM2028", "Y",            "through '&'")]
	[InlineData("R = use X recover S as prefix & A",       "GRAM2028", "recover",      "takes no 'recover'")]
	[InlineData("R = use X ~ Y recover S as prefix & A",   "GRAM2028", "recover",      "takes no 'recover'")]
	[InlineData("R = A ~ use '>' as prefix in Line",       "GRAM2029", "use",          "'use X as prefix in (A ~ B)'")]
	[InlineData("R = q: use QuoteMark as prefix & Blocks", "GRAM2029", "use",          "'q: (use QuoteMark as prefix & Blocks)'")]
	[InlineData("R = $q: use QuoteMark as prefix & B",     "GRAM2029", "use",          "To capture what it reads, bracket it")]
	[InlineData("R = ?=use X as prefix in A",              "GRAM2029", "use",          "'?=(use X as prefix in A)'")]
	[InlineData("R = ?!use X as prefix & A",               "GRAM2029", "use",          "is not an operand")]
	[InlineData("R = A* recover use X as prefix in S",     "GRAM2029", "use",          "is not an operand")]
	[InlineData("R = use X as prefix in use Y as indent in A", "GRAM2029", "use",      "is not an operand")]
	[InlineData("R = use '>' as prefix* & A",              "GRAM2029", "*",            "(use '>' as prefix in Line)*")]
	[InlineData("R = use '>' as prefix{2} & A",            "GRAM2029", "{",            "takes no quantifier")]
	[InlineData("R = use X as indent with (A = B) & C",    "GRAM2029", "with",         "takes no quantifier, 'with' or 'recover'")]
	[InlineData("R = use X as indent recover S & C",       "GRAM2029", "recover",      "takes no quantifier, 'with' or 'recover'")]
	public void Each_mistake_is_said_once_where_it_stands(string grammar, string id, string at, string says)
	{
		var told = Assert.Single(Read(grammar).Diagnostics);

		Assert.Equal(id, told.Id);
		Assert.Equal(at, grammar.Substring(told.Position, told.Length));
		Assert.Contains(says, told.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void The_identifiers_are_the_parser_s_and_internal()
	{
		Assert.Equal("GRAM2028", GramParser.MalformedBlockBinding);
		Assert.Equal("GRAM2029", GramParser.BlockBindingNotOperand);
		Assert.Equal("GRAM3026", GrammarBinder.LineBlocksNotCompiled);

		foreach (var id in new[] { "GRAM2028", "GRAM2029", "GRAM3026" })
		{
			Assert.Contains(id, DiagnosticCatalog.Internal);
			Assert.False(DiagnosticCatalog.Entries.ContainsKey(id));
		}
	}

	/// <summary>A mistake read past is read past whole: what follows it is the tree it would have been.</summary>
	[Fact]
	public void After_a_mistake_the_rest_is_read_as_written()
	{
		Assert.Equal(
			"""
			File
				Rule "R"
					Capture "q"
						Group
							Sequence
								Use prefix
									Reference "QuoteMark"
								Reference "Blocks"
				Rule "S"
					Char "s"
			""".ReplaceLineEndings("\n"),
			Read("R = q: use QuoteMark as prefix & Blocks\nS = 's'").File.ToString().ReplaceLineEndings("\n"));

		Assert.Equal(
			"""
			File
				Rule "R"
					Sequence
						Use indent
							Group
								Sequence
									Reference "Marker"
									Reference "Gap"
						Reference "A"
			""".ReplaceLineEndings("\n"),
			Read("R = use Marker & Gap as indent & A").File.ToString().ReplaceLineEndings("\n"));
	}

	/// <summary>
	/// <c>use</c>, <c>in</c>, <c>as</c>, <c>prefix</c>, <c>indent</c> and <c>blockline</c> stay names wherever a
	/// grammar of today has one: the same tree and the same messages with line blocks on as off.
	/// </summary>
	[Theory]
	[InlineData("use = 'u'\nR = use & use(a) & use{2} & use with (a = b) & use: 'x'\nparse use as U")]
	[InlineData("use(x) = x\nR = use('a') & use * & use+ & use?")]
	[InlineData("R = a & use\nparse (A) as T")]
	[InlineData("R = a & use\nfind (A) as T")]
	[InlineData("R = a & use\nMarker = 'x'")]
	[InlineData("R = a & use\nT : @int = 'x'")]
	[InlineData("R = a & use\nP(x) = x")]
	[InlineData("R = a & use\nOpt? = 'x'")]
	[InlineData("R = a & use\nprefix = 'p'")]
	[InlineData("R = a & use\ninternal parse R")]
	[InlineData("R = a & use(a)\nas = 'x'")]
	[InlineData("R = a & use{2}\nas = 'x'")]
	[InlineData("R = in: 'x' & prefix & indent & as\nprefix = 'p'\nindent = 'i'\nas = 'a'")]
	[InlineData("R = use as & in\nin = 'i'")]
	[InlineData("blockline = 'b'\nR = blockline & blockline")]
	[InlineData("S = switch @(k) { case 0: use case 1: use default: use }")]
	[InlineData("R = 'a' & when use is X")]
	[InlineData("parse use")]
	[InlineData("parse use stream")]
	[InlineData("parse use yield")]
	[InlineData("parse use(a) as U")]
	[InlineData("parse use{2} as U")]
	[InlineData("parse use as U : @int")]
	[InlineData("R = x with (A = use) & y")]
	public void Use_and_the_other_words_stay_names(string grammar)
	{
		Assert.Equal(Read(grammar, lineBlocks: false).ToString(), Read(grammar).ToString());
	}

	/// <summary>With line blocks off, a binding is what it was before they were begun: a mistake told as one.</summary>
	[Fact]
	public void Off_a_binding_is_told_as_it_always_was()
	{
		Assert.Equal(
			"""
			File
				Rule "Quote"
					Reference "use"
				Rule "QuoteMark"
					Reference "as"
				Rule "prefix"
					Reference ""
			GRAM2001 at 22..24: Expected '='.
			GRAM2001 at 32..33: Expected '='.
			GRAM2003 at 32..33: Expected a literal, a reference, an element set, a group or an atomic group.
			GRAM2002 at 32..33: Expected a rule, a namespace or a publication directive.
			""".ReplaceLineEndings("\n"),
			Read("Quote = use QuoteMark as prefix & Blocks", lineBlocks: false).ToString().ReplaceLineEndings("\n"));
	}

	/// <summary>The binder's word, and its one temporary message while nothing after the parser compiles line blocks.</summary>
	[Theory]
	[InlineData("Quote = use QuoteMark as prefix & Blocks\nQuoteMark = '>'\nBlocks = 'b'\nparse Quote",     "use QuoteMark as prefix")]
	[InlineData("Blocks = Entry & (blockline & Entry)*\nEntry = 'e'\nparse Blocks",                           "blockline")]
	[InlineData("R = use '>' as prefix in blockline & blockline & use ' ' as indent & 'x'\nparse R",          "use '>' as prefix in blockline")]
	[InlineData("R = 'a' & [blockline]\nparse R",                                                              "blockline")]
	public void A_grammar_with_line_blocks_is_told_once_that_they_are_not_compiled_yet(string grammar, string at)
	{
		var told = Assert.Single(Bind(grammar, lineBlocks: true).Diagnostics);

		Assert.Equal("GRAM3026", told.Id);
		Assert.Equal(at, grammar.Substring(told.Position, told.Length));
		Assert.StartsWith("Line blocks are not compiled yet", told.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void Off_blockline_is_no_built_in()
	{
		var told = Assert.Single(Bind("R = 'a' & blockline\nparse R", lineBlocks: false).Diagnostics);

		Assert.Equal(GrammarBinder.UndefinedName, told.Id);
	}

	/// <summary>
	/// A grammar's own <c>blockline</c> shadows the built-in, as every built-in can be shadowed: the same messages
	/// and the same rule bound, with line blocks on as off.
	/// </summary>
	[Theory]
	[InlineData("blockline = 'b'\nR = 'a' & blockline\nparse R")]
	[InlineData("namespace N\n{\n\tblockline = 'b'\n\tR = 'a' & blockline\n}\nparse N.R")]
	[InlineData("namespace N\n{\n\tnamespace M\n\t{\n\t\tblockline = 'b'\n\t\tR = 'a' & blockline\n\t}\n}\nparse N.M.R")]
	public void A_grammar_s_own_blockline_is_its_own(string grammar)
	{
		var on  = Bind(grammar, lineBlocks: true);
		var off = Bind(grammar, lineBlocks: false);

		Assert.Equal(off.Diagnostics.Select(static one => one.ToString()), on.Diagnostics.Select(static one => one.ToString()));

		var bound = on.Bindings.Single(static one => one.Key is Expr.Reference { Name: "blockline" }).Value;

		Assert.False(Assert.IsType<RuleSymbol>(bound).IsBuiltIn);
	}

	[Fact]
	public void A_grammar_s_own_blockline_compiles_as_it_did()
	{
		const string grammar = "namespace N\n{\n\tblockline = 'b'\n\tR = 'a' & blockline\n}\nparse N.R";

		var on  = GramCompiler.Compile(grammar, new GramCompilerOptions { LineBlocks = true });
		var off = GramCompiler.Compile(grammar, new GramCompilerOptions { LineBlocks = false });

		Assert.Equal(off.Diagnostics.Select(static one => one.ToString()), on.Diagnostics.Select(static one => one.ToString()));
		Assert.Equal(off.Sources.Select(static one => one.Text), on.Sources.Select(static one => one.Text));
	}

	static GrammarModel Bind(string grammar, bool lineBlocks)
	{
		var parsed = Read(grammar, lineBlocks);

		Assert.Empty(parsed.Diagnostics);

		return GrammarBinder.BindIn(parsed.File, new CSharpLanguage(), lineBlocks: lineBlocks);
	}
}
