using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.CodeAnalysis;

namespace DotGram.Language;

/// <summary>One grammar a host is built on, as the attributes on its class say.</summary>
/// <param name="Type">The class whose grammar it is.</param>
/// <param name="Attribute">That class's own <c>[Gram]</c>: the reading without a <c>Name</c>.</param>
/// <param name="Name">What the including grammar reaches it under: the includer's <c>Alias</c>, its <c>DefaultAlias</c>, or its class name.</param>
/// <param name="Source">The attribute's argument unresolved — a path or the text — or null where it has none.</param>
/// <param name="Portable">What the class carries in <c>[GramSource]</c>, which crosses an assembly reference.</param>
/// <param name="Placed">
/// Whether the class is of the host's own assembly, not of one it references, however that reference is
/// handed over: an image, or another project's compilation, as a solution hands it to an editor and to the
/// generator the editor runs. The one answer the walk's stop and <see cref="GramIncludes.Choose"/> take.
/// </param>
readonly record struct GramInclude(
	INamedTypeSymbol Type,
	AttributeData    Attribute,
	string           Name,
	string?          Source,
	string?          Portable,
	bool             Placed);

/// <summary>
/// Which grammars a host is built on, and which of a class's attributes is its grammar: the one
/// walk, read by the generator and by the editor alike.
/// </summary>
/// <remarks>
/// <para>
/// By display name and not by symbol: the attribute is emitted into every assembly
/// separately and on purpose, so a base compiled elsewhere carries *its* assembly's
/// <c>DotGram.GramAttribute</c> and the two types are not the same type. What they
/// share is what they are called.
/// </para>
/// <para>
/// A base with no grammar is walked past rather than stopping the walk: a class may
/// sit between two that have one for reasons of its own.
/// </para>
/// <para>
/// Two spellings, and both are walked. A base class is the older one and says less: a
/// class has one base and as many attributes as it likes, and a base carries meaning
/// of its own that a grammar has no use for. <c>[GramInclude(typeof(X))]</c> is the
/// other, it may be written many times, and what it names is walked in turn — a
/// grammar built on a standard built on a library gets all three.
/// </para>
/// <para>
/// Named rather than inherited, cycles become possible, and they are ended rather
/// than reported: a grammar already gathered is not gathered twice, so
/// <c>A</c> naming <c>B</c> naming <c>A</c> splices each of them once, which is what
/// anybody writing it meant. Nothing is lost by not saying so.
/// </para>
/// </remarks>
/// <summary>Where the text an included grammar is compiled with comes from.</summary>
enum IncludedGrammarOrigin
{
	/// <summary>Nowhere: the include is reported, and what it would have given is missing.</summary>
	None,

	/// <summary>What the class carries: the <c>[GramSource]</c> on it, written by hand or by the generator of its assembly.</summary>
	Carried,

	/// <summary>The class's own reading of it: an inline grammar, or the one file of the including project its source names.</summary>
	Resolved,
}

static class GramIncludes
{
	/// <summary>
	/// Which text an included grammar is compiled with: the order the generator looks in, and the one
	/// the editors take too, so that what they show is what the build compiles.
	/// </summary>
	/// <remarks>
	/// A class of a referenced assembly that carries a grammar is compiled with that: it is the grammar
	/// the assembly was compiled from, and a file of the same name here is somebody else's. Otherwise
	/// the class's own reading is resolved here — its inline grammar, or the including project's file —
	/// and what it carries is the fallback. Carried text that is empty is none.
	/// </remarks>
	/// <param name="placed">Whether the class is in the including compilation's source, not a referenced assembly's.</param>
	/// <param name="carried">What the class carries; null or empty where it carries nothing.</param>
	/// <param name="resolve">Resolves the class's own reading, and says whether it found one; asked only where it is the choice.</param>
	public static IncludedGrammarOrigin Choose(bool placed, string? carried, Func<bool> resolve)
	{
		if (CarriesIncludes(placed, carried))
			return IncludedGrammarOrigin.Carried;

		if (resolve())
			return IncludedGrammarOrigin.Resolved;

		return carried is { Length: > 0 } ? IncludedGrammarOrigin.Carried : IncludedGrammarOrigin.None;
	}

	/// <summary>
	/// Whether an included grammar is compiled with what its class carries, as a referenced assembly
	/// compiled it: its own text with what it includes already spliced on, under the names it gave them.
	/// The walk does not go on into what such a grammar includes, which would splice that a second time
	/// beside it, where one of the two copies could never be reached. The first choice of
	/// <see cref="Choose"/>, and the one rule the generator and the editors stop the walk by.
	/// </summary>
	/// <param name="placed">Whether the class is in the including compilation's source, not a referenced assembly's.</param>
	/// <param name="carried">What the class carries; null or empty where it carries nothing.</param>
	public static bool CarriesIncludes(bool placed, string? carried)
	{
		return !placed && carried is { Length: > 0 };
	}

	public const string GramFileExtension    = ".gram";
	public const string GramAttribute        = "DotGram.GramAttribute";
	public const string GramIncludeAttribute = "DotGram.GramIncludeAttribute";
	public const string GramSourceAttribute  = "DotGram.GramSourceAttribute";

