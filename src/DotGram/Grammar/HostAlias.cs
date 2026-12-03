using System;
using System.Collections.Generic;
using System.Text;

using DotGram.Grammar.Parsing;

namespace DotGram.Grammar;

/// <summary>A C# <c>using</c> alias of the grammar's header: <c>@using Name = Target;</c>.</summary>
/// <param name="Name">What the grammar writes where it means the type.</param>
/// <param name="Target">The type as the directive spells it, which is how the generated file spells it too.</param>
readonly record struct HostAlias(string Name, string Target)
{
	/// <summary>The directive as the generated file writes it, without its <c>using</c> and its semicolon.</summary>
	public string Directive
	{
		get
		{
			return Name + " = " + Target;
		}
	}
}

/// <summary>
/// What a C# alias stands for, told once for every stage that asks the host about a type: a type is
/// asked about by what the alias names, never by the alias, so that <c>@R</c> and the type it is an alias
/// of are one type (§7.3).
/// </summary>
static class HostAliases
{
	/// <summary>
	/// Every alias a grammar declares, in the order met, a name once: the first target of a name is its
	/// target, and a later one that differs is the binder's to refuse. Directives are not scoped by the
	/// generated file, which writes all of a grammar's at its head.
	/// </summary>
	public static IReadOnlyList<HostAlias> Of(GrammarFile file)
	{
		var aliases = new List<HostAlias>();

		Collect(file.Usings, file.Decls, aliases);

		return aliases;
	}

	static void Collect(IReadOnlyList<Using> usings, IReadOnlyList<Decl> declarations, List<HostAlias> aliases)
	{
		foreach (var import in usings)
			if (import is { IsHost: true, Alias: { } name } && !aliases.Exists(one => one.Name == name))
				aliases.Add(new HostAlias(name, import.Name));

		foreach (var declaration in declarations)
			if (declaration is Decl.Namespace(_, _, var nested, var inner))
				Collect(nested, inner, aliases);
	}

	/// <summary>
	/// A type's spelling with every alias in it replaced by its target: <c>R</c>, <c>R.Nested</c>,
	/// <c>List&lt;R&gt;</c> and <c>R[]</c>. A name after a dot is a member of what stands before it and is
	/// left alone, as is one an alias is not named by.
	/// </summary>
	public static string Expand(string spelling, IReadOnlyList<HostAlias> aliases)
	{
		if (aliases.Count == 0 || spelling.Length == 0)
			return spelling;

		StringBuilder? text = null;

		for (var i = 0; i < spelling.Length;)
		{
			if (!IsStart(spelling[i]))
			{
				text?.Append(spelling[i]);
				i++;

				continue;
			}

			var end = i + 1;

			while (end < spelling.Length && IsPart(spelling[end]))
				end++;

			var word      = spelling.Substring(i, end - i);
			var qualified = i > 0 && spelling[i - 1] == '.';
			var target    = qualified ? null : Find(word, aliases);

			if (target is not null && text is null)
				text = new StringBuilder(spelling, 0, i, spelling.Length + target.Length);

			text?.Append(target ?? word);

			i = end;
		}

		return text is null ? spelling : text.ToString();
	}

	/// <summary>
	/// The name the host is asked about for <paramref name="spelling"/>, whether the type exists: a generic type
	/// as its definition, <c>List`1</c>, since no host answers for the spelling (<see cref="TypeRef.Definition"/>).
	/// </summary>
	public static string ExistenceOf(string spelling, IReadOnlyList<HostAlias> aliases)
	{
		var expanded = Expand(spelling, aliases);

		if ((object)expanded == spelling)
			return spelling;

		var open = expanded.IndexOf('<');

		if (open < 0)
			return expanded;

		var arguments = 1;
		var depth     = 0;

		for (var i = open; i < expanded.Length; i++)
			switch (expanded[i])
			{
				case '<':
					depth++;
					break;

				case '>':
					depth--;
					break;

				case ',' when depth == 1:
					arguments++;
					break;
			}

		return expanded.Substring(0, open) + "`" + arguments;
	}

	static string? Find(string word, IReadOnlyList<HostAlias> aliases)
	{
		foreach (var alias in aliases)
			if (alias.Name == word)
				return alias.Target;

		return null;
	}

	static bool IsStart(char c)
	{
		return c == '_' || char.IsLetter(c);
	}

	static bool IsPart(char c)
	{
		return c == '_' || char.IsLetterOrDigit(c);
	}
}
