using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LayoutDsl;

/// <summary>
/// What a build-time check of a layout in C# would do, done on one file with Roslyn's syntax alone:
/// find the literals that hold a layout, compile each, and say that every name in the picture is a
/// field, property or local in scope, with each message on the character of the C# file it is about.
/// </summary>
/// <remarks>
/// A literal holds a layout when it is assigned to a member named <c>Layout</c> or initializes a
/// field or property marked <c>[StringSyntax("layout")]</c>. A real analyzer would ask the semantic
/// model for the property's attribute instead of its name, and for members of base types too.
/// </remarks>
public static class CSharpCheck
{
	public sealed record Found(string Title, LayoutDocument Document, Dictionary<string, string> Members, List<string> Messages);

	public static List<Found> Check(string path, string code)
	{
		var tree  = CSharpSyntaxTree.ParseText(code, path: path);
		var found = new List<Found>();
		var text  = tree.GetText();

		foreach (var literal in tree.GetRoot().DescendantNodes().OfType<LiteralExpressionSyntax>())
		{
			if (!literal.IsKind(SyntaxKind.StringLiteralExpression) || !HoldsLayout(literal))
				continue;

			var token    = literal.Token;
			var map      = Map(token);
			var document = Compiler.Compile(token.ValueText);
			var members  = InScope(literal);
			var messages = new List<string>();
			var type     = literal.Ancestors().OfType<TypeDeclarationSyntax>().First();

			string Where(int offset)
			{
				var position = map is not null && offset >= 0 && offset < map.Length ? map[offset] : token.SpanStart;
				var line     = text.Lines.GetLinePosition(position);

				return $"{path}({line.Line + 1},{line.Character + 1})";
			}

			foreach (var diagnostic in document.Diagnostics.Where(d => d.Code != "LX0040"))
				messages.Add($"{Where(diagnostic.Offset)}: {(diagnostic.Severity == Severity.Error ? "error" : "warning")} {diagnostic.Code}: {diagnostic.Message}");

			foreach (var cell in document.Layouts.SelectMany(l => l.Cells).Where(c => c.Id is not null))
			{
				var id = cell.Id!;

				if (members.ContainsKey(id) || document.Definitions.ContainsKey(id) || document.Layouts.Any(l => l.Name == id))
					continue;

				var near = members.Keys.Where(m => Distance(m, id) <= 2).OrderBy(m => Distance(m, id)).FirstOrDefault();

				messages.Add($"{Where(cell.Offset)}: error LX0101: `{id}` is not a field, property or local of `{type.Identifier.Text}`{(near is null ? "" : $"; did you mean `{near}`?")}");
			}

			found.Add(new($"{type.Identifier.Text} line {text.Lines.GetLinePosition(token.SpanStart).Line + 1}", document, members, messages));
		}

		return found;
	}

	static bool HoldsLayout(LiteralExpressionSyntax literal)
	{
		if (literal.Parent is AssignmentExpressionSyntax assignment && assignment.Right == literal)
		{
			var name = assignment.Left switch
			{
				MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
				IdentifierNameSyntax identifier     => identifier.Identifier.Text,
				_                                   => null,
			};

			return name == "Layout";
		}

		if (literal.Parent is EqualsValueClauseSyntax equals)
		{
			var lists = equals.Parent switch
			{
				PropertyDeclarationSyntax property                                     => property.AttributeLists,
				VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax field } => field.AttributeLists,
				_                                                                      => default,
			};

			return lists.SelectMany(l => l.Attributes).Any(a =>
				a.Name.ToString() is "StringSyntax" or "StringSyntaxAttribute" &&
				a.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax { Token.ValueText: "layout" });
		}

		return false;
	}

	/// <summary>Fields and properties of the enclosing type, and locals and parameters of the enclosing member, with their types.</summary>
	static Dictionary<string, string> InScope(SyntaxNode node)
	{
		var members = new Dictionary<string, string>(StringComparer.Ordinal);
		var type    = node.Ancestors().OfType<TypeDeclarationSyntax>().First();

		foreach (var field in type.Members.OfType<FieldDeclarationSyntax>())
		{
			foreach (var variable in field.Declaration.Variables)
				members[variable.Identifier.Text] = field.Declaration.Type.ToString();
		}

		foreach (var property in type.Members.OfType<PropertyDeclarationSyntax>())
			members[property.Identifier.Text] = property.Type.ToString();

		if (node.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault() is { } method)
		{
			foreach (var parameter in method.ParameterList.Parameters)
				members[parameter.Identifier.Text] = parameter.Type?.ToString() ?? "";

			foreach (var local in method.DescendantNodes().OfType<LocalDeclarationStatementSyntax>())
			{
				foreach (var variable in local.Declaration.Variables)
					members[variable.Identifier.Text] = local.Declaration.Type.ToString();
			}
		}

		return members;
	}

	/// <summary>
	/// For each character of the literal's value, its position in the file: a raw literal loses the
	/// indentation of its closing quotes on every line, a quoted one only its opening quote.
	/// Null where the value has escapes that make the mapping more than an offset.
	/// </summary>
	static int[]? Map(SyntaxToken token)
	{
		var source = token.Text;
		var value  = token.ValueText;
		var map    = new List<int>();

		if (token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken))
		{
			var lines       = source.Split('\n');
			var indentation = lines[^1].Length - lines[^1].TrimStart().Length;
			var position    = token.SpanStart + lines[0].Length + 1;

			for (var i = 1; i < lines.Length - 1; i++)
			{
				var line = lines[i].TrimEnd('\r');
				var skip = Math.Min(indentation, line.Length);

				for (var j = skip; j < line.Length; j++)
					map.Add(position + j);

				// The value keeps the file's line break, one character or two.
				if (i < lines.Length - 2)
				{
					for (var j = line.Length; j < lines[i].Length + 1; j++)
						map.Add(position + j);
				}

				position += lines[i].Length + 1;
			}
		}
		else if (!source.Contains('\\', StringComparison.Ordinal) && source.StartsWith('"'))
		{
			for (var i = 0; i < value.Length; i++)
				map.Add(token.SpanStart + 1 + i);
		}
		else
		{
			return null;
		}

		map.Add(map.Count > 0 ? map[^1] + 1 : token.SpanStart);

		return map.Count == value.Length + 1 ? [.. map] : null;
	}

	static int Distance(string a, string b)
	{
		var d = new int[a.Length + 1, b.Length + 1];

		for (var i = 0; i <= a.Length; i++)
			d[i, 0] = i;

		for (var j = 0; j <= b.Length; j++)
			d[0, j] = j;

		for (var i = 1; i <= a.Length; i++)
		{
			for (var j = 1; j <= b.Length; j++)
				d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
		}

		return d[a.Length, b.Length];
	}
}
