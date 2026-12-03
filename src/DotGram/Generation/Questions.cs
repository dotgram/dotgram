using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

namespace DotGram.Generation;

/// <summary>What a grammar needs to know about the host's C#, and what it was told.</summary>
/// <param name="Name">A qualified C# name, exactly as it will be asked for.</param>
/// <param name="Kind">
/// One of the constants below, identifying the type relationship being asked about.
/// </param>
/// <param name="Against">
/// The type <paramref name="Name"/> is being asked to fit into, for an assignability
/// question (§4.1 case 2), and null for every other kind.
/// </param>
readonly record struct Question(string Name, int Kind, string? Against = null)
{
	/// <summary>The kind that asks whether a type exists.</summary>
	public const int Exists = -1;

	/// <summary>The kind that asks whether one type fits another.</summary>
	public const int Assignability = -2;

	/// <summary>And the one that asks what a type can be built with (§7.3).</summary>
	public const int Constructors = -3;

	/// <summary>And what can be set on it once it is (§7.3's second way).</summary>
	public const int Properties = -4;

	/// <summary>And whether a bare `@Name` recognizer hands back a value of its own (§7.1).</summary>
	public const int ExternalValue = -5;

	/// <summary>
	/// And whether a named method can be called the way its position calls it (§7.1): as a
	/// recognizer, or — with <see cref="Against"/> saying so — as a predicate over a character.
	/// </summary>
	public const int ExternalMethod = -6;

	/// <summary>
	/// And whether a context can be put back as it was for a second reading: an instance
	/// <c>Mark()</c> and a <c>Rollback</c> taking what it returns (Q7.2, §7.7).
	/// </summary>
	public const int Rewinds = -7;

	/// <summary>
	/// And which of the grammar's declared types a declared type fits: every pairing of two of
	/// them, asked as one question per type rather than one per pair.
	/// </summary>
	/// <remarks>
	/// A pair is a question the binder asks, and the pairs are the square of the declared types:
	/// a grammar declaring six hundred of them asks a third of a million, nearly every one of them
	/// answered no, and the questions and answers are kept with the parser they were asked for. As
	/// one question per type the answer lists only what it fits, and the set it was asked against
	/// is the names of the other questions of this kind — so a pair of two declared types is still
	/// a pair that was foreseen, and an answer of no is still an answer rather than a guess.
	/// </remarks>
	public const int Fitting = -8;

	/// <summary>
	/// And whether a declared type is a class rather than a struct, which says whether a
	/// <c>T?</c> local of it needs a cast to become a <c>T</c> (<see cref="ISymbolResolver.IsReferenceType"/>).
	/// </summary>
	public const int ReferenceType = -9;

	/// <summary>
	/// And whether a declared type spelled <c>Nullable&lt;…&gt;</c> is the framework's
	/// (<see cref="ISymbolResolver.IsNullable"/>).
	/// </summary>
	public const int NullableType = -10;

	/// <summary>
	/// And whether anything in the host's C# answers to a simple name a binding also has (<see cref="ICSharpNames"/>).
	/// </summary>
	public const int CSharpName = -11;

	/// <summary>
	/// And which simple names in a piece of a rule's C# bind to nothing where the generated code stands
	/// (<see cref="ICSharpNames.UnboundIn"/>): asked of the C# that names a recognizer parameter (GRAM4058).
	/// </summary>
	public const int CSharpUnbound = -12;

	/// <summary>
	/// And whether the generated file cannot write a C# alias directive, which the question carries in <see cref="Name"/>
	/// as the file writes it (<see cref="ICSharpNames.AliasRefused"/>).
	/// </summary>
	public const int CSharpAlias = -13;

	/// <summary>Whether the generated file cannot write <paramref name="directive"/>, an alias directive without its <c>using</c> and semicolon.</summary>
	public static Question AliasRefused(string directive)
	{
		return new(directive, CSharpAlias, null);
	}

	/// <summary>
	/// Whether <paramref name="name"/> answers in C# beside <paramref name="usings"/>, the grammar's
	/// <c>@using</c> directives, which the question carries in <see cref="Against"/>: in order and
	/// without repeats, so that the generator and the compiler ask the same question of one grammar.
	/// </summary>
	public static Question Named(string name, IEnumerable<string> usings)
	{
		var against = string.Join("\n", usings.Distinct(StringComparer.Ordinal).OrderBy(static one => one, StringComparer.Ordinal));

		return new(name, CSharpName, against.Length == 0 ? null : against);
	}

	/// <summary>
	/// Which names in <paramref name="expression"/> bind to nothing beside <paramref name="usings"/>,
	/// carried as <see cref="Named"/> carries them.
	/// </summary>
	public static Question UnboundIn(string expression, IEnumerable<string> usings)
	{
		return Named(expression, usings) with { Kind = CSharpUnbound };
	}

	/// <summary>The usings a <see cref="Named"/> or an <see cref="UnboundIn"/> question carries.</summary>
	public static IReadOnlyList<string> Usings(Question question)
	{
		return question.Against is { Length: > 0 } against ? against.Split('\n') : [];
	}

	public static Question Fits(string from, string to)
	{
		return new(from, Assignability, to);
	}

	public static Question FitsAmong(string type)
	{
		return new(type, Fitting);
	}

	public static Question Builds(string type)
	{
		return new(type, Constructors);
	}

	public static Question Sets(string type)
	{
		return new(type, Properties);
	}

	/// <param name="against">
	/// The type <c>T</c> would have to fit for a whole rule's body to be exactly this call,
	/// or null for a captured or otherwise nested use, which only asks what <c>T</c> is.
	/// </param>
	public static Question ValueOf(string method, string? against = null)
	{
		return new(method, ExternalValue, against);
	}

	public static Question Recognizes(string method)
	{
		return new(method, ExternalMethod);
	}

	public static Question Tests(string method)
	{
		return new(method, ExternalMethod, "char");
	}

	public static Question Restores(string context)
	{
		return new(context, Rewinds);
	}

	public static Question References(string type)
	{
		return new(type, ReferenceType);
	}

	public static Question IsFrameworkNullable(string type)
	{
		return new(type, NullableType);
	}

	/// <summary>The role an <see cref="ExternalMethod"/> question asks about.</summary>
	public ExternalMethodRole Role => Against is null ? ExternalMethodRole.Recognizer : ExternalMethodRole.Predicate;
}

