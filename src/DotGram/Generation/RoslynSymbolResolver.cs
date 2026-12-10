using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace DotGram.Generation;

/// <summary>
/// Resolves the C# type relationships a grammar cannot know by itself.
/// </summary>
/// <remarks>
/// The only part of compilation that genuinely needs Roslyn, which is why it sits
/// behind <see cref="ISymbolResolver"/> and lives here rather than in the grammar half.
/// </remarks>
/// <param name="host">
/// The metadata name of the class the grammar is attached to, or null when there is none.
/// </param>
/// <param name="statics">
/// The classes of the grammars the host includes, which the generated file imports statically:
/// a rule that came from one of them calls its methods by their simple names.
/// </param>
/// <param name="suffix">
/// The nested class a second reading of the grammar is compiled into, or null for the first: its
/// calls stand in that class, and a name there is looked up from it.
/// </param>
/// <param name="suffixDeclared">Whether the author declared that class, which its head says.</param>
/// <param name="published">
/// The methods the generated class writes for the grammar's publications: where the call stands they
/// hide a method of the same name outside the class.
/// </param>
/// <remarks>The host matters for nested result types declared beside the grammar.</remarks>
sealed class RoslynSymbolResolver(
	Compilation compilation, string? host = null, IReadOnlyList<string>? statics = null, string? suffix = null, bool suffixDeclared = false,
	IReadOnlyList<string>? published = null)
	: ISymbolResolver, ICSharpNames
{
	readonly Compilation           _compilation    = compilation ?? throw new ArgumentNullException(nameof(compilation));
	readonly string?               _host           = host;
	readonly IReadOnlyList<string> _statics        = statics ?? [];
	readonly string?               _suffix         = suffix;
	readonly bool                  _suffixDeclared = suffixDeclared;
	readonly IReadOnlyList<string> _published      = published ?? [];

	readonly Dictionary<string, INamedTypeSymbol?> _types = new(StringComparer.Ordinal);

	readonly Dictionary<string, ITypeSymbol?> _values = new(StringComparer.Ordinal);

	(RoslynSymbolResolver Site, SemanticModel Model, int Position, INamedTypeSymbol Host)? _callSite;

	bool _callSiteMade;

	string? _callSiteText;

	public bool TypeExists(string qualifiedName)
	{
		return TypeNamed(qualifiedName) is not null;
	}

	/// <summary>
	/// Whether a value of one type may be put where the other is expected.
	/// </summary>
	/// <remarks>
	/// Roslyn's own conversion classification, minus the two kinds §4.1 case 2 does not
	/// want: a numeric widening would put an <c>@int</c> rule into a sequence of
	/// <c>@long</c> and a user-defined conversion would run somebody's operator while
	/// matching. What is left is identity, reference and boxing — the operands that
	/// already <i>are</i> the element type, which is why a sequence of <c>@object</c>
	/// takes everything.
	/// </remarks>
	public bool IsAssignable(string from, string to)
	{
		if (string.Equals(from, to, StringComparison.Ordinal))
			return true;

		return ValueTypeNamed(from) is { } source && ValueTypeNamed(to) is { } target && IsAssignableSymbol(source, target);
	}

	/// <summary>
	/// A type by the name a grammar writes, arrays and constructed generics included, looked up once:
	/// a grammar's declared types are each asked about against all the others.
	/// </summary>
	ITypeSymbol? ValueTypeNamed(string name)
	{
		if (_values.TryGetValue(name, out var known))
			return known;

		var resolved = ResolveValueType(name);

		_values.Add(name, resolved);

		return resolved;
	}

	ITypeSymbol? ResolveValueType(string name)
	{
		if (name.StartsWith("global::", StringComparison.Ordinal)) name = name.Substring(8);

		if (name.EndsWith("[]", StringComparison.Ordinal))
			return ValueTypeNamed(name.Substring(0, name.Length - 2)) is { } element
				? _compilation.CreateArrayTypeSymbol(element) : null;

		if (name.IndexOf('<') is var open && open >= 0)
		{
			var syntax  = SyntaxFactory.ParseTypeName(name);
			var generic = syntax as GenericNameSyntax ??
				(syntax as QualifiedNameSyntax)?.Right as GenericNameSyntax;

			if (generic is null)
				return null;

			var arguments = generic.TypeArgumentList.Arguments.Select(arg => ValueTypeNamed(arg.ToString())).ToArray();

			if (arguments.Any(arg => arg is null) || TypeNamed(name.Substring(0, open) + "`" + arguments.Length) is not { } definition)
				return null;

			return definition.Construct(arguments!);
		}
		return TypeNamed(name);
	}

	/// <summary>Whether a value of this type, so annotated, may be nothing: a <c>Nullable&lt;T&gt;</c>, or a class not declared never null.</summary>
	static bool AdmitsNull(ITypeSymbol type, NullableAnnotation annotation)
	{
		return type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
			(type.IsReferenceType && annotation != NullableAnnotation.NotAnnotated);
	}

	/// <summary>Whether a type or a type it derives from declares a <c>required</c> field or property.</summary>
	static bool HasRequiredMembers(INamedTypeSymbol type)
	{
		for (var current = type; current is not null; current = current.BaseType)
			foreach (var member in current.GetMembers())
				if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
					return true;

		return false;
	}

	/// <summary>
	/// What the declared type can be built with, for §7.3's first way of filling one in.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Only the constructors the generated code could actually call: it sits inside the
	/// host class, so a <c>private</c> one of the host's own nested type is as callable as
	/// a public one, and <c>internal</c> is callable when the type is in this assembly.
	/// Roslyn is asked rather than guessed at.
	/// </para>
	/// <para>
	/// Static constructors and those taking a pointer are left out — the first cannot be
	/// called at all and the second cannot be reached from a grammar.
	/// </para>
	/// </remarks>
	public bool TryResolveConstructors(
		string qualifiedName,
		out IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
	{
		constructors = [];

		if (TypeNamed(qualifiedName) is not { } type)
			return false;

		var found    = new List<IReadOnlyList<MethodParameter>>();
		var required = HasRequiredMembers(type);

		foreach (var constructor in type.InstanceConstructors)
		{
			if (constructor.IsStatic || !_compilation.IsSymbolAccessibleWithin(constructor, _compilation.Assembly))
				continue;

			// A type with required members is not made by a constructor alone unless the constructor says
			// it sets them: §7.3 calls one with nothing after it, which C# refuses (CS9035).
			if (required && !constructor.GetAttributes().Any(static attribute =>
					attribute.AttributeClass is { Name: "SetsRequiredMembersAttribute" } attributeClass &&
					attributeClass.ContainingNamespace.ToDisplayString() == "System.Diagnostics.CodeAnalysis"))
				continue;

			var parameters = new List<MethodParameter>(constructor.Parameters.Length);

			foreach (var parameter in constructor.Parameters)
				parameters.Add(new MethodParameter(
					parameter.Name,
					parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
					parameter.IsOptional,

					// Nothing a struct but Nullable<T> can be; a class unless the declaration says it is
					// never null, which a parameter declared outside a nullable context does not.
					AdmitsNull(parameter.Type, parameter.NullableAnnotation),
					parameter.IsParams,
					parameter.Type is IArrayTypeSymbol array && AdmitsNull(array.ElementType, array.ElementNullableAnnotation)));

			found.Add(parameters);
		}

		constructors = found;

		return found.Count > 0;
	}

	/// <summary>
	/// What an object initializer could write on the declared type (§7.3's second way).
	/// </summary>
	/// <remarks>
	/// A property counts when the generated code could set it where it sits — which is
	/// inside the host class, so the host's own private members count as much as public
	/// ones. <c>init</c> and ordinary setters both qualify: an initializer may write
	/// either, and which one the author chose is their design rather than this compiler's
	/// concern.
	/// None on a type an initializer cannot make: one with no constructor callable without
	/// arguments (<see cref="MadeWithoutArguments"/>), where <c>new T { … }</c> would be C#'s error
	/// in the generated file rather than the grammar's on its own line.
	/// </remarks>
	public bool TryResolveSettableProperties(string qualifiedName, out IReadOnlyList<ObjectMember> properties)
	{
		properties = [];

		if (TypeNamed(qualifiedName) is not { } type || !MadeWithoutArguments(type))
			return false;

		var found = new List<ObjectMember>();

		for (var at = type; at is not null; at = at.BaseType)
			foreach (var member in at.GetMembers().OfType<IPropertySymbol>())
			{
				if (member.IsStatic ||
					member.IsIndexer ||
					member.SetMethod is not { } setter ||
					!_compilation.IsSymbolAccessibleWithin(setter, _compilation.Assembly) ||
					found.Any(one => string.Equals(one.Name, member.Name, StringComparison.Ordinal)))
				{
					continue;
				}

				found.Add(new ObjectMember(
					member.Name,
					member.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
					member.IsRequired));
			}

		properties = found;

		return found.Count > 0;
	}

	/// <summary>
	/// Whether <c>new T { … }</c> compiles where the generated code sits: <c>new T()</c> has one
	/// constructor to call there — one of no parameters, or else the only one whose parameters are
	/// all optional or <c>params</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Not an abstract class, an interface or a static class, which nothing makes with <c>new</c>.
	/// A struct has a constructor of no parameters whether it writes one or not; one it writes is
	/// held to where it can be called like any other.
	/// </para>
	/// <para>
	/// Two constructors of optional or <c>params</c> parameters and none of no parameters may leave
	/// <c>new T()</c> ambiguous (CS0121); C#'s tie-breaking between them is not repeated here, and
	/// such a type is taken as one that cannot be made so.
	/// </para>
	/// <para>
	/// The constructors are asked from inside the host where there is one, as the generated code is
	/// written there, and from this assembly otherwise; through the type itself, so that a
	/// <c>protected</c> one counts only where C# would let <c>new</c> call it. Whether a
	/// <c>required</c> member is left unset is not this question: the initializer is held to those
	/// separately.
	/// </para>
	/// </remarks>
	bool MadeWithoutArguments(INamedTypeSymbol type)
	{
		if (type.IsAbstract || type.IsStatic)
			return false;

		var within   = (ISymbol?)(_host is not null ? _compilation.GetTypeByMetadataName(_host) : null) ?? _compilation.Assembly;
		var callable = type.InstanceConstructors
			.Where(constructor =>
				!constructor.IsStatic &&
				constructor.Parameters.All(static parameter => parameter.IsOptional || parameter.IsParams) &&
				_compilation.IsSymbolAccessibleWithin(constructor, within, throughType: type))
			.ToList();

		if (callable.Any(static constructor => constructor.Parameters.Length == 0))
			return true;

		// A struct none of whose constructors takes nothing still has C#'s own.
		if (type.IsValueType && !type.InstanceConstructors.Any(static constructor => constructor.Parameters.Length == 0))
			return true;

		return callable.Count == 1;
	}

	/// <remarks>Arrays, constructed generics and <c>global::</c> spellings included, read as <see cref="IsAssignable"/> reads them.</remarks>
	public bool IsReferenceType(string qualifiedName)
	{
		return ValueTypeNamed(qualifiedName) is { IsReferenceType: true };
	}

	/// <summary>Whether the name is the framework's <c>Nullable&lt;T&gt;</c>, constructed.</summary>
	public bool IsNullable(string qualifiedName)
	{
		return ValueTypeNamed(qualifiedName) is INamedTypeSymbol { IsGenericType: true } named &&
			named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
	}

	/// <summary>Whether a context of this type has a <c>Mark()</c> and a <c>Rollback</c> of what it returns.</summary>
	/// <remarks>
	/// Instance methods, searched through the base types, and callable from the assembly the
	/// parser is generated into — which is the reach every other member this resolver finds is
	/// held to. What <c>Mark</c> returns is the author's: an index, a record, a struct of
	/// counts; only <c>Rollback</c> taking exactly that type is asked.
	/// </remarks>
	public bool Rewinds(string qualifiedName)
	{
		if (TypeNamed(qualifiedName) is not { } type)
			return false;

		for (var at = type; at is not null; at = at.BaseType)
			foreach (var mark in at.GetMembers("Mark").OfType<IMethodSymbol>())
			{
				if (mark.IsStatic || mark.Parameters.Length != 0 || mark.ReturnsVoid || mark.IsGenericMethod ||
					!_compilation.IsSymbolAccessibleWithin(mark, _compilation.Assembly))
				{
					continue;
				}

				for (var on = type; on is not null; on = on.BaseType)
					foreach (var rollback in on.GetMembers("Rollback").OfType<IMethodSymbol>())
						if (!rollback.IsStatic && !rollback.IsGenericMethod &&
							rollback.Parameters.Length == 1 &&
							rollback.Parameters[0].RefKind == RefKind.None &&
							SymbolEqualityComparer.Default.Equals(rollback.Parameters[0].Type, mark.ReturnType) &&
							_compilation.IsSymbolAccessibleWithin(rollback, _compilation.Assembly))
						{
							return true;
						}
			}

		return false;
	}

	/// <summary>
	/// What an external recognizer named this hands back, when it hands back anything of
	/// its own — §7.1's third row.
	/// </summary>
	/// <remarks>
	/// The one place this resolver inspects a method's signature rather than a type's shape.
	/// Bare <c>@Name</c> notation does not say which of §7.1's second and third rows is
	/// meant, so something has to look — an overload matching
	/// <c>bool M(ReadOnlySpan&lt;char&gt;, ref int, out T)</c> means the third; its absence
	/// means the second, unchanged. Accessible from the host specifically, not merely the
	/// assembly: every recognizer in every example is declared beside the grammar, and the
	/// generated call sits inside that class, so an otherwise-private one is exactly as
	/// callable as a public one — the same reasoning <see cref="TypeNamed"/> already gives
	/// a nested result type.
	/// <para>
	/// Looked for only among the methods a call written where the generated one stands binds
	/// to (<see cref="CallSite"/>), as <see cref="ResolveExternalMethod"/> looks: a method of the
	/// same name the call does not bind to is not one it calls, so it neither makes the host's
	/// own ambiguous nor makes a host's text recognizer look like a value one, whose call would
	/// then pass an <c>out</c> the host's method does not take. Without a host to look from, the
	/// source of the whole compilation is looked through.
	/// </para>
	/// </remarks>
	public ExternalValueResolution TryResolveExternalValue(string methodName, string? against, out string? valueType)
	{
		if (CallSite() is var (site, model, position, host))
			return site.ValueAmong(Invoked(model, position, methodName), host, against, out valueType);

		return ValueAmong(
			_compilation.GetSymbolsWithName(methodName, SymbolFilter.Member),
			(ISymbol?)(_host is not null ? _compilation.GetTypeByMetadataName(_host) : null) ?? _compilation.Assembly,
			against,
			out valueType);
	}

	/// <summary>What the value recognizers among <paramref name="candidates"/> hand back, read in this resolver's compilation.</summary>
	ExternalValueResolution ValueAmong(IEnumerable<ISymbol> candidates, ISymbol within, string? against, out string? valueType)
	{
		valueType = null;

		var types = new List<ITypeSymbol>();

		foreach (var symbol in candidates)
		{
			if (symbol is not IMethodSymbol method || !Recognizes(method) ||
				method.Parameters.Length < 3 || method.Parameters[2].RefKind != RefKind.Out ||
				!_compilation.IsSymbolAccessibleWithin(method, within))
			{
				continue;
			}

			var value = method.Parameters[2];

			if (!types.Contains(value.Type, SymbolEqualityComparer.Default))
				types.Add(value.Type);
		}

		if (types.Count == 0)
			return ExternalValueResolution.NotFound;

		if (types.Count > 1)
			return ExternalValueResolution.Ambiguous;

		// A whole rule's body being exactly this call (§4.1 case 3 applied to one) needs T
		// to fit the rule's own declared type — checked here, live, because T was just
		// discovered and nothing upstream could have asked IsAssignable about it in advance.
		// Against the symbol directly, not its FullyQualifiedFormat string round-tripped
		// through TypeNamed: that format's leading "global::" is source syntax, and
		// GetTypeByMetadataName does not parse it back out.
		if (against is not null &&
			(TypeNamed(against) is not { } target ||
				!IsAssignableSymbol(types[0], target)))
		{
			return ExternalValueResolution.NotFound;
		}

		valueType = types[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

		return ExternalValueResolution.Found;
	}

	/// <summary>
	/// Whether a named method can be called the way its position calls it: §7.1's second and
	/// third rows for a bare <c>@Name</c>, its first for an <c>[@Name]</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Looked for where the C# compiler will look for the call the generator writes: the host,
	/// the classes around it and what each of them derives from, and the classes of the
	/// grammars the host includes, which the generated file imports statically. A recognizer
	/// is a static method returning <c>bool</c> over <c>(ReadOnlySpan&lt;char&gt;, ref int)</c>,
	/// with or without an <c>out</c> after; a predicate one returning <c>bool</c> that a
	/// character can be passed to, which is what <c>M(c)</c> needs and no more; both reachable
	/// from the host.
	/// </para>
	/// <para>
	/// A no fails a build that might have compiled, so it is said only where it is certain: a
	/// method of that shape anywhere in the compilation's source is taken to be the one meant,
	/// and where there is no host to look from nothing is looked for at all.
	/// </para>
	/// </remarks>
	/// <param name="methodName">The name as the call writes it, with any type arguments: <c>F&lt;int&gt;</c> is looked up
	/// among the generic methods of the name only, as C# looks it up.</param>
	public ExternalMethodResolution ResolveExternalMethod(string methodName, ExternalMethodRole role)
	{
		if (_host is null || _compilation.GetTypeByMetadataName(_host) is not { } host)
			return ExternalMethodResolution.Found;

		var named = false;

		if (CallSite() is var (site, model, position, called))
		{
			var written = false;

			foreach (var method in Invoked(model, position, methodName))
			{
				named = true;

				if (site.Callable(method, called, role))
					return RecognitionForm(method, role);

				written |= method.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == model.SyntaxTree);
			}

			// The call binds to the methods a publication is written as, which are no recognizer: that
			// one stands in the generated class is certain, so a method of the name anywhere else is
			// not one the call reaches.
			if (written)
				return ExternalMethodResolution.Hidden;
		}

		// The name alone, without the type arguments a call may give it.
		var bare = methodName.IndexOf('<') is var open && open > 0 ? methodName.Substring(0, open) : methodName;

		foreach (var symbol in _compilation.GetSymbolsWithName(bare, SymbolFilter.Member))
		{
			if (symbol is not IMethodSymbol method)
				continue;

			named = true;

			if (Callable(method, host, role))
				return RecognitionForm(method, role);
		}

		return named ? ExternalMethodResolution.NoOverload : ExternalMethodResolution.NoMethod;
	}

	/// <remarks>
	/// <para>
	/// What a simple name binds to where the generated call stands (<see cref="CallSite"/>): a member of
	/// the host or of what it derives from, of a class around it or one imported statically, a type or a
	/// namespace. Yes wherever there is no host in source to look from.
	/// </para>
	/// <para>
	/// Looked up beside the grammar's <c>@using</c> directives as well, which the generated file writes
	/// where the call stands: <c>Math</c> under <c>@using System;</c> is the class. The frame the
	/// methods are looked up in leaves them out (<see cref="CallSiteText"/>); this one is made for each
	/// set of them asked with, which is one per grammar.
	/// </para>
	/// </remarks>
	bool ICSharpNames.Answers(string name, IReadOnlyList<string> usings)
	{
		if (Site(usings) is not var (model, position))
			return true;

		return model.LookupSymbols(position, name: name).Length > 0;
	}

	/// <remarks>
	/// Asked of the compiler, in a file written as the generated one is with the directive at its head: the
	/// alias's name is ambiguous there (CS0576) where the host has a type or a namespace of that name where the
	/// directive stands, and the directive is a duplicate (CS1537) where a <c>global using</c> of the compilation
	/// has an alias of it. No where there is no host in source to write it in.
	/// </remarks>
	bool ICSharpNames.AliasRefused(string directive)
	{
		var at = directive.IndexOf(" = ", StringComparison.Ordinal);

		if (at < 0 || Frame([directive]) is not var (_, model, position, _, _))
			return false;

		// A duplicate alias is said where the directive stands.
		if (model.GetDiagnostics().Any(static one => one.Id == "CS1537"))
			return true;

		// A type or a namespace of the alias's name where the directive stands is said only where the name is
		// used, as ambiguous, and then it binds to nothing: the alias's name fails to bind where its target does.
		return !Binds(directive.Substring(0, at)) && Binds(directive.Substring(at + 3));

		bool Binds(string name)
		{
			var info = model.GetSpeculativeSymbolInfo(position, SyntaxFactory.ParseTypeName(name), SpeculativeBindingOption.BindAsTypeOrNamespace);

			return info.Symbol is not null and not IErrorTypeSymbol;
		}
	}

	/// <summary>The sites <see cref="ICSharpNames.Answers"/> looks names up at, by the usings they were made with.</summary>
	readonly Dictionary<string, (SemanticModel Model, int Position)?> _namesSites = new(StringComparer.Ordinal);

	/// <remarks>
	/// <para>
	/// The expression is bound where the generated code stands, as the value of a local in the method
	/// the names are looked up in (<see cref="ICSharpNames.Answers"/>), by a speculative model: nothing
	/// is added to the compilation. A name is unbound where the compiler finds nothing for it, not even
	/// a candidate — a member, a type, a namespace, a lambda's parameter, a local or a pattern
	/// variable in scope where it is written. The right of a dot and a named argument's name are not
	/// looked up as simple names and are left out.
	/// </para>
	/// <para>
	/// The compiler rather than rules written here for which declaration reaches which name, because
	/// those rules are many — a lambda's parameters, a block's locals, an <c>out var</c> in a
	/// <c>lock</c> or in a query's first source — and each one written by hand was a way to tell a
	/// name C# reads as unbound, or the other way round.
	/// </para>
	/// </remarks>
	IReadOnlyCollection<string>? ICSharpNames.UnboundIn(string expression, IReadOnlyList<string> usings)
	{
		if (Site(usings) is not var (model, position))
			return null;

		if (SyntaxFactory.ParseExpression(expression).ContainsDiagnostics)
			return null;

		var statement = SyntaxFactory.ParseStatement("object _DotGram_Value = (" + expression + "\n);");

		if (statement.ContainsDiagnostics || !model.TryGetSpeculativeSemanticModel(position, statement, out var speculative))
			return null;

		var unbound = new HashSet<string>(StringComparer.Ordinal);

		foreach (var name in statement.DescendantNodes().OfType<IdentifierNameSyntax>())
		{
			if (name.Parent is MemberAccessExpressionSyntax member && member.Name == name ||
				name.Parent is MemberBindingExpressionSyntax binding && binding.Name == name ||
				name.Parent is NameColonSyntax or NameEqualsSyntax ||
				name.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment && assignment.Left == name ||
				name.IsVar && ImplicitType(name))
			{
				continue;
			}

			var info = speculative.GetSymbolInfo(name);

			if (info.Symbol is not null || info.CandidateSymbols.Length > 0)
				continue;

			// `nameof(…)` is an operator, spelled as a call of a name that binds to nothing; where something
			// called nameof is in scope, it is a call of that, and bound.
			if (name.Parent is InvocationExpressionSyntax call && call.Expression == name &&
				speculative.GetOperation(call) is INameOfOperation)
			{
				continue;
			}

			unbound.Add(name.Identifier.ValueText);
		}

		return unbound;
	}

	/// <summary>
	/// Whether a <c>var</c> stands where a declaration's type does — <c>out var n</c>, <c>var y = …</c>,
	/// <c>foreach (var x …)</c> — where it is the keyword, which binds to the type it stands for or to
	/// nothing. Anywhere else it is a name like any other, and <c>var.Length</c> reads it.
	/// </summary>
	static bool ImplicitType(TypeSyntax name)
	{
		var type = name;

		while (type.Parent is RefTypeSyntax or ScopedTypeSyntax)
			type = (TypeSyntax)type.Parent;

		return type.Parent switch
		{
			DeclarationExpressionSyntax declaration => declaration.Type == type,
			VariableDeclarationSyntax   declaration => declaration.Type == type,
			ForEachStatementSyntax      loop        => loop.Type == type,
			_                                       => false,
		};
	}

	/// <summary>Where <see cref="ICSharpNames.Answers"/> and <see cref="ICSharpNames.UnboundIn"/> look, beside <paramref name="usings"/>.</summary>
	(SemanticModel Model, int Position)? Site(IReadOnlyList<string> usings)
	{
		var key = string.Join("\n", usings);

		if (!_namesSites.TryGetValue(key, out var site))
			_namesSites[key] = site = usings.Count == 0
				? CallSite() is var (_, made, at, _) ? (made, at) : null
				: Frame(usings) is var (_, model, position, _, _) ? (model, position) : null;

		return site;
	}

	/// <summary>
	/// Where the generated call stands, for the compiler to say what a simple name there binds
	/// to: a compilation with one more file in it, written as the generated file is, and a place
	/// in the host's body in that file. Null where there is no host in source to write it in.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The compiler is asked rather than its lookup written again here, because the rules are
	/// many and each one written by hand was a way to call a method C# would not. The host and
	/// the classes around it first, with what they inherit, and a class that has a method of the
	/// name stops the search there; then what the file imports statically — the hosts of the
	/// included grammars, as the generated file says, and every <c>global using static</c> of
	/// the compilation — of which only what each class declares itself is imported, and no
	/// extension method. A <c>using static</c> without <c>global</c> in the host's own file is not
	/// in the generated one, and is not seen.
	/// </para>
	/// <para>
	/// Made once per resolver. The file is never emitted: the compilation it is added to is a copy,
	/// read and dropped, and what it answers is a method's shape and a type's name, which mean the
	/// same in the compilation the parser is generated into.
	/// </para>
	/// </remarks>
	(RoslynSymbolResolver Site, SemanticModel Model, int Position, INamedTypeSymbol Host)? CallSite()
	{
		if (_callSiteMade)
			return _callSite;

		_callSiteMade = true;

		if (Frame([]) is not var (site, model, position, copied, text))
			return null;

		_callSiteText = text;

		return _callSite = (site, model, position, copied);
	}

	/// <summary>
	/// The file <see cref="CallSite"/> adds, with <paramref name="usings"/> written where the generated
	/// file writes the grammar's <c>@using</c> directives, and what the compiler says from inside it.
	/// </summary>
	(RoslynSymbolResolver Site, SemanticModel Model, int Position, INamedTypeSymbol Host, string Text)? Frame(IReadOnlyList<string> usings)
	{
		if (_host is null || _compilation.GetTypeByMetadataName(_host) is not { } host ||
			host.DeclaringSyntaxReferences.Length == 0)
		{
			return null;
		}

		// The host's names as the generator hands them to the emitter: its namespace's display
		// string, and each class around it by its name with its type parameters' names.
		var names = new List<string>();

		for (var around = host; around is not null; around = around.ContainingType)
			names.Insert(0, around.TypeParameters.Length > 0
				? around.Name + "<" + string.Join(", ", around.TypeParameters.Select(static parameter => parameter.Name)) + ">"
				: around.Name);

		var text = CallSiteText(
			host.ContainingNamespace.IsGlobalNamespace ? null : host.ContainingNamespace.ToDisplayString(),
			string.Join(".", names),
			_statics,
			_suffix,
			_suffixDeclared,
			_published,
			out var position,
			usings);

		var options = _compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
		var tree    = CSharpSyntaxTree.ParseText(text, options);
		var copy    = _compilation.AddSyntaxTrees(tree);

		if (copy.GetTypeByMetadataName(_host) is not { } copied)
			return null;

		// The class the call stands in, which is what it must be callable from: a second reading's
		// own, whose private members its host cannot reach.
		if (_suffix is { Length: > 0 } && copied.GetTypeMembers(_suffix).FirstOrDefault() is { } reading)
			copied = reading;

		return (new RoslynSymbolResolver(copy, _host, _statics, _suffix, _suffixDeclared, _published), copy.GetSemanticModel(tree), position, copied, text);
	}

	/// <summary>The methods a call of the simple name binds among, standing at the call site.</summary>
	/// <remarks>
	/// The method group of a call, bound speculatively where the generated one stands, and not
	/// a lookup of the name: a call passes over what cannot be called, so a nested type of the
	/// host spelled like an imported method does not hide the method from it, where a lookup of
	/// the name stops at the type.
	/// </remarks>
	static IEnumerable<IMethodSymbol> Invoked(SemanticModel model, int position, string methodName)
	{
		if (SyntaxFactory.ParseStatement(methodName + "();") is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call } statement ||
			!model.TryGetSpeculativeSemanticModel(position, statement, out var speculative))
		{
			return [];
		}

		return speculative.GetMemberGroup(call.Expression).OfType<IMethodSymbol>();
	}

	/// <summary>The file <see cref="CallSite"/> added, or null where it made none: what a test holds to the generated file.</summary>
	internal string? CallSiteFrame()
	{
		CallSite();

		return _callSiteText;
	}

	/// <summary>
	/// The file <see cref="CallSite"/> adds: the frame of the generated file — its namespace, the
	/// static imports inside it, a <c>partial class</c> for each part of the class name, and the
	/// nested class of a second reading — around one method, and the place inside that method
	/// where a call is looked up.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Written as <c>CSharpEmitter</c> writes the head of the generated file, from the same
	/// strings, so that a name means here what it means there: the imports stand inside the
	/// namespace, where a qualified name in one is read from the namespace outward, not at the top
	/// of the file. <c>GeneratorDriverTests</c> holds this frame to the emitted one line for line.
	/// The grammar's own <c>@using</c> namespaces are left out: a namespace import brings in no
	/// method, and does not change what a sibling <c>using static</c> names.
	/// </para>
	/// <para>
	/// The method is called with a <c>_DotGram</c> in its name, which no external <c>@M</c> may
	/// have (GRAM1012), so it hides no recognizer a simple name could mean.
	/// </para>
	/// </remarks>
	internal static string CallSiteText(
		string? @namespace, string className, IReadOnlyList<string> statics, string? suffix, bool suffixDeclared,
		IReadOnlyList<string> published, out int position, IReadOnlyList<string>? usings = null)
	{
		var text    = new System.Text.StringBuilder();
		var closing = 0;

		foreach (var alias in DotGram.Grammar.Emit.CSharpEmitter.ExternAliases(statics))
			text.Append(alias).Append('\n');

		if (@namespace is not null)
		{
			text.Append("namespace ").Append(@namespace).Append('\n').Append("{\n");
			closing++;
		}

		foreach (var import in usings ?? [])
			text.Append("using ").Append(import).Append(";\n");

		foreach (var import in statics)
			text.Append(DotGram.Grammar.Emit.CSharpEmitter.StaticImport(import)).Append('\n');

		foreach (var part in className.Split('.'))
		{
			text.Append("partial class ").Append(part).Append('\n').Append("{\n");
			closing++;
		}

		if (suffix is { Length: > 0 })
		{
			text.Append(DotGram.Grammar.Emit.CSharpEmitter.SuffixClass(suffix, suffixDeclared)).Append('\n').Append("{\n");
			closing++;
		}

		// The publications' methods, by name alone: a call is looked up by name first, and its
		// arguments matter only among the methods the name found.
		foreach (var method in published)
			text.Append("static void ").Append(method).Append("() { }\n");

		text.Append("static void CallSite_DotGram() { ");

		position = text.Length;

		text.Append("return; }\n");

		for (var i = 0; i < closing; i++)
			text.Append("}\n");

		return text.ToString();
	}

	/// <summary>Whether a method can be called in a role from where the host is.</summary>
	bool Callable(IMethodSymbol method, INamedTypeSymbol host, ExternalMethodRole role)
	{
		return (role == ExternalMethodRole.Predicate ? Tests(method) : Recognizes(method)) &&
		_compilation.IsSymbolAccessibleWithin(method, host);
	}

	static ExternalMethodResolution RecognitionForm(IMethodSymbol method, ExternalMethodRole role)
	{
		if (role != ExternalMethodRole.Recognizer || !IsInputView(method.Parameters[0].Type))
			return ExternalMethodResolution.Found;

		return method.Parameters.Length > 2 && method.Parameters[^1].RefKind == RefKind.None
			? ExternalMethodResolution.FoundInputWithContext
			: ExternalMethodResolution.FoundInput;
	}

	static bool IsInputView(ITypeSymbol type)
	{
		return type is INamedTypeSymbol
		{
			Name: "ParserInput",
			TypeArguments: [{ SpecialType: SpecialType.System_Char }],
		};
	}

	/// <summary>A span recognizer, or an input-view recognizer with an optional trailing context.</summary>
	static bool Recognizes(IMethodSymbol method)
	{
		if (method is not
			{
				IsStatic: true,
				ReturnType.SpecialType: SpecialType.System_Boolean,
				Parameters: [{ RefKind: RefKind.None } input, { RefKind: RefKind.Ref } position, ..] parameters,
			} || position.Type.SpecialType != SpecialType.System_Int32)
			return false;

		var count = parameters.Length;

		if (IsInputView(input.Type))
		{
			if (count > 2 && parameters[count - 1].RefKind == RefKind.None)
				count--;
		}
		else if (!IsReadOnlySpanOfChar(input.Type))
			return false;

		return count == 2 || count == 3 && parameters[2].RefKind == RefKind.Out;
	}

	/// <summary>
	/// A predicate: a static <c>bool</c> method <c>M(c)</c> binds to with a <c>char</c> — one a
	/// character converts to implicitly, whatever the parameter is called or typed as, and
	/// nothing after it that has to be passed.
	/// </summary>
	bool Tests(IMethodSymbol method)
	{
		return method is
			{
				IsStatic: true,
				ReturnType.SpecialType: SpecialType.System_Boolean,
				Parameters: [{ RefKind: RefKind.None } item, ..] parameters,
			} &&
			parameters.Skip(1).All(static one => one.IsOptional) &&
			_compilation.ClassifyCommonConversion(_compilation.GetSpecialType(SpecialType.System_Char), item.Type).IsImplicit;
	}

	/// <summary>The symbol-typed core of <see cref="IsAssignable"/>, shared rather than
	/// re-derived by round-tripping a symbol through a display string and back.</summary>
	bool IsAssignableSymbol(ITypeSymbol source, ITypeSymbol target)
	{
		if (SymbolEqualityComparer.Default.Equals(source, target))
			return true;

		var conversion = _compilation.ClassifyCommonConversion(source, target);

		return conversion is { IsImplicit: true, IsNumeric: false, IsUserDefined: false };
	}

	/// <summary>Whether this is <c>System.ReadOnlySpan&lt;char&gt;</c>, exactly.</summary>
	static bool IsReadOnlySpanOfChar(ITypeSymbol type)
	{
		return type is INamedTypeSymbol
		{
			Name:                     "ReadOnlySpan",
			ContainingNamespace.Name: "System",
			TypeArguments:            [{ SpecialType: SpecialType.System_Char }],
		};
	}

	/// <summary>
	/// A type by the name a grammar writes, keyword or otherwise.
	/// </summary>
	/// <remarks>
	/// Roslyn looks types up by their metadata name, and <c>int</c> is not one — §2 says
	/// the C# keywords are always C# types, so a grammar writing <c>@int.Parse</c> means
	/// <c>System.Int32.Parse</c> and expects to be understood.
	/// </remarks>
	/// <remarks>
	/// The host is looked in as well: a nested type written beside the grammar is a type
	/// the author never has to name in full anywhere else. Without this lookup, <c>@Row</c>
	/// beside a nested <c>Row</c> would mean only a top-level type.
	/// </remarks>
	INamedTypeSymbol? TypeNamed(string qualifiedName)
	{
		if (_types.TryGetValue(qualifiedName, out var known))
			return known;

		DotGram.Grammar.PhaseMetrics.Count("Shell: types asked");

		// An experiment of a measurement (PhaseMetrics.Experiment, bit 64): a name whose last part no assembly
		// of the compilation gives a type is no type however it is qualified, and is answered without asking the
		// compilation once for every way it could be. Bit 16 asks all the same, and holds the two together.
		// Asked only where the experiment, its self-check or its count (bit 1024) is on: without them the
		// resolver does what it did, and a measurement of it holds none of this.
		var named = (DotGram.Grammar.PhaseMetrics.Experiment & (64 | 16 | 1024)) == 0 || Named(qualifiedName);

		if (!named)
			DotGram.Grammar.PhaseMetrics.Count("Shell: types no assembly names");

		INamedTypeSymbol? resolved;

		if (!named && (DotGram.Grammar.PhaseMetrics.Experiment & 64) != 0)
		{
			resolved = null;

			if ((DotGram.Grammar.PhaseMetrics.Experiment & 16) != 0 && ResolveType(qualifiedName) is { } found)
				throw new InvalidOperationException($"'{qualifiedName}' is {found.ToDisplayString()}, and no assembly was found to name it.");
		}
		else
			resolved = ResolveType(qualifiedName);

		DotGram.Grammar.PhaseMetrics.Count(resolved is null ? "Shell: types not found" : "Shell: types found");

		// Both hits and misses belong to this resolver's fixed compilation and host.
		_types.Add(qualifiedName, resolved);

		return resolved;
	}

	/// <summary>
	/// The names of the types an assembly declares, without their arity: kept by the assembly, which a
	/// compilation made from another by changing its sources shares with it, so that the names of the
	/// references are read once a process and not once a compilation.
	/// </summary>
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAssemblySymbol, HashSet<string>> TypeNames = new();

	/// <summary>The sets of the assemblies a compilation references, in a row, found once a compilation.</summary>
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Compilation, HashSet<string>[]> Referenced = new();

	static HashSet<string> NamesOf(IAssemblySymbol assembly)
	{
		var all = new HashSet<string>(StringComparer.Ordinal);

		foreach (var one in assembly.TypeNames)
		{
			var arity = one.IndexOf('`');

			all.Add(arity < 0 ? one : one.Substring(0, arity));
		}

		return all;
	}

	/// <summary>
	/// Whether an assembly of the compilation has a type by the last part of a name, generic or not: where
	/// none has, no way of qualifying the name finds one.
	/// </summary>
	bool Named(string qualifiedName)
	{
		var name   = Keywords.TryGetValue(qualifiedName, out var framework) ? framework : qualifiedName;
		var last   = Math.Max(name.LastIndexOf('.'), name.LastIndexOf('+')) + 1;
		var tick   = name.IndexOf('`', last);
		var simple = tick < 0 ? name.Substring(last) : name.Substring(last, tick - last);

		// The compilation's own assembly is new with every compilation, and small: its names are read each
		// time; a reference's are kept by the reference.
		var sets = Referenced.GetValue(_compilation, static compilation =>
		{
			var references = compilation.SourceModule.ReferencedAssemblySymbols;
			var row        = new HashSet<string>[references.Length + 1];

			row[0] = NamesOf(compilation.Assembly);

			for (var at = 0; at < references.Length; at++)
				row[at + 1] = TypeNames.GetValue(references[at], static assembly => NamesOf(assembly));

			return row;
		});

		foreach (var set in sets)
			if (set.Contains(simple))
				return true;

		return false;
	}

	INamedTypeSymbol? ResolveType(string qualifiedName)
	{
		var name = Keywords.TryGetValue(qualifiedName, out var framework) ? framework : qualifiedName;

		// The host first, because that is the order C# itself resolves in and because the
		// generated code is written inside the host class: a short name there binds to the
		// nested type whatever this method decides, so deciding otherwise would check one
		// type and call another. Nested types are `Outer+Inner` in metadata, and a grammar
		// writing `Row.Inner` means one nested inside another.
		if (_host is not null &&
			_compilation.GetTypeByMetadataName(_host + "+" + name.Replace('.', '+')) is { } nested)
		{
			return nested;
		}

		// A sibling type in the host's namespace is visible without qualification.
		if (_host is not null && _compilation.GetTypeByMetadataName(_host) is { } hostType)
			for (var ns = hostType.ContainingNamespace; !ns.IsGlobalNamespace; ns = ns.ContainingNamespace)
				if (_compilation.GetTypeByMetadataName(ns.ToDisplayString() + "." + name) is { } sibling)
					return sibling;

		if (_compilation.GetTypeByMetadataName(name) is { } found)
			return found;

		// A type nested in another is `Outer+Inner` in metadata and `Outer.Inner` in C#, and
		// a grammar writes C#. Which of the dots is the one between the containing type and
		// the nested one is not known from the text — `A.B.C` is a namespace `A` with a type
		// `B` holding `C` as readily as a namespace `A.B` holding `C` — so every split is
		// tried, rightmost first, since a namespace is the longer prefix more often than not.
		for (var dot = name.LastIndexOf('.'); dot > 0; dot = name.LastIndexOf('.', dot - 1))
		{
			var metadata = name.Substring(0, dot) + "+" + name.Substring(dot + 1).Replace('.', '+');

			if (_compilation.GetTypeByMetadataName(metadata) is { } inner)
				return inner;
		}

		// `GetTypeByMetadataName` answers null when the name is ambiguous as well as when
		// it is unknown, and the two deserve different treatment. Two types of one name is
		// something C# reports itself (CS0101, or CS0104 at the use), so saying "no C# type
		// named 'Trade' is in view" on top of it is a second message about one mistake —
		// and a misleading one, since there are two of them. The first is taken and the
		// grammar goes on; what is wrong reaches the author from the compiler that owns
		// the question.
		var candidates = _compilation.GetTypesByMetadataName(name);

		return candidates.Length > 0 ? candidates[0] : null;
	}

	static readonly System.Collections.Generic.Dictionary<string, string> Keywords =
		new(StringComparer.Ordinal)
		{
			["bool"]    = "System.Boolean",
			["byte"]    = "System.Byte",
			["sbyte"]   = "System.SByte",
			["char"]    = "System.Char",
			["decimal"] = "System.Decimal",
			["double"]  = "System.Double",
			["float"]   = "System.Single",
			["int"]     = "System.Int32",
			["uint"]    = "System.UInt32",
			["long"]    = "System.Int64",
			["ulong"]   = "System.UInt64",
			["short"]   = "System.Int16",
			["ushort"]  = "System.UInt16",
			["string"]  = "System.String",
			["object"]  = "System.Object",
		};
}
