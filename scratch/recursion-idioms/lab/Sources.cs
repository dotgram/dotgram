using System.Text.RegularExpressions;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lab;

/// <summary>One grammar text and where it came from.</summary>
sealed record Source(string Bucket, string Name, string Text, bool Lexical = false, string? Host = null);

/// <summary>Every grammar the census reads: shipped, examples, external user grammars, docs, tests, and the synthetic harness set.</summary>
static class Sources
{
	static readonly CSharpParseOptions Parse = new(LanguageVersion.Latest);

	static readonly Regex Fence    = new("```dotgram\\r?\\n(.*?)```", RegexOptions.Singleline);
	static readonly Regex RawGram  = new("\\[(?:DotGram\\.)?Gram\\(\\s*\"\"\"\\r?\\n(.*?)\\r?\\n\\s*\"\"\"", RegexOptions.Singleline);

	public static IEnumerable<Source> All(string repo, bool tests = true, bool harness = true)
	{
		// Shipped: the packages under src, but not the generator's own folder (its Std.gram is spliced onto every grammar).
		foreach (var one in GramFiles(Path.Combine(repo, "src"), "shipped", repo))
			if (!one.Name.Contains("src/DotGram/Grammar/"))
				yield return one;

		foreach (var one in Attributes(Path.Combine(repo, "src"), "shipped", repo))
			yield return one;

		foreach (var one in Attributes(Path.Combine(repo, "examples"), "examples", repo))
			yield return one;

		foreach (var (dir, name) in new[]
		{
			("/work/repos/SchematicFormula/src", "SchematicFormula"),
			("/work/repos/AspectGenerator/Source/FilterV2", "FilterV2"),
			("/work/repos/engineering-lab/src/Lab.Jq", "Lab.Jq"),
		})
		{
			if (!Directory.Exists(dir))
				continue;

			foreach (var one in GramFiles(dir, "external", Path.GetDirectoryName(dir)!))
				yield return one;

			foreach (var one in Attributes(dir, "external", Path.GetDirectoryName(dir)!))
				yield return one;
		}

		// Docs: the fences of every page, the READMEs and the skills; and the [Gram("""…""")] a csharp fence shows.
		var pages = Directory.EnumerateFiles(Path.Combine(repo, "docs"), "*.md", SearchOption.AllDirectories)
			.Concat(Directory.EnumerateFiles(Path.Combine(repo, "src"), "*.md", SearchOption.AllDirectories))
			.Concat([Path.Combine(repo, "README.md")])
			.Where(static p => !p.Contains("/.build/") && !p.Contains("/obj/") && !p.Contains("/bin/") && !p.Contains("/docs/internal/next.md"))
			.OrderBy(static p => p, StringComparer.Ordinal);

		foreach (var page in pages)
		{
			var text  = File.ReadAllText(page);
			var count = 0;

			foreach (Match m in Fence.Matches(text))
				yield return new Source("docs", Rel(page, repo) + "#" + count++, m.Groups[1].Value);

			foreach (Match m in RawGram.Matches(text))
				yield return new Source("docs", Rel(page, repo) + "#gram" + count++, Unindent(m.Groups[1].Value));
		}

		if (tests)
		{
			foreach (var one in GramFiles(Path.Combine(repo, "tests"), "tests", repo))
				yield return one;

			foreach (var one in Literals(Path.Combine(repo, "tests"), "tests", repo))
				yield return one;
		}

		if (harness)
			foreach (var one in Harness(repo))
				yield return one;
	}

	static string Rel(string path, string root)
	{
		return Path.GetRelativePath(root, path).Replace('\\', '/');
	}

	static bool Skipped(string path)
	{
		return path.Contains("/.build/") || path.Contains("/obj/") || path.Contains("/bin/") || path.Contains("/node_modules/");
	}

	static IEnumerable<Source> GramFiles(string dir, string bucket, string root)
	{
		foreach (var file in Directory.EnumerateFiles(dir, "*.gram", SearchOption.AllDirectories).OrderBy(static p => p, StringComparer.Ordinal))
			if (!Skipped(file))
				yield return new Source(bucket, Rel(file, root), File.ReadAllText(file));
	}