/// <param name="Yes">Whether the host has it.</param>
/// <param name="Constructors">
/// What the type can be built with, each constructor as its parameters in order (§7.3).
/// Empty unless the question asked.
/// </param>
/// <param name="Fits">
/// For a <see cref="Question.Fitting"/> question, the other declared types the asked one fits,
/// in the order the questions are; empty for every other kind.
/// </param>
/// <remarks>
/// Everything here compares by value, which is the whole point of the stage: an answer
/// that changed by identity alone would rebuild the parser on every keystroke.
/// </remarks>
readonly record struct Answer(
	Question Asked,
	bool     Yes,
	EquatableArray<EquatableArray<MethodParameter>> Constructors = default,
	EquatableArray<ObjectMember> Properties = default,
	string? ExternalType = null,
	bool    ExternalAmbiguous = false,
	ExternalMethodResolution Method = ExternalMethodResolution.Found,
	EquatableArray<string> Fits = default,
	EquatableArray<string> Unbound = default);

/// <summary>
/// Everything a grammar could ask the host compilation, worked out from its text alone.
/// </summary>
/// <remarks>
/// <para>
/// This is what lets the expensive half of generation be cached. Binding needs a
/// <c>Compilation</c> for declared C# types, their constructors and their properties,
/// and a <c>Compilation</c> is a new object after every keystroke, so anything downstream
/// of it is recomputed for every character typed. Asking those questions first turns
/// that dependency into a small list of answers, which compares by value and hardly ever
/// changes. A C# method's role still follows from syntactic position, and the generated
/// C# compiler binds the emitted call — the one exception is a bare `@Name` operand,
/// which asks whether the host also has a value-returning overload (§7.1's third row),
/// since notation alone cannot say which of the two the author meant.
/// </para>
/// <para>
/// <b>A superset, deliberately.</b> The set is built from the grammar's syntax rather
/// than by watching the binder ask, because the binder stops asking as soon as one answer
/// satisfies it: <c>TypeInView</c> tries the bare name and then each import in turn, so
/// what it asks depends on what it was told, and a recording pass would record a
/// different set from the one the real pass needs. Every name crossed with every import
/// is more questions than are needed and always includes the ones that are.
/// </para>
/// </remarks>
static class Questions
{
	/// <summary>
	/// The methods the grammar's publications are written as, which the generated class declares and
	/// so which a simple name in it means before anything outside it.
	/// </summary>
	/// <remarks>
	/// Those written at the top of the grammar: an included grammar is spliced into a namespace, and
	/// what it publishes is its own class's.
	/// </remarks>
	public static ImmutableArray<string> Published(GrammarFile file)
	{
		var published = ImmutableArray.CreateBuilder<string>();

		foreach (var declaration in file.Decls)
			if (declaration is Decl.Publish publish)
				foreach (var method in DotGram.Grammar.Emit.CSharpEmitter.MembersOf(
					publish.Kind,
					publish.Alias ?? DotGram.Grammar.Binding.Publication.DefaultMethodName(
						publish.Kind, publish.RuleName.Substring(publish.RuleName.LastIndexOf('.') + 1))))
				{
					if (!published.Contains(method))
						published.Add(method);
				}

		return published.ToImmutable();
	}

