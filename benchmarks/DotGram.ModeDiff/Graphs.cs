using System;
using System.IO;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotGram.ModeDiff;

/// <summary>
/// The graph of a host's grammar for the model, as the tests build it: read, bound and normalized from the grammar's
/// text. Each call makes a graph of its own, so that the model, which keeps what it works out beside a graph
/// unguarded, can be asked on several threads at once.
/// </summary>
static class Graphs
{
	public static RecognitionGraph Built(string text)
	{
		var parsed = GramCompiler.Read(text, RoslynCSharpScanner.Instance);
		var model  = GrammarBinder.Bind(parsed.File, null, text.Length);

		return GrammarNormalizer.Normalize(model, scanner: RoslynCSharpScanner.Instance);
	}

	/// <summary>The text of the grammar the <c>[Gram]</c> attribute of <paramref name="host"/> names or writes.</summary>
	public static string Text(string root, string directory, string host)
	{
		var project = Path.Combine(root, directory);
		var name    = host[(host.LastIndexOf('.') + 1)..];

		foreach (var path in Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
		{
			var attribute = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot().DescendantNodes()
				.OfType<ClassDeclarationSyntax>()
				.Where(one => one.Identifier.ValueText == name)
				.SelectMany(static one => one.AttributeLists)
				.SelectMany(static one => one.Attributes)
				.FirstOrDefault(static one => one.Name.ToString() == "Gram");

			if (attribute?.ArgumentList?.Arguments[0].Expression is not LiteralExpressionSyntax literal)
				continue;

			var written = literal.Token.ValueText;

			return written.EndsWith(".gram", StringComparison.Ordinal)
				? File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, written))
				: written;
		}

		throw new InvalidOperationException($"No [Gram] of {host} in {directory}.");
	}
}
