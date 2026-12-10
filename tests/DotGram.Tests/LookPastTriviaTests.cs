using System.Collections.Generic;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A look in a spaced sequence tests the next token (§3.4, §4.5): past the trivia, on every reading of the seam
/// before it, whether the trivia is braced or not, and the same over characters as over tokens; after <c>~</c> it
/// tests right here.
/// </summary>
/// <remarks>
/// Each row is read over characters under every carrier, by the engine and by methods; a row marked as lexical is read
/// over tokens too, under every carrier, and must answer the same. Woven on both sides of a look, two seams that may give
/// back split the whitespace between them, the look tested a place inside it, and <c>?!Keyword &amp; Name</c> let a
/// keyword through as a name.
/// </remarks>
public sealed class LookPastTriviaTests
{
	const string Unbraced = "Std.Spacing?";
	const string Braced   = "{ Std.Spacing? }";

	/// <summary>A grammar read and what it is expected to answer.</summary>
	public sealed record Row(string Name, string Grammar, (string Input, bool Accepted)[] Reads, bool Lexical = false)
	{
		public override string ToString()
		{
			return Name;
		}
	}

	static string Spaced(string trivia, string rules)
	{
		return
			$"trivia       = {trivia}\n" +
			"wordboundary = ['a'..'z']\n" +
			"Name    = { ['a'..'z']+ }\n" +
			"Keyword = \"let\" | \"in\"\n" +
			"Mod     = \"pub\"\n" +
			rules + "\nparse Let\n";
	}

	/// <summary>The same rules with the name a token of a lexical namespace, so that the grammar can be split.</summary>
	static string Split(string trivia, string rules)
	{
		return
			"namespace Lex\n{\n\ttrivia = none\n\tName = ['a'..'z']+\n}\n" +
			$"trivia       = {trivia}\n" +
			"wordboundary = ['a'..'z']\n" +
			"Keyword = \"let\" | \"in\"\n" +
			"Mod     = \"pub\"\n" +
			rules.Replace("Name", "Lex.Name") + "\nparse Let\n";
	}

	static (string, bool) Yes(string input)
	{
		return (input, true);
	}

	static (string, bool) No(string input)
	{
		return (input, false);
	}