	/// <summary>Every question the grammar's C# names could give rise to.</summary>
	/// <param name="locationType">
	/// The interface <c>[Gram(…, LocationType = …)]</c> named, where one was named. What is
	/// asked of it is its settable properties — the <c>Span</c> among them says what a
	/// location is written as — and, for every type the grammar declares, whether that type
	/// is one of its implementors. The same superset as the rest of this file: a grammar
	/// naming nothing asks nothing extra.
	/// </param>
	public static ImmutableArray<Question> Of(GrammarFile file, string? locationType = null)
	{
		var imports    = new List<string>();
		var names      = new List<Question>();
		var declared   = new List<string>();
		var known      = new HashSet<string>(StringComparer.Ordinal);
		var externals  = new List<string>();
		var called     = new List<string>();
		var predicates = new List<string>();
		var producers  = new List<(string Method, string Against)>();
		var contexts   = new List<string>();
		var contracts  = new List<string>();
		var bindings   = new HashSet<string>(StringComparer.Ordinal);
		var fragments  = new HashSet<string>(StringComparer.Ordinal);

		var aliases = HostAliases.Of(file);

		Collect(file.Usings, file.Decls);

		// A parameterized rule declaring `: item[]` becomes `T[]` where it is called, and
		// `T[]` is a name the grammar never writes — the argument is a rule and the array
		// is the parameter's. So every declared type gets its array form here, which is
		// what a call site could specialize one into. The same superset as the rest of
		// this file, and the alternative is a question nobody foresaw: this was GRAM0001,
		// "the question collector did not foresee the type question for 'int[]'", for a
		// rule declared `: Number[]` whose body was a call to `List(Number, ',')`.
		foreach (var type in declared.ToArray())
			if (!type.EndsWith("[]", StringComparison.Ordinal))
				Declare(type + "[]");

		var questions = ImmutableHashSet.CreateBuilder<Question>();

		foreach (var contract in contracts)
			foreach (var type in declared.Concat(["string", "byte[]"]))
				foreach (var source in new[] { type }.Concat(imports.Select(import => import + "." + type)))
					foreach (var target in new[] { contract }.Concat(imports.Select(import => import + "." + contract)))
						questions.Add(Question.Fits(source, target));

		// Every declared type against every other. A rebinding is checked by asking whether
		// what replaces a rule produces something the replaced one's callers can still use
		// (§5.1), which pairs two declared types the way nothing else here does — and a
		// rebinding that changes a type is exactly what a `with` on a publication is for, so
		// the pair has to be foreseen rather than discovered in a consumer's build. §4.1 case 2
		// asks which of the grammar's own result types fit into a sequence's element type, after
		// binding, and every element type is a declared type as well (Type below), so those
		// pairs are among these. One question for each type and not one for each pair: see
		// Question.Fitting.
		foreach (var type in declared)
			questions.Add(Question.FitsAmong(type));

		// Whether each is a class rather than a struct: a value kept in a `T?` local is handed to
		// a parameter of `T` with a cast only where `T?` is a Nullable<T>, and the emitter has no
		// other way of knowing which. Bare and under each import, the way a type name is asked.
		// An array is a class whatever it holds, and is not asked about.
		foreach (var type in declared)
		{
			if (type.EndsWith("[]", StringComparison.Ordinal))
				continue;

			questions.Add(Question.References(type));

			foreach (var import in imports)
				questions.Add(Question.References(import + "." + type));

			// Whether a located rule's `Nullable<…>` is the framework's, which has nothing to be
			// told where it was written on, or a class of the grammar's own that is called so.
			if (type.StartsWith("Nullable<",                StringComparison.Ordinal) ||
				type.StartsWith("System.Nullable<",         StringComparison.Ordinal) ||
				type.StartsWith("global::System.Nullable<", StringComparison.Ordinal))
			{
				questions.Add(Question.IsFrameworkNullable(type));

				foreach (var import in imports)
					questions.Add(Question.IsFrameworkNullable(import + "." + type));
			}
		}

		// Both ways round, because the effective contract is whichever of them satisfies the
		// rest and that is what the answers are for deciding.
		foreach (var one in contexts)
			foreach (var other in contexts)
				if (one != other)
					questions.Add(Question.Fits(one, other));

		// And whether each can be put back as it was, which is what lets a refused input be
		// read a second time over a context the first reading wrote into (§7.7).
		foreach (var one in contexts)
			questions.Add(Question.Restores(one));

		// §7.3: a rule declaring a type may have it built from its captures, so what every
		// declared type can be built with is asked for. The same superset as the rest of
		// this file — a type that turns out to be built by a `=>` was asked about anyway.
		// Under each import as well, because a type is written the way C# would write it
		// beside a `using` and the grammar half searches the same way (§7.3).
		foreach (var type in declared)
		{
			questions.Add(Question.Builds(type));
			questions.Add(Question.Sets(type));

			foreach (var import in imports)
			{
				questions.Add(Question.Builds(import + "." + type));
				questions.Add(Question.Sets  (import + "." + type));
			}
		}

		if (locationType is not null)
		{
			questions.Add(new Question(locationType, Question.Exists));
			questions.Add(Question.Sets(locationType));

			// A declared type is written the way C# would write it beside a `using`, so the
			// pairing is asked the way a type name is asked: bare first, then under each
			// import. `@Statement` in a grammar importing `DotGram.Sql` is
			// `DotGram.Sql.Statement`, and only the second spelling resolves.
			foreach (var type in declared)
			{
				questions.Add(Question.Fits(type, locationType));

				foreach (var import in imports)
					questions.Add(Question.Fits(import + "." + type, locationType));
			}
		}

		foreach (var name in names)
		{
			questions.Add(name);

			// Asked unqualified first and then under each import, the way C# itself resolves.
			foreach (var import in imports)
				questions.Add(name with { Name = import + "." + name.Name });
		}

		// Not qualified under each import the way a type name is: a method is found by its
		// simple name, as the compiler binds it where the generated call stands
		// (RoslynSymbolResolver.CallSite), not by trying it beside each `using` in turn.
		//
		// And whether it can be called at all, which is asked of every one: the answer is what
		// says a method is missing about the grammar rather than about a generated file.
		// And whether the C# around a generated call answers to the name of each binding: a name read
		// in C# that is a binding and nothing else would not compile (GRAM4033).
		// Beside the aliases as well as the imports: an alias is a name that answers in the generated file.
		var usingTexts = imports.Concat(aliases.Select(static alias => alias.Directive)).ToArray();

		foreach (var bound in bindings)
			questions.Add(Question.Named(bound, usingTexts));

		foreach (var text in fragments)
			questions.Add(Question.UnboundIn(text, usingTexts));

		// And whether the generated file can take each alias at all, which it writes at its head.
		foreach (var alias in aliases)
			questions.Add(Question.AliasRefused(alias.Directive));

		foreach (var method in externals)
		{
			questions.Add(Question.ValueOf(method));
			questions.Add(Question.Recognizes(method));
		}

		foreach (var method in called)
			questions.Add(Question.Recognizes(method));

		foreach (var method in predicates)
			questions.Add(Question.Tests(method));

		foreach (var (method, against) in producers)
			questions.Add(Question.ValueOf(method, against));

		// Sorted, because what this is conceptually is a set and what it travels as is an
		// array compared element by element. Two runs that asked the same questions must
		// produce the same array or the incremental stage rebuilds for nothing, and the
		// enumeration order of a hash set is not a promise anybody made. Stable within one
		// process today; a contract now.
		//
		// And asked of what each alias stands for: the host is never given an alias, since the answers
		// are read back through a language that expands them the same way (AliasedSymbolResolver).
		return
		[
			.. questions
				.Select(question => Expanded(question, aliases))
				.Distinct()
				.OrderBy(static question => question.Name, StringComparer.Ordinal)
				.ThenBy (static question => question.Kind)
				.ThenBy (static question => question.Against ?? "", StringComparer.Ordinal),
		];

		void Collect(IReadOnlyList<Using> usings, IReadOnlyList<Decl> declarations)
		{
			foreach (var import in usings)
				if (import.IsHost && import.Alias is null && !imports.Contains(import.Name))
					imports.Add(import.Name);

			foreach (var declaration in declarations)
				switch (declaration)
				{
					case Decl.Rule(_, var parameters, var type, var body):
						Type(type);

						// A parameter declared with a C# type is a value (§4.2), and that
						// type is asked about like any other — by the check that what a
						// call passes for it is one. Missed until an example declared one:
						// every test that passes a value uses a resolver which answers
						// everything, so nothing asked the host until a real build did.
						foreach (var parameter in parameters)
							Type(parameter.Type);

						// And whether the C# around a generated call answers to each parameter's name: C# in
						// the rule that names a parameter standing for grammar binds to the host's member of
						// that name where there is one, and fails to compile where there is none (GRAM4058).
						foreach (var parameter in parameters)
							if (parameter.Type is not { IsHost: true })
								bindings.Add(parameter.Name);

						// And which names in each piece of the rule's C# that may name one of those bind to
						// nothing there: the C# compiler's answer, which knows what a lambda or a local in it
						// declares. Only the pieces whose names include a parameter's are asked about.
						if (parameters.Any(static parameter => parameter.Type is not { IsHost: true }))
							foreach (var part in GrammarNormalizer.InValues(body))
								if (part is Expr.HostFragment(var text) &&
									RoslynCSharpScanner.Instance.FreeNames(text) is var free &&
									parameters.Any(parameter => parameter.Type is not { IsHost: true } &&
										(free?.Contains(parameter.Name) ?? text.Contains(parameter.Name))))
								{
									fragments.Add(text);
								}

						Walk(body);

						// A rule's whole body being one bare @Name is §4.1 case 3 applied to a
						// value-returning external recognizer rather than to another rule — known
						// from syntax alone, both halves of it, unlike T itself.
						if (type is not null && body is Expr.Reference(true, var method, _))
							producers.Add((method, GrammarNormalizer.TypeName(type, CSharpLanguage.Instance)));

						break;

					// Every grammar in a composition declares the contract its own rules
					// were written against, and what is handed over has to satisfy all of
					// them at once (GRAM3019). Which pair the model ends up asking about
					// depends on which contract turns out to be the effective one, so every
					// pairing is asked for here — the same superset as §4.1's above.
					case Decl.Publish { ResultType: { } resultType }:
						Type(resultType);
						contracts.Add(GrammarNormalizer.TypeName(resultType, CSharpLanguage.Instance));
						break;

					case Decl.Context(var contract):

						Exists(contract);

						if (!contexts.Contains(contract.Name))
							contexts.Add(contract.Name);

						break;

					// Only whether it exists: the binder looks it up as it looks up a context's.
					case Decl.State(var marks):
						Exists(marks);
						break;

					case Decl.Namespace(_, _, var nested, var inner):
						Collect(nested, inner);
						break;
				}
		}

		void Type(TypeRef? type)
		{
			if (type is null)
				return;

			Exists(type);

			Declare(type.Name);

			// A sequence's element type is a type in its own right, and a rule declaring
			// `: T[]` may itself be an element of another sequence — as `T[]`, which is the
			// name the graph carries and therefore the name it asks about. Both spellings
			// go in: the element, because it is what a sequence collects, and the array,
			// because a rule whose value is one can be an operand of another sequence.
			if (type.IsSequence)
				Declare(type.Name + "[]");
		}

		// Each name once, in the order first met: a grammar of a thousand rules declares a
		// few hundred types.
		void Declare(string type)
		{
			if (known.Add(type))
				declared.Add(type);

			// A type written by an alias is also the type it names, which is what the host is asked of.
			var named = HostAliases.Expand(type, aliases);

			if (known.Add(named))
				declared.Add(named);
		}

		// Whether a type exists, asked the way the binder asks it: a generic one as its
		// definition and then each argument, since no host can answer for the spelling. Asked
		// bare and under each import (the names loop above), which is also what the graph asks
		// of every C# type a declaration writes, to tell which spelling a name binds to before
		// it asks whether that one is a class: a struct nested in the host shadows an imported
		// class of the same name (GrammarNormalizer.ReferenceTypes).
		void Exists(TypeRef type)
		{
			names.Add(new Question(type.Definition, Question.Exists));

			foreach (var argument in type.TypeArguments)
				Exists(argument);
		}

		void Walk(Expr expression)
		{
			switch (expression)
			{
				// C# values and methods are deliberately not questions for the generator.
				// Walk only the recognizing half of a construction; the compiler owns its
				// value and every guard.
				case Expr.Bind(var bound, _):
					bindings.Add(bound);
					break;

				case Expr.Construct(var pattern, _):
					Walk(pattern);
					return;

				case Expr.Switch(_, var cases):
					foreach (var branch in cases) Walk(branch.Body);
					return;

				case Expr.Guard:
					return;

				case Expr.Reference(false, _, var typeArguments):
					foreach (var argument in typeArguments)
						Type(argument);

					break;

				// A bare @Name in operand position may be §7.1's third row — a value
				// overload — rather than its second, and only the host can tell. Never
				// reached for [@Name] (ElementSet has no children) or for a when/=> value
				// (Guard/Construct already returned above), so this is exactly the
				// external-recognizer-as-operand shape.
				// Whether it can be called is asked as the call writes it, with its type arguments: a
				// call of `F<int>` passes over every method of the name that is not generic.
				case Expr.Reference(true, var method, var typeArguments):
					externals.Add(method);

					if (typeArguments.Count > 0)
						called.Add(GrammarNormalizer.ExternalName(expression, CSharpLanguage.Instance));

					break;

				// And [@Name], its first row: a predicate over one character, which is asked
				// about for the same reason — whether there is one to call at all.
				case Expr.ElementSet(_, var items):
					foreach (var item in items)
						if (item is Elem.Ref(Expr.Reference(true, var predicate, _)))
							predicates.Add(predicate);

					break;
			}

			foreach (var child in Dump.Children(expression))
				Walk(child);
		}
	}