	/// <summary>The named argument of <c>[Gram]</c> that says what an includer calls the grammar where it says nothing.</summary>
	public const string DefaultAliasArgument = "DefaultAlias";

	/// <summary>The named argument of <c>[GramInclude]</c> that says what the includer calls the grammar.</summary>
	public const string AliasArgument = "Alias";

	/// <summary>The named argument of a reading that names the nested class it is compiled into.</summary>
	public const string NameArgument = "Name";

	/// <summary>Every grammar <paramref name="type"/> is built on, nearest first, as the generator compiles it.</summary>
	/// <param name="visited">
	/// Told every class the walk passes, with a grammar or without one: what a change to any
	/// of them can alter.
	/// </param>
	/// <remarks>
	/// A class of a referenced assembly that carries its grammar is not walked past
	/// (<see cref="CarriesIncludes"/>). The editors walk with <see cref="Walker"/>, deciding that by the
	/// text they choose for each include.
	/// </remarks>
	public static IReadOnlyList<GramInclude> Walk(INamedTypeSymbol type, Action<INamedTypeSymbol>? visited = null)
	{
		var walker   = new Walker(type, visited, rebind: null);
		var included = new List<GramInclude>();

		while (walker.MoveNext(out var include))
		{
			included.Add(include);

			if (!CarriesIncludes(include.Placed, include.Portable))
				walker.Enter();
		}

		return included;
	}

	/// <summary>
	/// The walk of a host's includes one grammar at a time, for a caller that says after each whether
	/// to go on into what it includes: not where the text it is compiled with carries those already
	/// (<see cref="CarriesIncludes"/>). A class without a grammar of its own is walked past.
	/// </summary>
	/// <remarks>
	/// The host's bases are its first includes, nearest first. A base not gone on into ends them: a
	/// class carries its grammar with its own bases' spliced on, as it carries what it includes.
	/// </remarks>
	public sealed class Walker
	{
		readonly IAssemblySymbol?                                     _assembly;
		readonly HashSet<string>                                      _seen;
		readonly Queue<(INamedTypeSymbol Type, string? As, bool Base)> _pending = new();
		readonly Action<INamedTypeSymbol>?                            _visited;
		readonly Func<INamedTypeSymbol, INamedTypeSymbol>?            _rebind;

		INamedTypeSymbol? _current;
		bool              _currentIsBase;
		bool              _basesEnded;

		/// <param name="type">The host whose includes are walked.</param>
		/// <param name="visited">
		/// Told every class the walk passes, with a grammar or without one: what a change to any
		/// of them can alter.
		/// </param>
		/// <param name="rebind">
		/// The class as the compilation that declares it has it, where that is another than the one asked:
		/// an editor's solution hands a project another project's classes as that project's compilation is
		/// referenced, and what such a class's attributes name resolves in its own. The generator reads its
		/// references' metadata and passes none.
		/// </param>
		public Walker(
			INamedTypeSymbol type,
			Action<INamedTypeSymbol>? visited,
			Func<INamedTypeSymbol, INamedTypeSymbol>? rebind)
		{
			_assembly = type.ContainingAssembly;
			_seen     = new HashSet<string>(StringComparer.Ordinal) { Key(type) };
			_visited  = visited;
			_rebind   = rebind;

			for (var above = type.BaseType; above is not null; above = above.BaseType)
				_pending.Enqueue((above, null, true));

			foreach (var (named, alias) in Named(type))
				_pending.Enqueue((named, alias, false));
		}

		/// <summary>The next grammar the host is built on; false where there is none.</summary>
		public bool MoveNext(out GramInclude include)
		{
			// The base given last and not gone on into carries the bases above it.
			if (_current is not null && _currentIsBase)
				_basesEnded = true;

			_current = null;

			while (_pending.Count > 0)
			{
				var (above, called, isBase) = _pending.Dequeue();
				var declared = _rebind?.Invoke(above) ?? above;

				if (isBase && _basesEnded)
					continue;

				if (!_seen.Add(Key(above)))
					continue;

				_visited?.Invoke(above);

				// The one compiled into the base class itself where there are several: a
				// grammar including another names a class, and what that class publishes
				// under a scope of its own is that scope's, not the class's.
				var attribute = Primary(declared);

				if (attribute is null)
				{
					foreach (var (named, alias) in Named(declared))
						_pending.Enqueue((named, alias, false));

					continue;
				}

				// What the includer calls it wins over what the includee calls itself: the
				// name a grammar is reached under inside yours is your business.
				var under = called ?? Named(attribute, DefaultAliasArgument);

				_current       = declared;
				_currentIsBase = isBase;
				include        = new GramInclude(
					above,
					attribute,
					under ?? above.Name,
					Source(attribute),

					// What the class itself says its grammar is, which travels with the
					// assembly when the file does not.
					declared
						.GetAttributes()
						.FirstOrDefault(static candidate =>
							candidate.AttributeClass?.ToDisplayString() == GramSourceAttribute)
						?.ConstructorArguments.FirstOrDefault().Value as string,

					// By the assembly and not by the syntax: a class of another project of a solution has
					// syntax, and is that project's all the same.
					SymbolEqualityComparer.Default.Equals(above.ContainingAssembly, _assembly));

				return true;
			}

			include = default;

			return false;
		}

