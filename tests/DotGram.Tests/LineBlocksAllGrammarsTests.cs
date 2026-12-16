using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every grammar of the repository read with line blocks off and on: what it compares must be equal for every one,
/// since a grammar that compiles today is never one that binds a block.
/// </summary>
/// <remarks>
/// <para>
/// The grammars a test run forced on (<c>DOTGRAM_TEST_LINE_BLOCKS=1</c>) never reaches: the <c>.gram</c> files and
/// the grammar texts of <c>[Gram("…")]</c> attributes, which the generator compiles when their project is built,
/// where nothing sets the switch. They are collected here from the sources — the files by name, the attributes by a
/// syntax walk over the C# files of <c>src/</c>, <c>examples/</c> and <c>tests/</c> — and read both ways in process.
/// </para>
/// <para>
/// What is compared grows with the feature: the parser's tree and its diagnostics, and what the binder and the
/// normalizer say of the grammar.
/// </para>
/// </remarks>
public sealed class LineBlocksAllGrammarsTests
{
	[Fact]
	public void Every_grammar_reads_the_same_with_line_blocks_on_and_off()
	{
		var grammars  = Grammars();
		var different = new List<string>();

		foreach (var (where, text) in grammars)
		{
			var off = GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance), lineBlocks: false).ToString();
			var on  = GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance), lineBlocks: true).ToString();

			if (off != on)
				different.Add(where);
		}

		// There were 110 when this was written; far fewer would mean the walk lost its way, and the comparison
		// would pass over nothing.
		Assert.True(grammars.Count >= 100, $"Only {grammars.Count} grammars were collected.");
		Assert.True(different.Count == 0, "Read differently with line blocks on: " + string.Join(", ", different));
	}

	/// <summary>
	/// What the binder and the normalizer say of every grammar, with line blocks off and on: the same, since none of
	/// them binds a block.
	/// </summary>
	[Fact]
	public void Every_grammar_is_bound_and_normalized_the_same_with_line_blocks_on_and_off()
	{
		var grammars  = Grammars();
		var different = new List<string>();

		foreach (var (where, text) in grammars)
			if (Said(text, lineBlocks: false) != Said(text, lineBlocks: true))
				different.Add(where);

		Assert.True(grammars.Count >= 100, $"Only {grammars.Count} grammars were collected.");
		Assert.True(different.Count == 0, "Bound or normalized differently with line blocks on: " + string.Join(", ", different));
	}

	/// <summary>Every diagnostic the binder and the normalizer give a grammar, one to a line.</summary>
	static string Said(string text, bool lineBlocks)
	{
		var language = new CSharpLanguage(PermissiveSymbolResolver.Instance, RoslynCSharpScanner.Instance);
		var parsed   = GramCompiler.Read(language, text, null, null, lineBlocks);
		var model    = GrammarBinder.BindIn(parsed.File, language, text.Length, lineBlocks);
		var graph    = GrammarNormalizer.NormalizeIn(model, language);

		return string.Join(
			"\n",
			model.Diagnostics.Concat(graph.Diagnostics).Concat(graph.WhenSound).Select(static one => one.ToString()));
	}

	/// <summary>
	/// Each grammar with where it was found: a <c>.gram</c> file, or the attribute of a C# file and its line.
	/// </summary>
	static List<(string Where, string Text)> Grammars()
	{
		var grammars = new List<(string Where, string Text)>();

		foreach (var file in Sources("*.gram"))
			grammars.Add((Relative(file), File.ReadAllText(file)));

		foreach (var file in Sources("*.cs"))
		{
			var text = File.ReadAllText(file);

			if (!text.Contains("Gram(", StringComparison.Ordinal))
				continue;

			var root = CSharpSyntaxTree.ParseText(text, path: file).GetRoot();

			foreach (var attribute in root.DescendantNodes().OfType<AttributeSyntax>())
			{
				var name = attribute.Name.ToString();

				if (name is not ("Gram" or "GramAttribute" or "DotGram.Gram" or "DotGram.GramAttribute"))
					continue;

				// The grammar is the first argument, where it is a text and not the name of a file.
				if (attribute.ArgumentList?.Arguments.FirstOrDefault() is not { NameEquals: null, NameColon: null } first ||
					first.Expression is not LiteralExpressionSyntax literal || !literal.IsKind(SyntaxKind.StringLiteralExpression))
					continue;

				var grammar = literal.Token.ValueText;

				if (grammar.EndsWith(".gram", StringComparison.OrdinalIgnoreCase) && !grammar.Contains('\n'))
					continue;

				var line = attribute.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

				grammars.Add(($"{Relative(file)}:{line}", grammar));
			}
		}

		return grammars;
	}

	/// <summary>The files of a pattern under the three source trees, build output left out.</summary>
	static IEnumerable<string> Sources(string pattern)
	{
		foreach (var tree in new[] { "src", "examples", "tests" })
			foreach (var file in Directory.EnumerateFiles(Path.Combine(SourceRoot.Directory, tree), pattern, SearchOption.AllDirectories))
			{
				var path = file.Replace('\\', '/');

				if (!path.Contains("/obj/", StringComparison.Ordinal) && !path.Contains("/bin/", StringComparison.Ordinal))
					yield return file;
			}
	}

	static string Relative(string file)
	{
		return Path.GetRelativePath(SourceRoot.Directory, file).Replace('\\', '/');
	}
}