	/// <summary>
	/// A question with the aliases in its types replaced by what they stand for: the answer to the question
	/// asked of a language that expands them (<see cref="ITargetLanguage.WithAliases"/>) is looked up by that.
	/// </summary>
	static Question Expanded(Question question, IReadOnlyList<HostAlias> aliases)
	{
		if (aliases.Count == 0)
			return question;

		return question.Kind switch
		{
			Question.CSharpName or Question.CSharpUnbound or Question.CSharpAlias => question,
			Question.Exists                               => question with { Name = HostAliases.ExistenceOf(question.Name, aliases) },
			Question.Assignability                        => question with
			{
				Name    = HostAliases.Expand(question.Name, aliases),
				Against = HostAliases.Expand(question.Against!, aliases),
			},
			Question.ExternalValue                        => question with
			{
				Against = question.Against is null ? null : HostAliases.Expand(question.Against, aliases),
			},
			Question.ExternalMethod                       => question,
			_                                             => question with { Name = HostAliases.Expand(question.Name, aliases) },
		};
	}

	/// <summary>Asks the host, once per question.</summary>
	public static ImmutableArray<Answer> Ask(ImmutableArray<Question> questions, ISymbolResolver resolver)
	{
		var answers = ImmutableArray.CreateBuilder<Answer>(questions.Length);

		// What a Fitting question is asked against: the names of all of them.
		var among = questions.Where(static question => question.Kind == Question.Fitting).Select(static question => question.Name).ToArray();

		foreach (var question in questions)
			answers.Add(question.Kind switch
			{
				Question.Assignability =>
					new Answer(question, resolver.IsAssignable(question.Name, question.Against!)),

				Question.Constructors => new Answer(
					question,
					resolver.TryResolveConstructors(question.Name, out var constructors),
					Shapes(constructors)),

				Question.Properties => new Answer(
					question,
					resolver.TryResolveSettableProperties(question.Name, out var properties),
					default,
					new EquatableArray<ObjectMember>([.. properties])),

				Question.Exists => new Answer(question, resolver.TypeExists(question.Name)),

				Question.ExternalValue =>
					resolver.TryResolveExternalValue(question.Name, question.Against, out var valueType) switch
					{
						ExternalValueResolution.Found     => new Answer(question, true, ExternalType: valueType),
						ExternalValueResolution.Ambiguous => new Answer(question, false, ExternalAmbiguous: true),
						_                                 => new Answer(question, false),
					},

				Question.ExternalMethod => new Answer(question, true, Method: resolver.ResolveExternalMethod(question.Name, question.Role)),
				Question.Rewinds        => new Answer(question, resolver.Rewinds(question.Name)),
				Question.ReferenceType  => new Answer(question, resolver.IsReferenceType(question.Name)),
				Question.NullableType   => new Answer(question, resolver.IsNullable(question.Name)),
				Question.Fitting        => new Answer(question, true, Fits: Fitted(question.Name, among, resolver)),
				Question.CSharpName     => new Answer(question, resolver is not ICSharpNames names || names.Answers(question.Name, Question.Usings(question))),
				Question.CSharpAlias    => new Answer(question, resolver is ICSharpNames aliases && aliases.AliasRefused(question.Name)),
				Question.CSharpUnbound  => (resolver as ICSharpNames)?.UnboundIn(question.Name, Question.Usings(question)) is { } unbound
					? new Answer(question, true, Unbound: new EquatableArray<string>([.. unbound.OrderBy(static one => one, StringComparer.Ordinal)]))
					: new Answer(question, false),

				_ => throw new InvalidOperationException($"Unknown question kind {question.Kind}."),
			});

		return answers.ToImmutable();
	}