	static readonly Row[] Rows =
	[
		// A look-led rule after a seam that may give back, in its forms.
		new("led by the look", Spaced(Unbraced, "Ident = ?!Keyword & Name\nLet = \"let\" & Ident"), [No("let in"), No("let  in"), Yes("let x")]),
		new("led by the look, braced", Spaced(Braced, "Ident = ?!Keyword & Name\nLet = \"let\" & Ident"), [No("let in"), Yes("let x")]),
		new("led by the look, a star of spaces", Spaced("' '*", "Ident = ?!Keyword & Name\nLet = \"let\" & Ident"), [No("let in"), No("let  in"), Yes("let x")]),
		new("led by the look, a star of whitespace", Spaced("Std.Whitespace*", "Ident = ?!Keyword & Name\nLet = \"let\" & Ident"), [No("let in"), No("let   in"), Yes("let x")]),
		new("inline", Spaced(Unbraced, "Let = \"let\" & ?!Keyword & Name"), [No("let in"), Yes("let x")]),
		new("braced rule around the look", Spaced(Unbraced, "Ident = { ?!Keyword & Name }\nLet = \"let\" & Ident"), [No("let in"), Yes("let x")]),
		new("glued to its operand", Spaced(Unbraced, "Ident = ?!Keyword ~ Name\nLet = \"let\" & Ident"), [No("let in"), Yes("let x")]),
		new("before word", Spaced(Unbraced, "PermWord = ?!Keyword & word\nLet = \"grant\" & PermWord & \"on\" & Name"), [No("grant in on t"), Yes("grant x on t")]),
		new("twice in a rule", Spaced(Unbraced, "Ident = ?!Keyword & Name\nLet = \"let\" & Ident & \"in\" & Ident"), [Yes("let x in y"), No("let in in y"), No("let x in in")]),
		new("positive and negative", Spaced(Unbraced, "Ident = ?=Name & ?!Keyword & Name\nLet = \"let\" & Ident"), [No("let in"), Yes("let x")]),
		new("consecutive looks", Spaced(Unbraced, "Let = \"let\" & ?!\"let\" & ?!\"in\" & Name"), [No("let in"), Yes("let x")]),
		new("a guard, for contrast", Spaced(Unbraced, "Ident = n: Name & when @(n != \"in\" && n != \"let\")\nLet = \"let\" & Ident"), [No("let in"), Yes("let x")]),

		// An operand that may read nothing after the look: the seam after it would take the whitespace.
		new("optional after the look", Spaced(Unbraced, "Ident = ?!Keyword & '@'? & Name\nLet = \"let\" & Ident"), [No("let in"), Yes("let x"), Yes("let @x")]),
		new("optional after the look, braced", Spaced(Braced, "Ident = ?!Keyword & '@'? & Name\nLet = \"let\" & Ident"), [No("let in"), Yes("let x")]),
		new("optional rule after an inline look", Spaced(Unbraced, "Let = \"let\" & ?!Keyword & Mod? & Name"), [No("let in"), Yes("let pub x"), Yes("let x")]),
		new("in a repetition", Spaced(Unbraced, "Let = \"let\" & (?!Keyword & Name)+"), [No("let x in"), Yes("let x y")]),
		new("in a repetition, optional after it", Spaced(Unbraced, "Let = \"let\" & (?!Keyword & Mod? & Name)+"), [No("let x in"), Yes("let x y")]),
		new("heading an alternative", Spaced(Unbraced, "Let = \"let\" & (?!Keyword & Mod? & Name | '(' & Name & ')')"), [No("let in"), Yes("let (in)"), Yes("let x")]),
		new("optional operand, then more", Spaced(Unbraced, "Let = \"let\" & ?!Keyword & Name? & ';'"), [No("let in;"), Yes("let ;"), Yes("let x;")]),
		new("captured negative look", Spaced(Unbraced, "Ident = k: ?!Keyword & '@'? & Name\nLet = \"let\" & Ident"), [No("let in"), Yes("let x")]),

		// After `~`: the look-led rule tests the next token; a look right after `~` tests right here.
		new("after ~, braced", Spaced(Braced, "Ident = ?!Keyword & Name\nLet = \"let\" ~ Ident"), [No("let in"), No("let x"), No("letx")]),
		new("after ~, optional after the look", Spaced(Braced, "Ident = ?!Keyword & '@'? & Name\nLet = \"let\" ~ Ident"), [No("let in"), No("letx")]),
		new("after ~, unbraced", Spaced(Unbraced, "Ident = ?!Keyword & '@'? & Name\nLet = \"let\" ~ Ident"), [No("let in")]),
		new("right here after ~", Spaced(Unbraced, "Kw = \"end\" ~ ?!['a'..'z']\nLet = Kw & Name"), [Yes("end x"), No("endx")]),
		new("right here after ~, braced", Spaced(Braced, "Kw = \"end\" ~ ?!['a'..'z']\nLet = Kw & Name"), [Yes("end x"), No("endx")]),

		// A look with nothing after it that reads: it looks past the trivia at what follows.
		new("last in its rule", Spaced(Unbraced, "Var = Name & ?!'('\nRest = '(' & ')' | Name\nLet = Var & Rest"), [No("a ()"), No("a()"), Yes("a x")]),
		new("last in its rule, braced", Spaced(Braced, "Var = Name & ?!'('\nRest = '(' & ')' | Name\nLet = Var & Rest"), [No("a ()"), No("a()"), Yes("a x")]),
		new("a letter after a keyword, past the trivia", Spaced(Unbraced, "Kw = \"end\" & ?!['a'..'z']\nLet = Kw & Name"), [No("end x"), No("endx")]),
		new("a letter after a keyword, past braced trivia", Spaced(Braced, "Kw = \"end\" & ?!['a'..'z']\nLet = Kw & Name"), [No("end x"), No("endx")]),
		new("the end", Spaced(Unbraced, "Let = Name & ?!any"), [Yes("a "), No("a b")]),
		new("eof", Spaced(Unbraced, "Let = \"let\" & Name & eof"), [Yes("let x"), Yes("let x "), No("let x y")]),

		// What gives back still gives back.
		new("a required space", Spaced(Unbraced, "Let = \"let\" & Std.Spacing & Name"), [Yes("let x"), Yes("let  x")]),
		new("a required space, braced", Spaced(Braced, "Let = \"let\" & Std.Spacing & Name"), [No("let x")]),
		new("lines", Spaced(Unbraced, "Let = (Name & eol)+"), [Yes("a\nb\n"), No("a \nb\n")]),
		new("lines, braced", Spaced(Braced, "Let = (Name & eol)+"), [No("a\nb\n")]),

		// A look inside the trivia's own rules tests where it stands: the seams are taken out of them.
		new("in the trivia itself", Spaced("(' ' | '<' & (?!'>' & any)* & '>')*", "Let = Name & Name"), [Yes("a < > b"), Yes("a <c> b"), No("a < b")]),
		new("through a template and a rebinding", Spaced(Unbraced, Templated), [No("let in do"), No("let x do"), Yes("let x let"), Yes("let x in"), Yes("let @x in")]),
		new("in a rule the trivia calls", Spaced("(' ' | Comment)*", "Comment = '<' & (?!'>' & any)* & '>'\nLet = Name & Name"), [Yes("a < > b"), Yes("a <c> b"), No("a < b")]),
		new("in a rule the trivia calls, braced", Spaced("{ (' ' | Comment)* }", "Comment = '<' & (?!'>' & any)* & '>'\nLet = Name & Name"), [Yes("a < > b"), Yes("a <c> b"), No("a < b")]),
		new("in the trivia itself, braced", Spaced("{ (' ' | '<' & (?!'>' & any)* & '>')* }", "Let = Name & Name"), [Yes("a < > b"), Yes("a <c> b"), No("a < b")]),

		// Over tokens and over characters alike.
		new("split: led by the look", Split(Braced, "Ident = ?!Keyword & Name\nLet = \"let\" & Ident"), [No("let in"), Yes("let x")], Lexical: true),
		new("split: after ~", Split(Braced, "Ident = ?!Keyword & Name\nLet = \"let\" ~ Ident"), [No("let in"), No("let x"), No("letx")], Lexical: true),
		new("split: last in its rule", Split(Braced, "Var = Name & ?!'('\nRest = '(' & ')' | Name\nLet = Var & Rest"), [No("a ()"), Yes("a x")], Lexical: true),
		new("split: optional after the look", Split(Braced, "Ident = ?!Keyword & '@'? & Name\nLet = \"let\" & Ident"), [No("let in"), Yes("let x"), Yes("let @x")], Lexical: true),
		new("split: optional operand, then more", Split(Braced, "Let = \"let\" & ?!Keyword & Name? & ';'"), [No("let in;"), Yes("let ;"), Yes("let x;")], Lexical: true),
		new("split: in a repetition, optional after it", Split(Braced, "Let = \"let\" & (?!Keyword & Mod? & Name)+"), [No("let x in"), Yes("let x y"), Yes("let pub x")], Lexical: true),
		new("split: heading an alternative", Split(Braced, "Let = \"let\" & (?!Keyword & Mod? & Name | '(' & Name & ')')"), [No("let in"), Yes("let (in)"), Yes("let x")], Lexical: true),
	];

