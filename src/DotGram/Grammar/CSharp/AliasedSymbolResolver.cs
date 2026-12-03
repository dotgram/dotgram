using System.Collections.Generic;

namespace DotGram.Grammar;

/// <summary>
/// A host that is asked about a type under the name the grammar's aliases give it: the same answers,
/// to the questions spelled with what each alias stands for.
/// </summary>
class AliasedSymbolResolver(ISymbolResolver inner, IReadOnlyList<HostAlias> aliases) : ISymbolResolver
{
	protected ISymbolResolver Inner { get; } = inner;

	string Expand(string type)
	{
		return HostAliases.Expand(type, aliases);
	}

	public bool TypeExists(string qualifiedName)
	{
		return Inner.TypeExists(HostAliases.ExistenceOf(qualifiedName, aliases));
	}

	public bool IsAssignable(string from, string to)
	{
		return Inner.IsAssignable(Expand(from), Expand(to));
	}

	public bool TryResolveConstructors(
		string qualifiedName, out IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
	{
		return Inner.TryResolveConstructors(Expand(qualifiedName), out constructors);
	}

	public bool TryResolveSettableProperties(string qualifiedName, out IReadOnlyList<ObjectMember> properties)
	{
		return Inner.TryResolveSettableProperties(Expand(qualifiedName), out properties);
	}

	public ExternalValueResolution TryResolveExternalValue(string methodName, string? against, out string? valueType)
	{
		return Inner.TryResolveExternalValue(methodName, against is null ? null : Expand(against), out valueType);
	}

	public ExternalMethodResolution ResolveExternalMethod(string methodName, ExternalMethodRole role)
	{
		return Inner.ResolveExternalMethod(methodName, role);
	}

	public bool Rewinds(string qualifiedName)
	{
		return Inner.Rewinds(Expand(qualifiedName));
	}

	public bool IsReferenceType(string qualifiedName)
	{
		return Inner.IsReferenceType(Expand(qualifiedName));
	}

	public bool IsNullable(string qualifiedName)
	{
		return Inner.IsNullable(Expand(qualifiedName));
	}
}

/// <summary>The same where the host also says what a simple name in C# answers to: the usings it is asked beside carry the aliases.</summary>
sealed class AliasedNamesResolver(ISymbolResolver inner, IReadOnlyList<HostAlias> aliases)
	: AliasedSymbolResolver(inner, aliases), ICSharpNames
{
	public bool Answers(string name, IReadOnlyList<string> usings)
	{
		return ((ICSharpNames)Inner).Answers(name, usings);
	}

	public bool AliasRefused(string directive)
	{
		return ((ICSharpNames)Inner).AliasRefused(directive);
	}

	public IReadOnlyCollection<string>? UnboundIn(string expression, IReadOnlyList<string> usings)
	{
		return ((ICSharpNames)Inner).UnboundIn(expression, usings);
	}
}
