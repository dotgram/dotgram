using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// No refusal of a parser over tokens names a kind by its number, nor prints the grammar as written. A token parser
/// reads kinds numbered from one, and a node over kinds printed as written prints each kind as the character its
/// number is — `?!['\u0001'..'³']`, `?='т' &amp; 'Ը'`, `':'` for the fifty-eighth — and an alternative
/// printed whole keeps its captures and its construction, `p: TSqlPredicate => (p)`. Said by name, a kind is a class
/// (`Word`) or a literal the grammar wrote.
/// </summary>
/// <remarks>
/// <para>
/// Every item of every set a refusal of the parser can name is read: for the shipped packages from what the generator
/// wrote into each (FrameworkTextTests.GeneratedSources), for an example compiled here as its project compiles it. An
/// item fails where it holds a construction (`=>`) or begins with a capture's label, or where a character or a string
/// it quotes is no literal of the grammar's text — which a kind printed by its number is not, unless its number happens
/// to be a character the grammar also writes as a literal.
/// </para>
/// <para>
/// A class of characters alone is the lexer's, not the kinds' — over kinds an element is said by the names of the kinds
/// it admits, never as a class — and keeps the characters it was written with, which need not be written so in the
/// grammar (`['\u0080'..'\uFFFF']`): it is not asked.
/// </para>
/// </remarks>
public sealed class RawKindTests
{
	public static TheoryData<string, string, string> Parsers()
	{
		return new TheoryData<string, string, string>
		{
			{ "DotGram.Sql", "TransactSqlParser", "src/DotGram.Sql/TransactSql/TransactSql.gram" },
			{ "DotGram.Sql", "PostgreSqlParser", "src/DotGram.Sql/PostgreSql/PostgreSql.gram" },
			{ "DotGram.Sql", "Sql92Parser", "src/DotGram.Sql/Standard/SqlStandard92.gram" },
			{ "DotGram.Sql", "SqlStandardParser", "src/DotGram.Sql/Standard/SqlStandard.gram" },
			{ "DotGram.ExpressionLanguage", "ExpressionParser", "src/DotGram.ExpressionLanguage/ExpressionParser.cs" },
			{ "DotGram.QueryLanguage", "QlGrammar", "src/DotGram.QueryLanguage/QueryLanguage.gram" },
			{ "", "TokenizedQuery", "examples/DotGram.Examples/Languages/TokenizedQueryExample.cs" },
		};
	}

	[Theory]
	[MemberData(nameof(Parsers))]
	public void A_token_parser_names_no_kind_by_its_number(string package, string parser, string grammarFile)
	{
		var grammar = Grammar(Path.Combine(Root, grammarFile));
		var written = Written(grammar);
		var longest = written.Count == 0 ? 0 : written.Max(static one => one.Length);
		var sources = package.Length > 0
			? FrameworkTextTests.GeneratedSources(FrameworkTextTests.Built("DotGramNewest", package))
				.Where(one => one.Key.EndsWith("." + parser + ".g.cs", StringComparison.Ordinal))
				.Select(static one => one.Value)
				.ToList()
			: Compiled(grammar);

		Assert.NotEmpty(sources);
		Assert.NotEmpty(written);

		var raw   = new List<string>();
		var items = 0;

		foreach (var item in sources.SelectMany(Items))
		{
			items++;

			// A class alone is the lexer's; what begins with a control is the generator's mark of words the author wrote (a
			// rule's own `on fail`, §4) or a guard, never a display.
			if (item.StartsWith('[') && item.EndsWith(']') || item.Length > 0 && item[0] < ' ')
				continue;

			if (item.Contains(" => ", StringComparison.Ordinal) || Labelled.IsMatch(item) || Unwritten(item, written, longest))
				raw.Add(item);
		}

		Assert.True(items > 0);
		Assert.True(raw.Count == 0, string.Join(Environment.NewLine, raw));
	}

	/// <summary>An item that begins with a capture's label: `p: TSqlPredicate`.</summary>
	static readonly Regex Labelled = new(@"^[A-Za-z_][A-Za-z0-9_]*: ");

	/// <summary>
	/// Every item of the sets a parser's refusals name, as the strings they are: the literals of the array the items are
	/// declared in, one to a line, from the line that declares it to the brace that closes it — the engine's items, and
	/// the pool the tables of a reader that says its refusals by the rule read theirs from.
	/// </summary>
	static IEnumerable<string> Items(string text)
	{
		var inside = false;
		var pool   = false;

		foreach (var line in text.Split('\n'))
		{
			var trimmed = line.Trim();

			if (trimmed.Contains("static string[] Pool()", StringComparison.Ordinal))
				pool = true;

			if (trimmed.Contains("string[] Items = new string[]", StringComparison.Ordinal) || pool && trimmed == "return new string[]")
			{
				pool   = false;
				inside = true;

				continue;
			}

			if (inside && trimmed.StartsWith('}'))
				inside = false;

			if (inside && trimmed.StartsWith('"') && trimmed.EndsWith("\",", StringComparison.Ordinal))
				yield return Unescaped(trimmed[1..^2]);
		}
	}

