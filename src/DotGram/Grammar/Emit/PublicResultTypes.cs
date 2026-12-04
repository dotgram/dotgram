using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

static partial class CSharpEmitter
{
	/// <summary>
	/// The rules whose generated types a public signature reaches: the value of a publication declared
	/// public, and, from each type reached, the types of its properties, array and nullable element
	/// types included. A type the host declares a part of may be public by the author's word, and
	/// reaches the types of its properties as well.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A rule's type is public where a caller outside the assembly is handed it and <c>internal</c>
	/// otherwise: a type no public method answers with is the grammar's own business, as a rule no
	/// <c>parse</c> publishes is. A host that hands one out through a member of its own declares a part
	/// of it, <c>public partial class Name { }</c>, which then decides who may see it.
	/// </para>
	/// <para>
	/// Read from the types as they are written, a name at a time, so that a type a grammar spells
	/// itself — <c>Pair[]</c>, <c>List&lt;Pair&gt;</c>, <c>Pair?</c> — reaches the rule's type it names.
	/// A name of another type that happens to be spelled like a rule's type reaches it too: a type made
	/// public that need not be costs nothing a caller can see, and one made internal that a public
	/// signature names does not compile (CS0050).
	/// </para>
	/// </remarks>
	/// <param name="declared">The names of the types the host declares a part of (GramCompilerOptions.TypesDeclared).</param>
	internal static HashSet<RuleSymbol> PublicResultTypes(RecognitionGraph graph, ResultTypes results, IReadOnlyCollection<string> declared)
	{
		var byName = new Dictionary<string, RuleSymbol>(StringComparer.Ordinal);

		foreach (var rule in results.Built)
			byName[results.NameOf(rule)!] = rule;

		var reached = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		void Reach(string type)
		{
			foreach (Match name in TypeName.Matches(type))
				if (byName.TryGetValue(name.Value.TrimStart('@'), out var rule) && reached.Add(rule))
					pending.Push(rule);
		}

		foreach (var name in declared)
			Reach(name);

		foreach (var publication in graph.Publications)
		{
			// One read over segments is published over them as it was declared.
			if (PublishedAccess(publication) != "public")
				continue;

			Reach(results.ValueOf(publication.Rule));

			if (publication.ResultType is { } contract)
				Reach(contract.Name);
		}

		while (pending.Count > 0)
			foreach (var member in graph.Results[pending.Pop()])
				Reach(results.ValueOf(member));

		return reached;
	}

	/// <summary>An identifier in a type as C# writes it, a verbatim one included.</summary>
	static readonly Regex TypeName = new(@"@?[\p{L}_][\p{L}\p{Nd}_]*", RegexOptions.CultureInvariant);
}