	/// <summary>The names in <paramref name="among"/> other than <paramref name="type"/> that it fits.</summary>
	static EquatableArray<string> Fitted(string type, string[] among, ISymbolResolver resolver)
	{
		var fits = ImmutableArray.CreateBuilder<string>();

		foreach (var other in among)
			if (!string.Equals(other, type, StringComparison.Ordinal) && resolver.IsAssignable(type, other))
				fits.Add(other);

		return new EquatableArray<string>(fits.ToImmutable());
	}

	/// <summary>The host's answer as something that compares by value.</summary>
	static EquatableArray<EquatableArray<MethodParameter>> Shapes(
		IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
	{
		var shapes = ImmutableArray.CreateBuilder<EquatableArray<MethodParameter>>(constructors.Count);

		foreach (var constructor in constructors)
			shapes.Add(new EquatableArray<MethodParameter>([.. constructor]));

		return new EquatableArray<EquatableArray<MethodParameter>>(shapes.ToImmutable());
	}
}

/// <summary>
/// A resolver that consults a list of answers rather than a compilation.
/// </summary>
/// <remarks>
/// What the binder talks to once the questions have been asked, so that nothing
/// downstream of it holds a <c>Compilation</c> and everything downstream of it can be
/// cached. Asked something that was not collected it answers no — which would be a
/// wrong answer, so <see cref="Missed"/> records it and a test insists the list is empty.
/// </remarks>
sealed class AnsweredSymbolResolver(ImmutableArray<Answer> answers) : ISymbolResolver, ICSharpNames
{
	readonly Dictionary<Question, Answer> _answers = Index(answers);