	/// <summary>
	/// Whether an item quotes a character or a string no literal the grammar writes makes up: from each quote on, the
	/// longest quotation whose text the grammar's literals spell, one after another as the grammar's sequences are
	/// merged into one literal (`'b' &amp; 'c'` is printed `"bc"`); a quote where none begins is no literal's.
	/// </summary>
	static bool Unwritten(string item, HashSet<string> written, int longest)
	{
		for (var at = 0; at < item.Length; at++)
		{
			if (item[at] is not ('\'' or '"'))
				continue;

			var matched = -1;

			for (var end = item.Length - 1; end > at && matched < 0; end--)
			{
				if (item[end] != item[at])
					continue;

				var folded = end + 1 < item.Length && item[end + 1] == 'i';
				var text   = item[(at + 1)..end];

				if (item[at] == '\'' && Quote(Unquoted(text)) != item[at..(end + 1)])
					continue;

				if (Spelled(item[at] == '\'' ? Unquoted(text).ToString() : text, written, longest, folded))
					matched = folded ? end + 1 : end;
			}

			if (matched < 0)
				return true;

			at = matched;
		}

		return false;
	}

	/// <summary>The character a single-quoted text is, as <see cref="Quote"/> writes it; NUL where it is none.</summary>
	static char Unquoted(string text)
	{
		return text switch
		{
			@"\n"  => '\n',
			@"\r"  => '\r',
			@"\t"  => '\t',
			@"\'"  => '\'',
			@"\\" => '\\',
			_      => text.Length == 1 ? text[0] : '\0',
		};
	}

	/// <summary>Whether a text is the grammar's literals one after another; in either case where the literal ignores it.</summary>
	static bool Spelled(string text, HashSet<string> written, int longest, bool folded)
	{
		var reached = new bool[text.Length + 1];

		reached[0] = text.Length > 0;

		for (var from = 0; from < text.Length; from++)
			if (reached[from])
				for (var to = from + 1; to <= text.Length && to - from <= longest; to++)
				{
					var piece = text[from..to];

					if (written.Contains(piece) || folded && (written.Contains(piece.ToUpperInvariant()) || written.Contains(piece.ToLowerInvariant())))
						reached[to] = true;
				}

		return reached[text.Length];
	}

	/// <summary>The texts of the literals a grammar writes, in the case written and, where it ignores case, in both.</summary>
	static HashSet<string> Written(string grammar)
	{
		var written = new HashSet<string>(StringComparer.Ordinal);

		for (var at = 0; at < grammar.Length; at++)
		{
			var quote = grammar[at];

			if (quote is not ('\'' or '"'))
				continue;

			var held = new StringBuilder();
			var end  = at + 1;

			while (end < grammar.Length && grammar[end] != quote && grammar[end] != '\n')
				end = grammar[end] == '\\' && end + 1 < grammar.Length ? Escape(grammar, end, held) : Append(held, grammar[end], end);

			if (end >= grammar.Length || grammar[end] != quote || held.Length == 0 || quote == '\'' && held.Length != 1)
				continue;

			var text = held.ToString();

			written.Add(text);

			if (end + 1 < grammar.Length && grammar[end + 1] == 'i')
			{
				written.Add(text.ToUpperInvariant());
				written.Add(text.ToLowerInvariant());
			}

			at = end;
		}

		return written;
	}

	/// <summary>One character between single quotes, as a refusal prints it.</summary>
	static string Quote(char value)
	{
		return value switch
		{
			'\n'  => @"'\n'",
			'\r'  => @"'\r'",
			'\t'  => @"'\t'",
			'\'' => @"'\''",
			'\\' => @"'\\'",
			_     => $"'{value}'",
		};
	}

	static int Append(StringBuilder held, char value, int at)
	{
		held.Append(value);

		return at + 1;
	}

	/// <summary>
	/// The grammar of a file: a <c>.gram</c> file as it is, and in C# the text of the <c>[Gram("""…""")]</c> raw string.
	/// </summary>
	static string Grammar(string path)
	{
		var text = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);

		if (path.EndsWith(".gram", StringComparison.Ordinal))
			return text;

		var open  = text.IndexOf("[Gram(\"\"\"\n", StringComparison.Ordinal);
		var start = open + "[Gram(\"\"\"\n".Length;
		var close = text.IndexOf("\n\t\"\"\"", start, StringComparison.Ordinal);

		Assert.True(open >= 0 && close > start, path + " holds no [Gram(\"\"\"…\"\"\")].");

		return text[start..close];
	}

	/// <summary>An example's parser, compiled as its project compiles it: over tokens.</summary>
	static List<string> Compiled(string grammar)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			Lexical        = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return [.. result.Sources.Select(static one => one.Text)];
	}

	/// <summary>Reads the escape at <paramref name="at"/> into <paramref name="held"/>; where the text goes on after it.</summary>
	static int Escape(string text, int at, StringBuilder held)
	{
		var letter = text[at + 1];

		if (letter is 'u' or 'x')
		{
			var digits = 0;

			while (at + 2 + digits < text.Length && digits < 4 && Uri.IsHexDigit(text[at + 2 + digits]))
				digits++;

			held.Append(digits == 0 ? letter : (char)Convert.ToInt32(text.Substring(at + 2, digits), 16));

			return at + 2 + digits;
		}

		held.Append(letter switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', _ => letter });

		return at + 2;
	}

	/// <summary>A C# string literal's text as the string it is.</summary>
	static string Unescaped(string literal)
	{
		var text = new StringBuilder();

		for (var at = 0; at < literal.Length;)
		{
			if (literal[at] != '\\')
			{
				text.Append(literal[at++]);

				continue;
			}

			at = Escape(literal, at, text);
		}

		return text.ToString();
	}

	static string Root =>
		Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(ThisFile)!)!)!;

	static string ThisFile { get; } = FilePath();

	static string FilePath([CallerFilePath] string path = "")
	{
		return path;
	}
}
