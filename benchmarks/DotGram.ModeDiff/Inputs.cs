using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotGram.ModeDiff;

/// <summary>One text to read: where it comes from, and itself.</summary>
sealed record Input(string ID, string Text);

/// <summary>The texts each subject reads, taken from a checkout.</summary>
static class Inputs
{
	/// <summary>
	/// The ScriptDom corpus cut as DotGram.MessageDiff cuts it: each file whole and as its first 60%, and each statement
	/// likewise.
	/// </summary>
	public static (List<Input> Scripts, List<Input> Statements) Corpus(string root)
	{
		var corpus     = Path.Combine(root, "tests", "Corpus", "ScriptDom");
		var scripts    = new List<Input>();
		var statements = new List<Input>();
		var files      = Directory.GetFiles(corpus, "*.sql", SearchOption.AllDirectories)
			.Select(file => Path.GetRelativePath(corpus, file).Replace('\\', '/'))
			.Order(StringComparer.Ordinal);

		foreach (var file in files)
		{
			var script = File.ReadAllText(Path.Combine(corpus, file));

			foreach (var (cut, text) in Cuts(script))
				scripts.Add(new Input($"{file}#script/{cut}", text));

			var at = 0;

			foreach (var statement in Statements(script))
			{
				at++;

				foreach (var (cut, text) in Cuts(statement))
					statements.Add(new Input($"{file}#{at}/{cut}", text));
			}
		}

		return (scripts, statements);
	}

	/// <summary>The texts of the expression language's record of refusals, its first column read back.</summary>
	public static List<Input> Expressions(string root)
	{
		var lines = File.ReadAllLines(Path.Combine(root, "tests", "DotGram.Tests", "ExpressionLanguage", "ExpressionRefusalTests.txt"));

		return [.. lines.Select(static (line, at) => new Input($"record#{at + 1}", Unquoted(line)))];
	}

	/// <summary>Every string literal of the query language's parse tests that begins a query.</summary>
	public static List<Input> Queries(string root)
	{
		var source = File.ReadAllText(Path.Combine(root, "tests", "DotGram.QueryLanguage.Tests", "ParseTests.cs"));

		return
		[
			.. CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes()
				.OfType<LiteralExpressionSyntax>()
				.Select(static one => one.Token.Value as string)
				.Where(static one => one is not null && one.TrimStart().StartsWith("from", StringComparison.OrdinalIgnoreCase))
				.Distinct(StringComparer.Ordinal)
				.Select(static (one, at) => new Input($"parse-tests#{at + 1}", one!)),
		];
	}

	static string Unquoted(string line)
	{
		var text = new StringBuilder();

		for (var at = 1; at < line.Length && line[at] != '"'; at++)
		{
			if (line[at] != '\\')
			{
				text.Append(line[at]);
				continue;
			}

			at++;
			text.Append(line[at] switch { 'n' => '\n', 'r' => '\r', var other => other });
		}

		return text.ToString();
	}

	static IEnumerable<(string Cut, string Text)> Cuts(string text)
	{
		yield return ("whole", text);
		yield return ("60%", text[..(text.Length * 6 / 10)]);
	}

	static IEnumerable<string> Statements(string script)
	{
		var batch = new StringBuilder();

		foreach (var line in script.Split('\n'))
		{
			var one = line.TrimEnd('\r');

			if (one.TrimStart().StartsWith("--", StringComparison.Ordinal))
				continue;

			if (string.Equals(one.Trim(), "GO", StringComparison.OrdinalIgnoreCase))
			{
				foreach (var statement in Split(batch.ToString()))
					yield return statement;

				batch.Clear();

				continue;
			}

			batch.Append(one).Append('\n');
		}

		foreach (var statement in Split(batch.ToString()))
			yield return statement;

		static IEnumerable<string> Split(string batch)
		{
			foreach (var statement in batch.Split(';'))
				if (statement.Trim() is { Length: > 0 } one)
					yield return one;
		}
	}
}