		/// <summary>Goes on into what the grammar <see cref="MoveNext"/> gave last includes.</summary>
		public void Enter()
		{
			if (_current is null)
				throw new InvalidOperationException("Nothing to enter: MoveNext gave no grammar.");

			foreach (var (named, alias) in Named(_current))
				_pending.Enqueue((named, alias, false));

			_current = null;
		}
	}

	/// <summary>
	/// What tells two classes the walk passes apart: the name as written — <c>Lib&lt;int&gt;</c> and
	/// <c>Lib&lt;string&gt;</c> are two — and the assembly, so that a class of a referenced assembly
	/// never stands for this compilation's class of the same name.
	/// </summary>
	static string Key(INamedTypeSymbol type)
	{
		return (type.ContainingAssembly?.Identity.ToString() ?? "") + "|" + type.ToDisplayString();
	}

	/// <summary>Every <c>[Gram]</c> on a class: its own reading, or one that names a nested class.</summary>
	public static IEnumerable<AttributeData> Grams(ISymbol type)
	{
		return type.GetAttributes().Where(static candidate =>
			candidate.AttributeClass?.ToDisplayString() == GramAttribute);
	}

	/// <summary>The class's own <c>[Gram]</c>, the one without a <c>Name</c>; null where every one has one.</summary>
	public static AttributeData? Primary(ISymbol type)
	{
		return Grams(type).FirstOrDefault(static candidate =>
			candidate.NamedArguments.All(static named => named.Key is not NameArgument));
	}

	/// <summary>A string named argument; null where it was not written.</summary>
	public static string? Named(AttributeData attribute, string name)
	{
		return attribute.NamedArguments.FirstOrDefault(argument => argument.Key == name).Value.Value as string;
	}

	/// <summary>The attribute's argument — a path or the grammar itself — or null where it has none.</summary>
	public static string? Source(AttributeData attribute)
	{
		return attribute.ConstructorArguments.Length == 1
			? attribute.ConstructorArguments[0].Value as string
			: null;
	}

	/// <summary>
	/// The file an include's attribute names where it names one: its argument, or with none
	/// the file named after the class's innermost name.
	/// </summary>
	public static string Wanted(GramInclude include)
	{
		var name = include.Type.ToDisplayString();
		var dot  = name.LastIndexOf('.');

		return include.Source ?? (dot < 0 ? name : name.Substring(dot + 1)) + GramFileExtension;
	}

	/// <summary>
	/// The file a host's own grammar is looked for under when its <c>[Gram]</c> names none: the innermost
	/// class's name without its type parameters — <c>Parser&lt;T&gt;</c> reads <c>Parser.gram</c>. The
	/// generator's, and the editors' where they read a grammar as another project's generator would.
	/// </summary>
	/// <param name="className">The class's name as the generator writes it: its namespace, the classes around it, its type parameters.</param>
	public static string HostSimpleName(string className)
	{
		// The innermost class first, then its type parameters: a type parameter list never contains a
		// dot, but a nested name does.
		var name = className;
		var dot  = name.LastIndexOf('.');

		if (dot >= 0)
			name = name.Substring(dot + 1);

		var angle = name.IndexOf('<');

		return angle < 0 ? name : name.Substring(0, angle);
	}

	/// <summary>The default file of a host's own grammar: <see cref="HostSimpleName"/> and <c>.gram</c>.</summary>
	public static string HostFileName(string className)
	{
		return HostSimpleName(className) + GramFileExtension;
	}

	/// <summary>A single line ending in <c>.gram</c> is a path; anything else is the grammar itself.</summary>
	public static bool IsPath(string source)
	{
		return source.EndsWith(GramFileExtension, StringComparison.OrdinalIgnoreCase) &&
		source.IndexOf('\n') < 0 &&
		source.IndexOf('\r') < 0;
	}

	/// <summary>
	/// A file matches a wanted path when it ends with it on a separator boundary — the
	/// attribute names a path relative to the project, and what reaches us is absolute.
	/// </summary>
	public static bool Matches(string filePath, string wanted)
	{
		var normalized = wanted.Replace('/', '\\');

		if (!filePath.Replace('/', '\\').EndsWith(normalized, StringComparison.OrdinalIgnoreCase))
			return false;

		var boundary = filePath.Length - normalized.Length - 1;

		return boundary < 0 || filePath[boundary] is '\\' or '/';
	}

	/// <summary>What a class names with <c>[GramInclude]</c>, in the order it wrote them.</summary>
	static IEnumerable<(INamedTypeSymbol Type, string? As)> Named(INamedTypeSymbol of)
	{
		foreach (var attribute in of.GetAttributes())
			if (attribute.AttributeClass?.ToDisplayString() == GramIncludeAttribute &&
				attribute.ConstructorArguments is [{ Value: INamedTypeSymbol grammar }])
			{
				yield return (
					grammar,
					Named(attribute, AliasArgument));
			}
	}
}