	/// <summary>The grammars written into a <c>[Gram("""…""")]</c> attribute.</summary>
	static IEnumerable<Source> Attributes(string dir, string bucket, string root)
	{
		foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).OrderBy(static p => p, StringComparer.Ordinal))
		{
			if (Skipped(file))
				continue;

			var text = File.ReadAllText(file);

			if (!text.Contains("Gram(", StringComparison.Ordinal))
				continue;

			var tree  = CSharpSyntaxTree.ParseText(text, Parse);
			var count = 0;

			foreach (var attribute in tree.GetRoot().DescendantNodes().OfType<AttributeSyntax>())
			{
				var name = attribute.Name.ToString();

				if (name is not ("Gram" or "DotGram.Gram" or "GramAttribute"))
					continue;

				if (attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression is not LiteralExpressionSyntax literal ||
					!literal.IsKind(SyntaxKind.StringLiteralExpression))
					continue;

				var value   = literal.Token.ValueText;
				var lexical = attribute.ArgumentList.Arguments.Any(static a => a.NameEquals?.Name.Identifier.Text == "Lexical" && a.Expression.ToString() == "true");
				var host    = HostOf(attribute);

				// A single-line value ending in .gram is a path: the file is read as a file too, and here for its host.
				if (!value.Contains('\n') && value.EndsWith(".gram", StringComparison.Ordinal))
				{
					var path = Path.Combine(Path.GetDirectoryName(file)!, value);

					if (File.Exists(path))
						yield return new Source(bucket, Rel(file, root) + "#" + count++ + ":" + value, File.ReadAllText(path), lexical, host);

					continue;
				}

				yield return new Source(bucket, Rel(file, root) + "#" + count++, value, lexical, host);
			}
		}
	}

	/// <summary>The class an attribute is written on, as the runtime names it.</summary>
	static string? HostOf(AttributeSyntax attribute)
	{
		if (attribute.Parent?.Parent is not TypeDeclarationSyntax type)
			return null;

		var name = type.Identifier.Text;

		for (var parent = type.Parent; parent is not null; parent = parent.Parent)
		{
			switch (parent)
			{
				case TypeDeclarationSyntax outer:
					name = outer.Identifier.Text + "+" + name;
					break;

				case BaseNamespaceDeclarationSyntax space:
					name = space.Name + "." + name;
					break;
			}
		}

		return name;
	}

	/// <summary>Every string literal of a folder's C# that reads as a grammar (decided by the caller, who compiles it).</summary>
	static IEnumerable<Source> Literals(string dir, string bucket, string root)
	{
		foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).OrderBy(static p => p, StringComparer.Ordinal))
		{
			if (Skipped(file) || file.Contains("/Snapshots/") || file.EndsWith(".g.cs", StringComparison.Ordinal))
				continue;

			var text = File.ReadAllText(file);
			var tree = CSharpSyntaxTree.ParseText(text, Parse);
			var count = 0;

			foreach (var literal in tree.GetRoot().DescendantNodes().OfType<LiteralExpressionSyntax>())
			{
				if (!literal.IsKind(SyntaxKind.StringLiteralExpression))
					continue;

				var value = literal.Token.ValueText;

				// A grammar declares a rule: a name, an optional type, and '='.
				if (value.Length < 8 || !value.Contains('=') || !LooksLikeRule.IsMatch(value))
					continue;

				yield return new Source(bucket, Rel(file, root) + "#" + count++, value);
			}
		}
	}

	static readonly Regex LooksLikeRule = new(@"(^|\n)\s*[A-Za-z_][A-Za-z0-9_]*(\([^)\n]*\))?\??\s*(:\s*[^=\n]+)?=[^>=]", RegexOptions.Compiled);

	static string Unindent(string text)
	{
		var lines  = text.Replace("\r\n", "\n").Split('\n');
		var indent = lines.Where(static l => l.Trim().Length > 0).Select(static l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();

		return string.Join("\n", lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()));
	}

	/// <summary>
	/// The synthetic grammars of the reentry harness, as the 3,904-grammar census enumerated them (the wide grid): read off
	/// the test's own arrays, so that they are the same texts.
	/// </summary>
	static IEnumerable<Source> Harness(string repo)
	{
		var file = Path.Combine(repo, "tests", "DotGram.Tests", "ReentryHarnessTests.cs");

		if (!File.Exists(file))
			yield break;

		var root   = CSharpSyntaxTree.ParseText(File.ReadAllText(file), Parse).GetRoot();
		var consts = new Dictionary<string, string>();

		foreach (var field in root.DescendantNodes().OfType<FieldDeclarationSyntax>())
			foreach (var variable in field.Declaration.Variables)
				if (field.Modifiers.Any(static m => m.IsKind(SyntaxKind.ConstKeyword)) && variable.Initializer?.Value is { } value && Text(value, consts) is { } text)
					consts[variable.Identifier.Text] = text;

		string[] Array(string name)
		{
			foreach (var field in root.DescendantNodes().OfType<FieldDeclarationSyntax>())
				foreach (var variable in field.Declaration.Variables)
					if (variable.Identifier.Text == name && variable.Initializer?.Value is { } value)
						return [.. Elements(value).Select(e => Text(e, consts)).Where(static t => t is not null)!];

			return [];
		}

		var named   = Array("Named");
		var shapes  = Array("Shapes");
		var written = Array("Written");
		var bases   = Array("Bases");
		var valued  = consts.GetValueOrDefault("ValuedTop", "T = A");

		var n = 0;

		foreach (var one in named)
			yield return new Source("harness", "named#" + n++, one + "\nparse T");

		// The wide grid, as the census ran it.
		string[] recognizers = ["@Still", "@Half", "@OnB"];
		string[] segments    = ["'b'", "'b'?", "('b')*", "'b' & 'b'?"];
		string[] tops        = ["T = A", "T = A & 'c'", "T = A & A & 'c'", valued];

		n = 0;

		foreach (var shape in shapes)
			foreach (var recognizer in recognizers)
				foreach (var basis in bases)
					foreach (var segment in segments)
						foreach (var top in tops)
							yield return new Source("harness", "enumerated#" + n++, top + "\n" + shape.Replace("{R}", recognizer).Replace("{B}", basis).Replace("{S}", segment) + "\nparse T");

		string[] wbases    = ["'a'", "'a'+", "'a'?"];
		string[] wsegments = ["'b'", "'b'?", "'b' & 'b'?", "('b')*"];
		string[] wtops     = ["T = A & 'c'", "T = A & 'b' & 'c' | A & 'c'", "T = A"];

		n = 0;

		foreach (var shape in written)
			foreach (var recognizer in recognizers)
				foreach (var basis in wbases)
					foreach (var segment in wsegments)
						foreach (var top in wtops)
							yield return new Source("harness", "written#" + n++,
								(shape.Contains("context", StringComparison.Ordinal) ? "context : @Ctx\n" : "") + top + "\n" +
								shape.Replace("{R}", recognizer).Replace("{B}", basis).Replace("{S}", segment) + "\nparse T");
	}

	static IEnumerable<ExpressionSyntax> Elements(ExpressionSyntax value)
	{
		return value switch
		{
			CollectionExpressionSyntax collection => collection.Elements.OfType<ExpressionElementSyntax>().Select(static e => e.Expression),
			ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
			ArrayCreationExpressionSyntax array when array.Initializer is { } initializer => initializer.Expressions,
			_ => [],
		};
	}

	static string? Text(ExpressionSyntax expression, Dictionary<string, string> consts)
	{
		switch (expression)
		{
			case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
				return literal.Token.ValueText;

			case IdentifierNameSyntax name:
				return consts.GetValueOrDefault(name.Identifier.Text);

			case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression):
				return Text(binary.Left, consts) is { } left && Text(binary.Right, consts) is { } right ? left + right : null;

			case ParenthesizedExpressionSyntax parenthesized:
				return Text(parenthesized.Expression, consts);

			default:
				return null;
		}
	}
}