	/// <summary>A look in a template's body, specialised twice, once under a rebinding.</summary>
	const string Templated =
		"Other   = \"do\"\n" +
		"Ident(kw) = ?!kw & '@'? & Name\n" +
		"Let = \"let\" & Ident(Keyword) & (Ident(Keyword) with (Keyword = Other))";

	public static TheoryData<string> Names => [.. Rows.Select(static row => row.Name)];

	/// <summary>
	/// A look past the trivia keeps saying so through every rewrite of the grammar: a template specialised, a rebinding,
	/// the passes that rebuild a rule's body. One rebuilt without it still runs the same, but every proof that reads
	/// the operand it tests, and the warning, would no longer see it.
	/// </summary>
	[Fact]
	public void No_look_past_the_trivia_loses_its_flag()
	{
		var graph = GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(Spaced(Unbraced, Templated), RoslynCSharpScanner.Instance)).File));

		var seams = graph.Trivia.Values.OfType<Node.Call>().Select(static call => call.Rule).ToHashSet();
		var looks = graph.Bodies.Values.SelectMany(NodeWalk.Descendants).OfType<Node.Lookahead>().ToList();

		Assert.Contains(looks, static look => look.PastTrivia);
		Assert.DoesNotContain(
			looks,
			look => !look.PastTrivia &&
				look.Body is Node.Sequence { Nodes: [Node.Atomic(Node.Call(var called, _)), _] } &&
				seams.Contains(called));
	}

	/// <summary>The ways a row is compiled: over characters or tokens, a carrier, the engine or methods.</summary>
	static IEnumerable<(string Way, GramCompilerOptions Options)> Ways(Row row)
	{
		foreach (var lexical in row.Lexical ? new[] { false, true } : [false])
			foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Immediate, CarrierKind.Deferred })
				foreach (var direct in lexical ? new[] { true } : [true, false])
					yield return (
						$"{(lexical ? "tokens" : "characters")}, {carrier}{(direct ? "" : ", engine")}",
						new GramCompilerOptions
						{
							ClassName     = "Grammar",
							CSharpScanner = RoslynCSharpScanner.Instance,
							Lexical       = lexical,
							Carrier       = carrier,
							Direct        = direct,
						});
	}

	[Theory]
	[MemberData(nameof(Names))]
	public void A_look_tests_the_next_token(string name)
	{
		var row    = Rows.Single(one => one.Name == name);
		var wrong  = new List<string>();

		foreach (var (way, options) in Ways(row))
		{
			var result = GramCompiler.Compile(row.Grammar, options);

			Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

			if (options.Lexical)
				Assert.DoesNotContain(result.Diagnostics, static one => one.Id == "GRAM5004");

			CollectibleContext.Run(
				nameof(LookPastTriviaTests),
				EmittedCode.Image(Assert.Single(result.Sources).Text),
				assembly =>
				{
					foreach (var (input, accepted) in row.Reads)
						if (EmittedCode.Match(assembly, "Grammar", "TryParseLet", input).IsSuccess != accepted)
							wrong.Add($"{way}: \"{input.Replace("\n", "\\n")}\" {(accepted ? "refused" : "accepted")}");
				});
		}

		Assert.Empty(wrong);
	}

	/// <summary>
	/// A look whose operand can only begin with what the trivia reads up answers the same everywhere, and is told; one
	/// written after <c>~</c>, or whose operand the trivia reads only as part of something longer, is not.
	/// </summary>
	[Theory]
	[InlineData(Unbraced, "Var = Name & ?='\\n'\nLet = Var & Name", true)]
	[InlineData(Braced, "Var = Name & ?='\\n'\nLet = Var & Name", true)]
	[InlineData(Unbraced, "Let = \"let\" & ?![' ' | '\\t'] & Name", true)]
	[InlineData(Unbraced, "Var = Name ~ ?='\\n'\nLet = Var & Name", false)]
	[InlineData(Unbraced, "Kw = \"end\" & ?!['a'..'z']\nLet = Kw & Name", false)]
	[InlineData("{ (Std.Spacing | Std.LineComment(\"//\"))* }", "Let = Name & ?!'/' & Name", false)]
	[InlineData("' '+ | '\\t'*", "Let = Name & ?='\\t' & ' ' & '\\t' & Name", false)]
	public void A_look_that_answers_the_same_everywhere_is_told(string trivia, string rules, bool told)
	{
		var result = GramCompiler.Compile(
			Spaced(trivia, rules),
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance });

		Assert.Equal(told, result.Diagnostics.Any(static one => one.Id == "GRAM4069"));
	}
}