	readonly Dictionary<string, HashSet<string>> _fits = Fitting(answers);

	static Dictionary<Question, Answer> Index(ImmutableArray<Answer> answers)
	{
		var index = new Dictionary<Question, Answer>();

		foreach (var answer in answers)
			index[answer.Asked] = answer;

		return index;
	}

	/// <summary>What each declared type was found to fit, by its name.</summary>
	static Dictionary<string, HashSet<string>> Fitting(ImmutableArray<Answer> answers)
	{
		var fits = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

		foreach (var answer in answers)
			if (answer.Asked.Kind == Question.Fitting)
				fits[answer.Asked.Name] = new HashSet<string>(answer.Fits.Items, StringComparer.Ordinal);

		return fits;
	}

	public bool TypeExists(string qualifiedName)
	{
		if (Unforeseen(new Question(qualifiedName, Question.Exists)) && Present(qualifiedName) is { } present)
			return TypeExists(present);

		return Look(new Question(qualifiedName, Question.Exists)).Yes;
	}

	public bool IsAssignable(string from, string to)
	{
		if (string.Equals(from, to, StringComparison.Ordinal))
			return true;

		// A pair asked as a pair first, and then a pair of two declared types, which was asked
		// as one question for each and is answered by whether the one's answer lists the other.
		if (_answers.TryGetValue(Question.Fits(from, to), out var answer))
			return answer.Yes;

		if (_fits.TryGetValue(from, out var fits) && _fits.ContainsKey(to))
			return fits.Contains(to);

		// A type a grammar writes to be absent, `@T?` or `@T?[]`, is asked about as the type itself (TypeRef.IsOptional):
		// where the pair was not foreseen as written, it is answered as that pair, and a value that may be absent fits only
		// where absence may stand too, an array's elements against an array's.
		var fromValue = Present(from);
		var toValue   = Present(to);

		if ((fromValue ?? toValue) is not null)
		{
			if (fromValue is not null && toValue is null && IsArray(from) == IsArray(to))
				return false;

			return IsAssignable(fromValue ?? from, toValue ?? to);
		}

		return Look(Question.Fits(from, to)).Yes;

		static bool IsArray(string type)
		{
			return type.EndsWith("[]", StringComparison.Ordinal);
		}
	}

	/// <summary>
	/// The type itself of a spelling a grammar writes to be absent: <c>T</c> of <c>T?</c>, <c>T[]</c> of <c>T?[]</c>; null for
	/// any other. The collector asks about the type a declaration names, not about its absence.
	/// </summary>
	static string? Present(string type)
	{
		if (type.EndsWith("?[]", StringComparison.Ordinal))
			return type.Substring(0, type.Length - "?[]".Length) + "[]";

		return type.EndsWith("?", StringComparison.Ordinal) ? type.Substring(0, type.Length - 1) : null;
	}

	/// <summary>Whether a question was not foreseen, which a spelling written to be absent is then asked as the type itself.</summary>
	bool Unforeseen(Question question)
	{
		return !_answers.ContainsKey(question);
	}

	public bool Rewinds(string qualifiedName)
	{
		return Look(Question.Restores(qualifiedName)).Yes;
	}

	/// <remarks>Yes for a name nobody foresaw: the answer only ever withholds a refusal.</remarks>
	bool ICSharpNames.Answers(string name, IReadOnlyList<string> usings)
	{
		return !_answers.TryGetValue(Question.Named(name, usings), out var answer) || answer.Yes;
	}

	/// <remarks>No for an alias nobody foresaw: nothing is refused for a guess.</remarks>
	bool ICSharpNames.AliasRefused(string directive)
	{
		return _answers.TryGetValue(Question.AliasRefused(directive), out var answer) && answer.Yes;
	}

	/// <remarks>Null for a piece nobody foresaw, or one the host could not bind: nothing is refused for it.</remarks>
	IReadOnlyCollection<string>? ICSharpNames.UnboundIn(string expression, IReadOnlyList<string> usings)
	{
		return _answers.TryGetValue(Question.UnboundIn(expression, usings), out var answer) && answer.Yes
			? answer.Unbound.Items
			: null;
	}

	/// <remarks>
	/// Unlike the rest, a name nobody foresaw is answered no rather than thrown: a no keeps a
	/// cast that compiles for every type, so here a guess is cheap where everywhere else it
	/// would be a wrong answer. A type an external recognizer hands back is such a name.
	/// </remarks>
	public bool IsReferenceType(string qualifiedName)
	{
		return _answers.TryGetValue(Question.References(qualifiedName), out var answer) && answer.Yes;
	}

	/// <remarks>No for a name nobody foresaw, as for <see cref="IsReferenceType"/>.</remarks>
	public bool IsNullable(string qualifiedName)
	{
		return _answers.TryGetValue(Question.IsFrameworkNullable(qualifiedName), out var answer) && answer.Yes;
	}

	public bool TryResolveSettableProperties(string qualifiedName, out IReadOnlyList<ObjectMember> properties)
	{
		if (Unforeseen(Question.Sets(qualifiedName)) && Present(qualifiedName) is { } present)
			return TryResolveSettableProperties(present, out properties);

		var answer = Look(Question.Sets(qualifiedName));

		properties = answer.Properties.Items;

		return answer.Yes;
	}

	public bool TryResolveConstructors(
		string qualifiedName, out IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
	{
		if (Unforeseen(Question.Builds(qualifiedName)) && Present(qualifiedName) is { } present)
			return TryResolveConstructors(present, out constructors);

		var answer = Look(Question.Builds(qualifiedName));
		var found  = new List<IReadOnlyList<MethodParameter>>();

		foreach (var shape in answer.Constructors.Items)
			found.Add(shape.Items);

		constructors = found;

		return answer.Yes;
	}

	public ExternalValueResolution TryResolveExternalValue(string methodName, string? against, out string? valueType)
	{
		var answer = Look(Question.ValueOf(methodName, against));

		valueType = answer.ExternalType;

		return answer.Yes ? ExternalValueResolution.Found
			: answer.ExternalAmbiguous ? ExternalValueResolution.Ambiguous
			: ExternalValueResolution.NotFound;
	}

	public ExternalMethodResolution ResolveExternalMethod(string methodName, ExternalMethodRole role)
	{
		return Look(role == ExternalMethodRole.Predicate ? Question.Tests(methodName) : Question.Recognizes(methodName)).Method;
	}

	/// <summary>
	/// The answer, or a failure — never a guess.
	/// </summary>
	/// <remarks>
	/// A question nobody foresaw cannot be answered here: the host is no longer in reach,
	/// and answering "no" would be a wrong answer rather than a slow one — a grammar
	/// refused for naming a type that exists. Throwing reaches the consumer as CS8785 and
	/// no parser, which is bad but visible; the alternative is a diagnostic they cannot
	/// act on about a type they spelled correctly.
	/// </remarks>
	Answer Look(Question question)
	{
		return _answers.TryGetValue(question, out var answer)
			? answer
			: throw new InvalidOperationException(
				$"The question collector did not foresee the type question for '{question.Name}' " +
				$"(kind {question.Kind}). This is a defect in DotGram.Generation.Questions, not in the grammar.");
	}
}
