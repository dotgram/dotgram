using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// What each rule's value is, and how it is arrived at.
/// </summary>
/// <remarks>
/// <para>
/// Five ways, and the order between them is the language's rather than this file's: a
/// rule that wrote a <c>=&gt;</c> has said it, a sequence result collects (§4.1 case 2),
/// a rule typed as another takes that one's value (§4.1 case 3), and a declared type is
/// filled by its constructor or written into (§7.3, in that order).
/// </para>
/// <para>
/// What they have in common is the shape of the answer: every one of them ends as a
/// <see cref="Construction"/> on an alternative, so nothing downstream has to know which
/// way was taken — the machine numbers the captures, gives them up on a failed
/// alternative and rebuilds them at the accepting state, the same for all five.
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	static IReadOnlyList<Node> ValueAlternatives(Node body)
	{
		return body is Node.Choice(var nodes) ? nodes : [body];
	}

	/// <summary>
	/// The C# type a rule declared for itself, if it declared one.
	/// </summary>
	/// <remarks>
	/// Only a C# type: <c>: @T</c> and the keywords that are always C# (§2). A type that
	/// names a rule is §4.1 case 3 and is not built, so it is left for the rule's own
	/// value to be worked out from its captures.
	/// </remarks>
	void ComputeTypes()
	{
		foreach (var rule in _rules)
		{
			if (rule.Declaration?.Type is not { } type)
				continue;

			// A type that may be absent already, the framework's Nullable<T>, is not made so again: C# has no `int??` (CS0453).
			if (type.IsOptional && (type.IsHost || IsTypeKeyword(type.Name)) &&
				_language.IsOptionalAsWritten(type.Name, type.TypeArguments.Count > 0 ? type.Definition : null, Imports(_model.Root)))
			{
				Report(
					UnbuiltRuleType,
					$"'{rule.Name}' declares its type as '{type.Name}?', and '{type.Name}' may be absent already: write it without '?'.",
					type.At);

				// Read as written without the '?', so that what follows is said of the rule as it would be.
				_types[rule] = TypeName(type with { IsOptional = false });

				continue;
			}

			if (type.IsHost || IsTypeKeyword(type.Name))
			{
				_types[rule] = TypeName(type);

				if (type.IsOptional)
					_absent.Add(_language.OptionalOf(type.Name));

				continue;
			}

			// A value that may be absent is a C# value: what a rule hands on as another's is that rule's (§4.1 case 3),
			// and a rule's value is never absent but where its type says so.
			if (type.IsOptional)
			{
				Report(
					UnbuiltRuleType,
					$"'{rule.Name}' declares its type as '{type.Name}?', and only a {HostLanguage} type may be absent: " +
					$"write it '@T?' (§4.1).",
					type.At);

				continue;
			}

			// §4.1 case 3: `A : B` says A's value is B's. Nothing here knows how to make
			// that true, and what happened before this was worse than not knowing — the
			// declaration was dropped and A got a type generated from its own captures, so
			// a rule said one thing and meant another with nothing to read about it.
			// A rule taking the parameter as its type is §4.2 rather than §4.1 case 3: each
			// specialization has one concrete argument, so there is an answer, and lowering
			// wrote down what to ask. The template itself is not in `_rules`.
			// §4.2: the parameter's type, which lowering wrote down per specialization. The
			// template itself is not in `_rules`, so nothing is reported about it here.
			if (rule.Declaration.Params.Any(one => one.Name == type.Name))
				continue;

			// A specialization has answered this already, against the rules it actually
			// calls rather than the ones its namespace names (§5.1). Looking the name up
			// again here would undo that.
			if (_produces.ContainsKey(rule))
				continue;

			// §4.1 case 3: `A : B` says A's value is B's. Recorded the same way and
			// resolved with the rest — a rule named in type position is a rule whose type
			// this one takes.
			if (rule.Namespace.LookupQualified(type.Name) is { } produced)
			{
				_produces[rule] = (produced, type.IsSequence);

				continue;
			}

			Report(
				UnbuiltRuleType,
				$"'{rule.Name}' declares its type as '{type.Name}', which is neither a {HostLanguage} type " +
				$"nor a rule in view. §4.1 case 3 takes the value of a rule named here; a {HostLanguage} type " +
				"is written with '@'.",
				type.At);
		}

		ResolveProduced();
	}

	/// <summary>
	/// The alternatives of a body, each built as the text or the bounds the rule matched: what the extent is, written as
	/// a construction, for a rule whose captures are read and so are kept.
	/// </summary>
	/// <remarks>
	/// In a rule whose value may be absent (<c>@string?</c>, <c>@SourceSpan?</c>), an alternative that reads nothing whatever
	/// the input is null instead (§4.1).
	/// </remarks>
	Node Extended(Node body, string expression, bool absent = false)
	{
		return Rebuilt(body, [.. ValueAlternatives(body).Select(alternative => new Node.Construct(
			alternative, new Construction.Expression(absent && YieldsNothing(alternative) ? "null" : expression)))]);
	}

	/// <summary>
	/// The name of the type the grammar generates for a rule, where it will generate one: a rule that
	/// declares no type, captures, and builds nothing of its own (§4.1 case 3). Null for any other.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Asked where another rule takes this one's type, <c>Swapped : Pair</c>, before the results are
	/// worked out; <see cref="CheckNamedTypes"/> holds the answer to what they turned out to be. The
	/// type is spelled as the class it is nested in reads it, the rule's identifier, which is what
	/// <see cref="Emit.ResultTypes"/> calls it unless that name is taken, and a name the grammar
	/// writes may not be (GRAM5018).
	/// </para>
	/// <para>
	/// It used to be <c>string</c>, the text such a rule matched: a rule typed by it was handed a value
	/// of the generated type and declared to give back a string, and the generated file did not
	/// compile (CS0029).
	/// </para>
	/// </remarks>
	string? GeneratedTypeOf(RuleSymbol rule)
	{
		if (GeneratedNameOf(rule) is not { } name)
			return null;

		_namedTypes[name] = rule;

		return name;
	}

	/// <summary>The same, asked without the grammar's naming it.</summary>
	string? GeneratedNameOf(RuleSymbol rule)
	{
		// A rule that declared its extent generates no type for its names, whatever they turn out to be (DecideExtents).
		if (rule.Declaration is null || _types.ContainsKey(rule) || _produces.ContainsKey(rule) || _extents.ContainsKey(rule) ||
			!_bodies.TryGetValue(rule, out var body) || !HasCapture(body) || Constructs(body).Any())
			return null;

		return _language.GeneratedTypeName(rule);
	}

	/// <summary>
	/// The rules whose generated type the grammar names, by that name: a rule typed by one
	/// (<see cref="GeneratedTypeOf"/>) and a construction that builds one (<c>=&gt; Pair(a, b)</c>).
	/// </summary>
	readonly Dictionary<string, RuleSymbol> _namedTypes = new(StringComparer.Ordinal);

	/// <summary>Whether the grammar generates a type for this rule, made from its captures (§4.1 case 3).</summary>
	bool HasGeneratedType(RuleSymbol rule)
	{
		return !_types.ContainsKey(rule) && _results.TryGetValue(rule, out var members) && members.Count > 0;
	}

	/// <summary>
	/// What a capture holds, as the generated code declares it: a rule's declared type, the type the
	/// grammar generates for it, or text; and a sequence of that where it collects.
	/// </summary>
	string TypeOf(ResultMember member)
	{
		var type = member.Rule is not { } rule ? _language.Spelling(KnownType.Text)
			: _types.TryGetValue(rule, out var declared) ? declared
			: HasGeneratedType(rule) ? _language.GeneratedTypeName(rule)
			: _language.Spelling(KnownType.Text);

		return member.IsSequence ? _language.SequenceOf(type) : type;
	}

	/// <summary>
	/// Whether a rule of type <paramref name="to"/> hands on a value of <paramref name="from"/> as its own (§4.1 case 3): one
	/// whose type fits, where a value that may be absent (<c>: @T?</c>) is asked as the value it is where it is not, and is
	/// held only by a type that may be absent too.
	/// </summary>
	bool Holds(string to, string from)
	{
		var toValue   = AbsentOf(to);
		var fromValue = AbsentOf(from);

		if (fromValue is not null && toValue is null)
			return false;

		return _language.Fits(fromValue ?? from, toValue ?? to);
	}

	/// <summary>
	/// Whether a value of one type can certainly not be put where the other is declared, as far as
	/// the grammar can tell without the host.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Only between types whose every conversion is known here: the types the grammar generates,
	/// which declare none; C#'s own types written by their keywords, which no grammar can shadow;
	/// and arrays of those. A conversion may be declared on either side, so a type of the host's on
	/// either side — a <c>Box</c> with an <c>implicit operator Box(Pair)</c>, a <c>String</c> of its own
	/// with one from <c>string[]</c> — is the C# compiler's to judge, on the grammar's line (§7.6).
	/// </para>
	/// <para>
	/// Between two of them the answer is no where one is text or a generated type and the other a
	/// different one, or one is an array and the other is not; between two of C#'s value types, where
	/// C# has no implicit conversion from the one to the other (<c>long</c> to <c>int</c> is explicit
	/// only, <c>bool</c> converts to no number); never where the target is <c>object</c>. Arrays of
	/// value types convert only where the elements are the same type.
	/// </para>
	/// </remarks>
	bool CannotHold(string to, string from)
	{
		return CannotHold(to, from, false);
	}

	bool CannotHold(string to, string from, bool elements)
	{
		to   = Plain(to);
		from = Plain(from);

		if (!Known(to) || !Known(from) || to == from || IsKeyword(to, KnownType.Object))
			return false;

		var toElement   = _language.ElementOf(to);
		var fromElement = _language.ElementOf(from);

		if (toElement is not null && fromElement is not null)
			return CannotHold(toElement, fromElement, true);

		if (toElement is null != fromElement is null)
			return true;

		// The bounds a grammar reads are the generator's own type too: nothing converts to or from them but themselves.
		if (Span(to) || Span(from))
			return !(Span(to) && Span(from));

		if (IsKeyword(to, KnownType.Text) || IsKeyword(from, KnownType.Text) || Generated(to) || Generated(from))
			return true;

		var toKind   = _language.Classify(to,   out _);
		var fromKind = _language.Classify(from, out _);

		return toKind is >= KnownType.Boolean and <= KnownType.NUInt &&
			fromKind is >= KnownType.Boolean and <= KnownType.NUInt &&
			(elements || !ImplicitlyConverts(fromKind, toKind));

		bool Span(string type)
		{
			return _language.Classify(type, out _) == KnownType.SourceSpan;
		}

		bool Known(string type)
		{
			return _language.ElementOf(type) is { } element
				? Known(element)
				: IsTypeKeyword(type) || Span(type) || Generated(type);
		}

		// Asked once the results are known, which is when the set is made; once, since a grammar of
		// several hundred rules asks for every construction that hands a capture back. Only of the
		// rules that stay: one nothing reaches is pruned and its type never written, and the name may
		// be a type of the host's, with conversions of its own.
		bool Generated(string type)
		{
			_generatedNames ??= [.. Kept().Where(HasGeneratedType).Select(_language.GeneratedTypeName)];

			return _generatedNames.Contains(type);
		}

		// `global::System.String` is `string` whatever the grammar imports; `String` or `System.String`
		// alone may be a type of the host's, and is left alone.
		string Plain(string type)
		{
			var kind = _language.Classify(type, out var form);

			return kind is KnownType.Text or KnownType.Object && form == TypeSpellingForm.Global ? _language.Spelling(kind) : type;
		}
	}

	/// <summary>
	/// Whether C# converts a value of one of its value types to another implicitly: the identity and the
	/// implicit numeric conversions of the language specification (§10.2.3), nothing to or from <c>bool</c>.
	/// </summary>
	static bool ImplicitlyConverts(KnownType from, KnownType to)
	{
		if (from == to)
			return true;

		return from switch
		{
			KnownType.SByte  => to is KnownType.Int16 or KnownType.Int32 or KnownType.Int64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt,
			KnownType.Byte   => to is KnownType.Int16 or KnownType.UInt16 or KnownType.Int32 or KnownType.UInt32 or KnownType.Int64 or KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt or KnownType.NUInt,
			KnownType.Int16  => to is KnownType.Int32 or KnownType.Int64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt,
			KnownType.UInt16 => to is KnownType.Int32 or KnownType.UInt32 or KnownType.Int64 or KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt or KnownType.NUInt,
			KnownType.Int32  => to is KnownType.Int64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt,
			KnownType.UInt32 => to is KnownType.Int64 or KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NUInt,
			KnownType.Int64  => to is KnownType.Single or KnownType.Double or KnownType.Decimal,
			KnownType.UInt64 => to is KnownType.Single or KnownType.Double or KnownType.Decimal,
			KnownType.Char   => to is KnownType.UInt16 or KnownType.Int32 or KnownType.UInt32 or KnownType.Int64 or KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt or KnownType.NUInt,
			KnownType.Single => to is KnownType.Double,
			KnownType.NInt   => to is KnownType.Int64 or KnownType.Single or KnownType.Double or KnownType.Decimal,
			KnownType.NUInt  => to is KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal,
			_                => false,
		};
	}

	/// <summary>The identifiers of the types the grammar generates (<see cref="CannotHold"/>).</summary>
	HashSet<string>? _generatedNames;

	/// <summary>
	/// The generated types the grammar names — a rule typed by another's, <c>Swapped : Pair</c>, and a
	/// construction <c>=&gt; Pair(a, b)</c> — held to what the rule they are made for turned out to be,
	/// and the values a construction builds one from held to its captures.
	/// </summary>
	void CheckNamedTypes()
	{
		foreach (var rule in _rules)
		{
			if (rule.Declaration?.Type is not { IsHost: false } written ||
				!_types.TryGetValue(rule, out var type) ||
				!_namedTypes.TryGetValue(_language.ElementOf(type) ?? type, out var named) ||
				HasGeneratedType(named))
				continue;

			Report(
				ConstructionTypeMismatch,
				$"'{rule.Name}' takes the type of '{named.Name}', and the grammar generates none for it: '{named.Name}' " +
				"builds its value with a '=>' of its own or captures nothing (§4.1).",
				written.At);
		}

		foreach (var (within, rule, call) in _built)
		{
			if (!HasGeneratedType(rule))
			{
				Report(
					ConstructionTypeMismatch,
					$"'{rule.Name}(…)' names a rule, and builds the type the grammar generates for it, which it " +
					$"generates for a rule that captures and says nothing of its value; '{rule.Name}' " +
					(_types.TryGetValue(rule, out var declared) ? $"declares its type, '{declared}'." : "captures nothing.") +
					$" A {HostLanguage} type or method is written with '@' (§2).",
					call.At);

				continue;
			}

			var members   = _results[rule];
			var arguments = call.Arguments;

			if (arguments.Count != members.Count)
			{
				Report(
					ConstructionTypeMismatch,
					$"'{rule.Name}(…)' is handed {arguments.Count} value{(arguments.Count == 1 ? "" : "s")}, and the " +
					$"type the grammar generates for '{rule.Name}' is built from its {members.Count} " +
					$"capture{(members.Count == 1 ? "" : "s")}, in the order the rule writes them: " +
					string.Join(", ", members.Select(static member => member.Name)) + ".",
					call.At);

				continue;
			}

			if (!_results.TryGetValue(within, out var own))
				continue;

			for (var i = 0; i < arguments.Count; i++)
			{
				if (arguments[i] is not Expr.Reference(false, var name, { Count: 0 }) ||
					own.FirstOrDefault(member => member.Name == name) is not { Element: null } held ||
					members[i].Element is not null)
					continue;

				var from = TypeOf(held);
				var to   = TypeOf(members[i]);

				if (CannotHold(to, from))
					Report(
						ConstructionTypeMismatch,
						$"'{name}' holds {from}, and '{members[i].Name}' of the type '{rule.Name}' is made of holds {to}.",
						arguments[i].At);
			}
		}
	}

	/// <summary>
	/// A construction that hands a capture back as the rule's value, held to the type the rule declares:
	/// <c>Items : @string[] = items: (Item &amp; ';')* =&gt; @(items)</c> hands back text where an array is
	/// declared. Said on the construction rather than by the C# compiler in the generated file.
	/// </summary>
	/// <remarks>
	/// Only what the grammar can tell without the host (<see cref="CannotHold"/>), and only a capture
	/// handed back whole, <c>=&gt; x</c> or <c>=&gt; @(x)</c>: what a C# expression makes of it is the
	/// C# compiler's question. A fold is left out, whose steps are handed the value so far.
	/// </remarks>
	void CheckConstructionTypes()
	{
		foreach (var rule in _rules)
		{
			// A clone or a specialization is left out: its declaration is checked as written, and what a
			// rebinding changes in it is told where the rebinding is (GRAM4014).
			if (rule.Declaration is null || rule.Name != rule.Declaration.Name || _folds.ContainsKey(rule) ||
				!_types.TryGetValue(rule, out var type) || !_results.TryGetValue(rule, out var members) ||
				!_bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var alternative in ValueAlternatives(body))
			{
				if (alternative is not Node.Construct(_, Construction.Expression(var text, var at)) ||
					_language.SoleName(text, SoleNameRule.EveryBracketIdentifier) is not { } name ||
					members.FirstOrDefault(member => member.Name == name) is not { Element: null } held)
					continue;

				var from = TypeOf(held);

				// A capture of a name that resolved to nothing holds nothing yet: what it would hold is
				// unknown, and the name is told of already (GRAM3002).
				if (CannotHold(type, from) && !NodeWalk.Reading(alternative, _recoveries).Any(IsUnresolved))
					Report(
						ConstructionTypeMismatch,
						$"'{rule.Name}' is declared {type} and hands back '{name}', which holds {from}. Capture what " +
						$"holds the declared type, or build it from the capture in {HostLanguage}.",
						at >= 0 ? new Location(at, name.Length) : rule.Declaration.At);
			}
		}
	}

	/// <summary>
	/// Each alternative of a rule built by a constructor (§7.3), held to the parameters it fills: a
	/// capture the alternative does not make, or makes on some of its paths only, where the parameter
	/// admits nothing; and a capture whose value the parameter cannot hold, as far as the grammar can
	/// tell (<see cref="CannotTake"/>). And each alternative of a rule built by its properties, held to
	/// the <c>required</c> ones, and each capture it writes into one held to the property's type by the
	/// same test.
	/// </summary>
	/// <remarks>
	/// The constructor is chosen by the rule's captures, so one alternative that makes them all was
	/// enough for every other to be built by it too, and what they lacked surfaced as the C#
	/// compiler's error in the generated file, or as a constructor called with the wrong arguments.
	/// Said here on the alternative, or on the capture, in the grammar. Not where the host could not
	/// say what the parameters are: the C# compiler is then the only one who can.
	/// </remarks>
	void CheckConstructorArguments()
	{
		HashSet<RuleSymbol>? kept = null;

		foreach (var rule in _rules)
		{
			if (rule.Declaration is not { } declaration || !_types.TryGetValue(rule, out var type) ||
				!_results.TryGetValue(rule, out var members) || !_bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var alternative in ValueAlternatives(body))
			{
				// §7.3's second way leaves a property this alternative does not capture unwritten, which a
				// required one cannot be (CS9035).
				if (alternative is Node.Construct(var filled, Construction.Initializer(var bindings)))
				{
					if (!TrySettable(type, out var properties))
						continue;

					foreach (var binding in bindings)
					{
						if (!Captures(filled, binding.Capture))
						{
							if (properties.Any(property => property.Name == binding.Property && property.IsRequired))
								Report(
									UnbuiltConstruction,
									$"An alternative of '{declaration.Name}' does not capture '{binding.Capture}', and '{type}' " +
									$"requires '{binding.Property}'. Capture '{binding.Capture}' in this alternative too, or build " +
									"the value with '=>' (§7.3).",
									WithoutCapture(declaration, binding.Capture));

							continue;
						}

						// Only in a rule that is generated: one nothing reaches is pruned (Prune), its initializer is never
						// written, and the C# compiler never saw what it fills. The host spells a property's type with a
						// '?' exactly where the property may be nothing.
						if ((kept ??= Kept()).Contains(rule) &&
							properties.FirstOrDefault(property => property.Name == binding.Property) is { Name: not null } written &&
							members.FirstOrDefault(member => member.Name == binding.Capture) is { Element: null } held &&
							CannotTake(written.Type, _language.OptionalElementOf(written.Type) is not null, false, TypeOf(held)))
						{
							Report(
								ConstructionTypeMismatch,
								$"'{binding.Capture}' holds {TypeOf(held)}, and '{type}', which '{declaration.Name}' is built by, takes it " +
								$"as its property '{binding.Property}', which holds {written.Type}.",
								CaptureAt(declaration, binding.Capture));
						}
					}

					continue;
				}

				if (alternative is not Node.Construct(var made, Construction.Constructor(var arguments, { } parameters)))
					continue;

				for (var i = 0; i < arguments.Count; i++)
				{
					var parameter = parameters[i];

					if (arguments[i] is not { } name)
					{
						if (parameter.IsOptional || parameter.AdmitsNull || parameter.IsParams)
							continue;

						var missing = Covered(parameters, [.. members.Select(static member => member.Name)])![i];

						Report(
							UnbuiltConstruction,
							$"An alternative of '{declaration.Name}' does not capture '{missing}', and the constructor of " +
							$"'{type}' it is built by takes it as '{parameter.Name}', which has no default and cannot be " +
							$"null. Capture '{missing}' in this alternative too, give the parameter a default or a type " +
							"that can be null, or build the value with '=>' (§7.3).",
							WithoutCapture(declaration, missing));

						continue;
					}

					if (!Writes(made, name) && !parameter.AdmitsNull)
					{
						Report(
							UnbuiltConstruction,
							$"'{name}' is captured on some paths of this alternative of '{declaration.Name}' only, and the " +
							$"constructor of '{type}' takes it as '{parameter.Name}', which cannot be null. Capture it on " +
							"every path, give the parameter a type that can be null, or build the value with '=>' (§7.3).",
							CaptureAt(declaration, name));

						continue;
					}

					// A value that may be absent (`: @T?`) is held to the same as a capture made on some paths only, and an array
					// of such values to an array whose elements may be nothing.
					if (members.FirstOrDefault(member => member.Name == name) is { } captured && TypeOf(captured) is var holds &&
						(AbsentOf(holds) is not null && !parameter.AdmitsNull ||
							_language.ElementOf(holds) is { } elements && AbsentOf(elements) is not null &&
							_language.ElementOf(parameter.Type) is not null && !parameter.ElementsAdmitNull))
					{
						var whole = AbsentOf(holds) is not null;

						Report(
							UnbuiltConstruction,
							$"'{name}' holds '{holds}', {(whole ? "which" : "whose elements")} may be null (§4.1), and the constructor " +
							$"of '{type}' that '{declaration.Name}' is built by takes it as '{parameter.Name}', " +
							$"{(whole ? "which cannot be null" : "whose elements cannot be")}. Give the parameter a type that can be " +
							"null, or build the value with '=>' (§7.3).",
							CaptureAt(declaration, name));

						continue;
					}

					if (members.FirstOrDefault(member => member.Name == name) is { Element: null } held &&
						CannotTake(parameter.Type, parameter.AdmitsNull, parameter.IsParams, TypeOf(held)))
					{
						Report(
							ConstructionTypeMismatch,
							$"'{name}' holds {TypeOf(held)}, and the constructor of '{type}' that '{declaration.Name}' is " +
							$"built by takes it as '{parameter.Name}', which holds {parameter.Type}.",
							CaptureAt(declaration, name));
					}
				}
			}
		}
	}

	/// <summary>
	/// Whether a capture that holds <paramref name="holds"/> cannot be handed to a member of a host's type declared
	/// <paramref name="declared"/> — a parameter of the constructor a rule is built by, or a property it is built by
	/// (§7.3) — as far as the grammar can tell (<see cref="CannotHold"/>).
	/// </summary>
	/// <remarks>
	/// A member that may be nothing takes what its type without the '?' takes: an <c>int?</c> takes an <c>int</c>, and
	/// refuses a <c>long</c> as an <c>int</c> does. A params array takes one element as well as the array (CS1503 only
	/// where neither fits). A type the host could not say is left to the C# compiler.
	/// </remarks>
	bool CannotTake(string declared, bool admitsNull, bool isParams, string holds)
	{
		var to = admitsNull ? _language.OptionalElementOf(declared) ?? declared : declared;

		return to.Length > 0 &&
			CannotHold(to, holds) &&
			!(isParams && _language.ElementOf(to) is { } element && !CannotHold(element, holds));
	}

	/// <summary>The first alternative a rule's declaration writes without a capture of this name, or the rule.</summary>
	static Location WithoutCapture(Decl.Rule declaration, string name)
	{
		var alternatives = declaration.Body is Expr.Choice(var written) ? written : [declaration.Body];

		foreach (var alternative in alternatives)
			if (!Subexpressions(alternative).Any(one => one is Expr.Capture(var captured, _) && captured == name))
				return alternative.At;

		return declaration.At;
	}

	/// <summary>Where a rule's declaration first captures this name, or the rule.</summary>
	static Location CaptureAt(Decl.Rule declaration, string name)
	{
		return Subexpressions(declaration.Body)
			.Where(one => one is Expr.Capture(var captured, _) && captured == name)
			.OrderBy(static one => one.At.Position)
			.FirstOrDefault()?.At ?? declaration.At;
	}

	/// <summary>
	/// C# in a rule that names one of the rule's recognizer parameters, which stands for a piece of
	/// grammar and is no value C# could read: <c>Value(tag) = switch @(Kind(tag)) { … }</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A specialization calls the argument where the parameter is written as an operand, and puts
	/// nothing in C# for it, so the name went across as written and the C# compiler said it does not
	/// exist (CS0103), in a file the author did not write. What the author meant is a value: one is
	/// handed by a value parameter, written with its type, and is a literal or a value the caller was
	/// handed itself (§4.2) — a capture, which the parse produces, is none, and is passed by capturing
	/// the call and handing both to a <c>=&gt;</c>.
	/// </para>
	/// <para>
	/// Asked of the C# the rule's declaration writes, as written: what an argument brings in is the
	/// caller's, and may name a host member of the parameter's name (<c>Use('a' &amp; when @(x()))</c>).
	/// Said only where certain. A capture of the rule of the same name is the value C# reads; a name
	/// before a dot (<c>item.Length</c>) is asked of the host as any other is, where a namespace or a
	/// type of that name would answer. Said once for each parameter as it was written.
	/// </para>
	/// </remarks>
	void CheckRecognizersInHostCode()
	{
		if (!_language.ReadsFragments)
			return;

		var asked = new HashSet<Decl.Rule>(new DeclarationIdentity());

		foreach (var rule in _rules)
		{
			if (rule.Declaration is not { Params.Count: > 0 } declaration || !asked.Add(declaration))
				continue;

			var recognizers = declaration.Params
				.Where(parameter => parameter.Type is not { } type || !type.IsHost && !IsTypeKeyword(type.Name))
				.ToList();

			if (recognizers.Count == 0)
				continue;

			var captured = new HashSet<string>(
				Subexpressions(declaration.Body).OfType<Expr.Capture>().Select(static capture => capture.Name), StringComparer.Ordinal);

			var imports = Usings(_model.Root);

			foreach (var (named, at) in Named(declaration.Body, imports))
				foreach (var parameter in recognizers)
					if (named(parameter.Name) && !captured.Contains(parameter.Name) && Unbound(parameter.Name) &&
						_parametersInHostCode.Add(parameter))
						Report(
							RecognizerInHostCode,
							$"{HostLanguage} in '{declaration.Name}' names '{parameter.Name}', a parameter that stands for a piece of " +
							"grammar and holds no value. A value is handed by a parameter written with its type, " +
							$"'{parameter.Name}: @string', and is a literal or a value the caller was handed itself; " +
							"what the parse produces is captured where the rule is called and handed to a '=>' there " +
							"(docs/syntax.md §4.2).",
							at);
		}

		// Whether nothing in the host's C# answers to the name where the generated code stands: a member of
		// the host or of a class it derives from, a class around it or imported statically, a type or a
		// namespace. There the parameter's name is that member's, and the C# compiles (`static int x`,
		// a method handed on as `Check(x)`). Where no resolver can say — a grammar compiled with no host —
		// nothing is said: the name may be the host's, and a refusal there would refuse a grammar that
		// compiles; one that does not is told by the C# compiler on the grammar's line.
		bool Unbound(string name)
		{
			return _language.KnowsHostNames && !_language.HostAnswersTo(name, Usings(_model.Root));
		}

		// For each value the declaration writes, whether it certainly names a name, and where it stands.
		IEnumerable<(Func<string, bool> Names, Location At)> Named(Expr body, IReadOnlyList<string> imports)
		{
			foreach (var part in InValues(body))
				switch (part)
				{
					// A grammar name in a value is the rule's own name for something.
					case Expr.Reference(false, var name, _):
						yield return (one => one == name, part.At);
						break;

					// The C#'s names as the C# compiler binds them where the generated code stands, beside the
					// grammar's @using directives: one that binds to nothing there is the parameter's. Which
					// names a lambda, a local or a pattern declares, and over what, is the compiler's to say.
					case Expr.HostFragment(var text):
						var unbound = _language.NamesUnboundIn(text, imports);

						yield return (one => unbound?.Contains(one) == true, part.At);
						break;
				}
		}
	}

	/// <summary>
	/// Every part of every value a rule's body writes — a guard's, a construction's, a switch's selector,
	/// a mark's, a recovery's factory, a guard among a condition's tests, C# written as an operand.
	/// </summary>
	/// <remarks>What <see cref="CheckRecognizersInHostCode"/> asks about, and the generator asks the host about ahead of it.</remarks>
	internal static IEnumerable<Expr> InValues(Expr body)
	{
		foreach (var expression in Subexpressions(body))
		{
			IReadOnlyList<Expr> values = expression switch
			{
				Expr.Guard(var guarded)               => [guarded],
				Expr.Construct(_, var built)          => [built],
				Expr.Switch(var selector, _)          => [selector],
				Expr.Marked(_, var marked)            => [marked],
				Expr.Recovering(_, _, { } factory)    => [factory],
				Expr.Condition(var test)              => Parsing.Test.Guards(test),
				Expr.HostFragment                     => [expression],
				_                                     => [],
			};

			foreach (var value in values)
				foreach (var part in Subexpressions(value))
					yield return part;
		}
	}

	/// <summary>An expression and every expression inside it.</summary>
	static IEnumerable<Expr> Subexpressions(Expr root)
	{
		var pending = new Stack<Expr>();

		pending.Push(root);

		while (pending.Count > 0)
		{
			var current = pending.Pop();

			yield return current;

			foreach (var child in Dump.Children(current))
				pending.Push(child);
		}
	}

	/// <summary>Declarations by identity: a record compares its whole body, and clones share the one instance.</summary>
	sealed class DeclarationIdentity : IEqualityComparer<Decl.Rule>
	{
		public bool Equals(Decl.Rule? x, Decl.Rule? y)
		{
			return ReferenceEquals(x, y);
		}

		public int GetHashCode(Decl.Rule rule)
		{
			return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(rule);
		}
	}

	/// <summary>The parameters <see cref="CheckRecognizersInHostCode"/> has told of.</summary>
	readonly HashSet<Param> _parametersInHostCode = [];

	/// <summary>
	/// §4.2's <c>: item</c>: a specialization's result type is its argument's.
	/// </summary>
	/// <remarks>
	/// <para>
	/// To a fixpoint, because an argument may itself be a specialization of the same kind:
	/// <c>List(Pair(Number))</c> is a sequence of what <c>Pair(Number)</c> produces, which
	/// is what <c>Number</c> produces. Each round settles at least one, so the number of
	/// rounds is bounded by the number of specializations.
	/// </para>
	/// <para>
	/// A rule with no type of its own yields the text it matched, and <c>string</c> is what
	/// an extent is — so an argument that builds nothing gives <c>: item</c> the answer
	/// <c>string</c> rather than no answer at all.
	/// </para>
	/// </remarks>
	void ResolveProduced()
	{
		for (var settled = true; settled;)
		{
			settled = false;

			foreach (var pair in _produces)
			{
				if (_types.ContainsKey(pair.Key))
					continue;

				// Only once the argument has settled, or a rule that produces a value would
				// be read as producing its extent.
				if (!_types.TryGetValue(pair.Value.Produces, out var type))
				{
					if (_produces.ContainsKey(pair.Value.Produces))
						continue;

					type = GeneratedTypeOf(pair.Value.Produces) ?? _language.Spelling(KnownType.Text);
				}

				_types[pair.Key] = pair.Value.IsSequence ? _language.SequenceOf(type) : type;
				settled          = true;
			}
		}
	}

	/// <summary>
	/// Whether a rule's own text reads a capture by name where it is read as it goes: a guard, a mark, a switch's
	/// selector or a condition.
	/// </summary>
	/// <remarks>A name read there is read, whatever the rule's value is, and is not dropped.</remarks>
	static bool ReadsValues(Node body)
	{
		return NodeWalk.Descendants(body).Any(static node =>
			node is Node.Guard or Node.Marked or Node.Condition || node is Node.Choice { Selection: not null });
	}

	/// <summary>
	/// The node with the captures the author wrote of it taken off, each a capture of what it holds and no more.
	/// </summary>
	/// <remarks>
	/// For a rule whose value is implicit, where nothing the rule writes reads a name (§4.1): the rule is the one it
	/// would have been without them. A construction is left as it is; a name in <see cref="_namesRead"/> stays.
	/// </remarks>
	Node Unnamed(Node node)
	{
		if (DeepStack.Low)
			return DeepStack.Run(() => Unnamed(node));

		switch (node)
		{
			case Node.Capture(var name, var body) when _namesRead?.Contains(name) == true:
			{
				var inner = Unnamed(body);

				return ReferenceEquals(inner, body) ? node : new Node.Capture(name, inner);
			}

			case Node.Capture(_, var body):
				return Unnamed(body);

			case Node.Sequence(var parts):
				return new Node.Sequence([.. parts.Select(Unnamed)]);

			case Node.Choice(var alternatives):
				return ((Node.Choice)node).Rebuild([.. alternatives.Select(Unnamed)]);

			case Node.Repeat(var body, var min, var max):
			{
				var inner = Unnamed(body);

				return ReferenceEquals(inner, body) ? node : Repeated(node, new Node.Repeat(inner, min, max));
			}

			case Node.Counted(var body, var min, var max):
			{
				var inner = Unnamed(body);

				return ReferenceEquals(inner, body) ? node : Placed(node, new Node.Counted(inner, min, max));
			}

			case Node.Atomic(var body):
			{
				var inner = Unnamed(body);

				return ReferenceEquals(inner, body) ? node : new Node.Atomic(inner);
			}

			case Node.Marked(var body, var text):
			{
				var inner = Unnamed(body);

				return ReferenceEquals(inner, body) ? node : new Node.Marked(inner, text);
			}

			case Node.Block block:
			{
				var opener = Unnamed(block.Opener);
				var body   = Unnamed(block.Body);

				return ReferenceEquals(opener, block.Opener) && ReferenceEquals(body, block.Body)
					? node
					: block with { Opener = opener, Body = body };
			}

			// A name inside a lookahead is not dropped: it is refused in every rule, as what a lookahead records never
			// reaches the rule (GRAM4006).
			case Node.Lookahead:
				return node;

			case Node.Bind bind:
			{
				var inner = Unnamed(bind.Body);

				return ReferenceEquals(inner, bind.Body) ? node : bind with { Body = inner };
			}

			default:
				return node;
		}
	}

	/// <summary>The names <see cref="Unnamed"/> keeps, while it is asked to keep the ones a rule reads; null keeps none.</summary>
	HashSet<string>? _namesRead;

	/// <summary>
	/// The names a rule's own text uses for a capture, a binding or a parameter: the ones a capture this compiler
	/// makes in the rule's place must not take.
	/// </summary>
	HashSet<string> ReservedNames(RuleSymbol rule)
	{
		var names = new HashSet<string>(StringComparer.Ordinal);

		if (rule.Declaration is { } declaration)
			foreach (var parameter in declaration.Params)
				names.Add(parameter.Name);

		if (_bodies.TryGetValue(rule, out var body))
			foreach (var node in NodeWalk.Descendants(body))
				switch (node)
				{
					case Node.Capture capture:
						names.Add(capture.Name);

						break;

					case Node.Bind bind:
						names.Add(bind.Binding.Name);

						break;
				}

		return names;
	}

	/// <summary>
	/// <paramref name="stem"/> if no name of the rule's own is that, and otherwise the stem and underscores until none is.
	/// Taken, so the next is not it either.
	/// </summary>
	static string Unreserved(string stem, HashSet<string> reserved)
	{
		var name = stem;

		while (!reserved.Add(name))
			name += "_";

		return name;
	}

	/// <summary>The rules told why nothing says their value, which <see cref="CheckConstruction"/> need not tell again.</summary>
	readonly HashSet<RuleSymbol> _unsaid = [];

	/// <summary>
	/// The string rules that are their own text but are typed all the same, because a guard reads a name of theirs: a capture of one
	/// is text, as of any rule that is its own text, and not the value of a rule that builds.
	/// </summary>
	readonly HashSet<RuleSymbol> _ownText = [];

	/// <summary>
	/// Whether a declared type is one of C#'s keyword types, by its keyword or by its name in
	/// <c>System</c>, nullable or not: what a resolver that cannot see the host still knows about.
	/// </summary>
	bool BuiltIn(string type)
	{
		return _language.ClassifyLoosely(_language.OptionalElementOf(type) ?? type) is >= KnownType.Text and <= KnownType.NUInt;
	}

	/// <summary>
	/// §7.3's second way: the properties these names can write, or null where the type
	/// cannot be built that way.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Every <c>required</c> property has to be covered — a type saying <c>required</c> is
	/// saying it will not compile otherwise — and at least one property has to be written,
	/// or this is not building a value so much as making an empty one.
	/// </para>
	/// <para>
	/// A constructor of no parameters is not asked for here. Whether one exists is C#'s
	/// question about the initializer this emits, and it will be asked on the grammar's
	/// own line (§7.6).
	/// </para>
	/// </remarks>
	IReadOnlyList<PropertyBinding>? Settable(string type, IReadOnlyList<string> names, out IReadOnlyList<string> spans)
	{
		spans = [];

		if (!TrySettable(type, out var properties))
			return null;

		var written = new List<PropertyBinding>();
		var held    = new List<string>();

		foreach (var property in properties)
		{
			var found = names.LastOrDefault(name => string.Equals(name, property.Name, StringComparison.OrdinalIgnoreCase));

			if (found is null)
			{
				if (property.IsRequired)
					return null;

				continue;
			}

			written.Add(new PropertyBinding(property.Name, found));

			if (_language.TakesCharacterView(property.Type))
				held.Add(found);
		}

		spans = held;

		return written.Count > 0 ? written : null;
	}

	/// <summary>
	/// The names that fill this constructor, in its own order, or null where one of its
	/// parameters has nothing to fill it.
	/// </summary>
	static IReadOnlyList<string>? Covered(IReadOnlyList<MethodParameter> constructor, IReadOnlyList<string> names)
	{
		if (constructor.Count == 0)
			return null;

		var order = new List<string>(constructor.Count);

		foreach (var parameter in constructor)
		{
			var found = names.LastOrDefault(name => string.Equals(name, parameter.Name, StringComparison.OrdinalIgnoreCase));

			if (found is null)
				return null;

			order.Add(found);
		}

		return order;
	}

	/// <summary>
	/// §4.1's array: the values of the calls of its element type, in order, each made a capture of the alternative that
	/// reads it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Rewritten into what already works rather than given machinery of its own: each call that gives an element becomes an
	/// ordinary capture, and the alternative gets a <see cref="Construction.Sequence"/> of them — so the captures are numbered,
	/// given up and rebuilt by exactly the code that does it for a capture the author wrote, and the only new thing is what
	/// the factory's body says. Names change nothing: a call the author named is collected under his name, and what he named
	/// that gives no element is not collected.
	/// </para>
	/// <para>
	/// Groups are gone into and rule boundaries are not, except an untyped rule, which is read as if written in place, under
	/// a rule of the array's type made for it. A call of a rule of the array's own type gives its elements in place, which is
	/// how a left-recursive array is its seed and its steps.
	/// </para>
	/// </remarks>
	void CollectSequences()
	{
		for (var index = 0; index < _rules.Count; index++)
		{
			var rule = _rules[index];

			if (!_ruleValues.TryGetValue(rule, out var value) || value.Source != ValueSource.Collected)
				continue;

			var element   = _language.ElementOf(value.Type)!;
			var rewritten = new List<Node>();
			var joined    = new List<List<string>>();
			var reserved  = ReservedNames(rule);
			var taken     = 0;

			foreach (var alternative in ValueAlternatives(_bodies[rule]))
			{
				var gathered      = new List<string>();
				var spreads       = 0;
				var absentSpreads = false;
				var body          = Gather(alternative, null);

				// One call of the array's own type, read once, is the whole value: handed back as it is. Not an array of values
				// that may be absent, whose nulls are left out.
				rewritten.Add(new Node.Construct(body, gathered.Count == 1 && spreads == 1 && !absentSpreads && Walk(body, part =>
					part is Node.Capture(var name, Node.Call) && name == gathered[0] ? new WalkStep(part, true) : null, out _) == (1, 1)
					? new Construction.Operand(gathered[0])
					: new Construction.Sequence(gathered)));

				Node Gather(Node node, List<string>? group)
				{
					Walk(node, part => Step(part, group), out var result);

					return result;
				}

				WalkStep? Step(Node part, List<string>? group)
				{
					switch (part)
					{
						case Node.Lookahead or Node.Guard or Node.Condition or Node.Construct:
							return new WalkStep(part, false);

						case Node.Capture(var name, Node.Call call) when Collects(call, element, value.Type, []):
							Take(name, group);

							if (SkipsAbsent(call.Rule, element) || SpreadsAbsent(call.Rule, value.Type))
								MarkAbsentElement(rule, call.Rule, element);

							if (Spreads(call.Rule, value.Type))
								spreads++;

							absentSpreads |= SpreadsAbsent(call.Rule, value.Type);

							return new WalkStep(part, false);

						case Node.Call call when Collects(call, element, value.Type, []):
						{
							var name = Unreserved("item" + taken++, reserved);

							Take(name, group);

							if (SkipsAbsent(call.Rule, element) || SpreadsAbsent(call.Rule, value.Type))
								MarkAbsentElement(rule, call.Rule, element);

							if (Spreads(call.Rule, value.Type))
								spreads++;

							absentSpreads |= SpreadsAbsent(call.Rule, value.Type);

							return new WalkStep(new Node.Capture(name,
								Spreads(call.Rule, value.Type) ? call
								: !Fits(call, element) ? new Node.Call(ItemsRule(call.Rule, value.Type), call.Arguments)
								: _extents.ContainsKey(call.Rule) || _ownText.Contains(call.Rule) ? new Node.Call(TextRule(call.Rule, rule), call.Arguments)
								: call), false);
						}

						// A repetition whose turn collects more than once and gives some of it in place, a call of the array's
						// type or an untyped rule read through: each turn is an array of its own, collected by a rule made
						// for it, and the turns' arrays are given in place in order.
						case Node.Repeat(var body, var min, var max)
							when max is not (0 or 1) && body is not Node.Call && CallsIn(body).Count(call => Collects(call, element, value.Type, [])) > 1 &&
								CallsIn(body).Any(call => !Fits(call, element) && Collects(call, element, value.Type, [])):
						{
							var name = Unreserved("item" + taken++, reserved);
							var turn = Synthetic(rule, rule.Name + "_Turn", body, value.Type, ValueSource.Collected);

							Take(name, group);

							return new WalkStep(Repeated(part, new Node.Repeat(new Node.Capture(name, new Node.Call(turn, [])), min, max)), false);
						}

						// A repetition that collects through more than one capture: each collects an array of its own, and
						// the order between them is kept by listing them together, for one member to gather all their slots
						// in the order they were read.
						case Node.Repeat(var body, var min, var max) when group is null && max != 1 && Sites(body, element) > 1:
						{
							var listed = new List<string>();

							joined.Add(listed);

							return new WalkStep(Repeated(part, new Node.Repeat(Gather(body, listed), min, max)), false);
						}

						case Node.Counted(var body, var min, var max) when group is null && max is not CountBound.Items(1) && Sites(body, element) > 1:
						{
							var listed = new List<string>();

							joined.Add(listed);

							return new WalkStep(Placed(part, new Node.Counted(Gather(body, listed), min, max)), false);
						}

						default:
							return null;
					}
				}

				void Take(string name, List<string>? group)
				{
					gathered.Add(name);
					group?.Add(name);
					_listed.Add((rule, name));
				}
			}

			if (joined.Count > 0)
				_joined[rule] = (element, joined);

			_bodies[rule] = Rebuilt(_bodies[rule], rewritten);
		}
	}

	/// <summary>
	/// The captures an array collects, by rule: one of text is the value of each turn it is read in, and is never made the
	/// text of the whole run (<see cref="HoistTextCaptures"/>).
	/// </summary>
	readonly HashSet<(RuleSymbol Rule, string Name)> _listed = [];

	/// <summary>
	/// The rule that hands on the text a string matched as a value, for an array that collects it: a capture of text in a
	/// repetition is the text of the run, and an element is the text of one turn.
	/// </summary>
	RuleSymbol TextRule(RuleSymbol text, RuleSymbol owner)
	{
		if (!_textValues.TryGetValue(text, out var made))
			_textValues[text] = made = Synthetic(
				text.Declaration is null ? owner : text, text.Name + "_Value",
				new Node.Construct(new Node.Call(text, []), new Construction.Expression("parserText.ToString()")),
				_language.Spelling(KnownType.Text), ValueSource.Explicit);

		return made;
	}

	/// <summary>The rules made by <see cref="TextRule"/>, by the string they hand on.</summary>
	readonly Dictionary<RuleSymbol, RuleSymbol> _textValues = [];

	/// <summary>The array rules made to read through an untyped rule, by the rule they read and the array's type.</summary>
	readonly Dictionary<(RuleSymbol, string), RuleSymbol> _itemsThrough = [];

	/// <summary>The rule of the array's type that reads an untyped rule in place, made once per rule and type.</summary>
	RuleSymbol ItemsRule(RuleSymbol read, string type)
	{
		if (!_itemsThrough.TryGetValue((read, type), out var made))
			_itemsThrough[(read, type)] = made = Synthetic(read, read.Name + "_Items", _bodies[read], type, ValueSource.Collected);

		return made;
	}

	/// <summary>
	/// The host asked about a type by the name the grammar wrote, then under each
	/// <c>@using</c> it declared.
	/// </summary>
	/// <remarks>
	/// The same search the binder does for a type's existence, and for the same reason: a
	/// grammar writes <c>: @Trade</c> beside an <c>@using</c> and expects to be understood,
	/// exactly as C# would. Asked only about the written name, §7.3 worked for a type in
	/// the global namespace and quietly did not for one in anybody's — which is every real
	/// project, and is how this was found.
	/// </remarks>
	bool TryConstructors(string type, out IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
	{
		// A type the grammar generates has one constructor, of the captures of the rule it is made
		// for, in the order the rule writes them; the host knows nothing of it yet.
		if (_namedTypes.TryGetValue(type, out var named) && _bodies.TryGetValue(named, out var body))
		{
			// A member that may be absent is declared as one that can be nothing, which is also what an
			// alternative that does not make it is handed: default(int?), not default(int).
			constructors = _results.TryGetValue(named, out var made)
				? [[.. made.Select(member => member.IsOptional && !member.IsSequence
					? new MethodParameter(member.Name, _language.OptionalElementOf(TypeOf(member)) is null ? TypeOf(member) + "?" : TypeOf(member), false, true)
					: new MethodParameter(
						member.Name, TypeOf(member), false, AbsentOf(TypeOf(member)) is not null,
						ElementsAdmitNull: _language.ElementOf(TypeOf(member)) is { } element && AbsentOf(element) is not null))]]
				: [[.. CaptureLayout.Of(body, BuildsValue, null).Slots.GroupBy(static slot => slot.Name, StringComparer.Ordinal)
					.Select(slots => new MethodParameter(slots.Key, "", false, !slots.Any(static slot => slot.IsSequence) && !Writes(body, slots.Key)))]];

			return true;
		}

		if (_language.TryWaysToBuild(type, out constructors))
			return true;

		foreach (var import in Imports(_model.Root))
			if (_language.TryWaysToBuild(import + "." + type, out constructors))
				return true;

		return false;
	}

	/// <summary>The rules no constructor was chosen for because two of the largest tie (<see cref="Fill"/>).</summary>
	readonly HashSet<RuleSymbol> _tiedConstructors = [];

	bool TrySettable(string type, out IReadOnlyList<ObjectMember> properties)
	{
		if (_language.TrySettableMembers(type, out properties))
			return true;

		foreach (var import in Imports(_model.Root))
			if (_language.TrySettableMembers(import + "." + type, out properties))
				return true;

		return false;
	}

	/// <summary>
	/// Whether two slots of one name hold the same thing.
	/// </summary>
	/// <remarks>
	/// The same rule holds the same thing trivially. Two rules do when both declared a
	/// type and the types are the same name — which is what makes a value of several
	/// shapes writable: every alternative of it produces the declared base, and the member
	/// that collects them has that one type. Declared, not assignable: a member has one
	/// type and it has to be a type both alternatives certainly produce, so widening one
	/// to the other's would be choosing for the author.
	/// <para>
	/// A type is the one the generated code gives the value, declared or generated: a rule typed by
	/// another, <c>Other : Pair</c>, builds the type generated for <c>Pair</c>, so <c>p: Pair</c> and
	/// <c>p: Other</c> hold one thing. Compared by declared types alone, the rule that declares none
	/// had no type to compare, and the two captures were refused as different (GRAM4007).
	/// </para>
	/// </remarks>
	bool SameValue(CaptureSlot left, CaptureSlot right)
	{
		if (Equals(left.Rule, right.Rule))
			return true;

		return left.Rule is { } first &&
			right.Rule is { } second &&
			ValueTypeOf(first) is { } one &&
			ValueTypeOf(second) is { } other &&
			string.Equals(one, other, StringComparison.Ordinal);
	}

	/// <summary>
	/// A repetition that replaces another, carrying over what was recorded against it.
	/// </summary>
	/// <remarks>
	/// The node is new and <c>recover</c> was recorded against the old one. Everything
	/// downstream looks recovery up by node identity, so a repetition rewritten here would
	/// quietly stop recovering — which happened once, and is what
	/// <see cref="RecognitionGraph.Orphans"/> now catches. Where it was written goes the same
	/// way, for a diagnostic about the repetition.
	/// </remarks>
	Node.Repeat Repeated(Node old, Node.Repeat rewritten)
	{
		if (_recoveries.TryGetValue(old, out var recovery))
		{
			_recoveries.Remove(old);
			_recoveries[rewritten] = recovery;
		}

		Placed(old, rewritten);

		return rewritten;
	}

	/// <summary>
	/// Whether this call's value is an element of a sequence of <paramref name="element"/>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A call of a rule whose type fits the element, a string that is its own text among them. A type the grammar generates
	/// is known to no host: a value of one fits a sequence of that type and of no other, and nothing but one fits a sequence
	/// of it.
	/// </para>
	/// <para>
	/// A value that may be absent (<c>: @T?</c>) is asked as the value it is where it is not: in an array of <c>T?</c> it is
	/// an element, null or not, and in an array of <c>T</c> it is one where it is not null (<see cref="SkipsAbsent"/>).
	/// </para>
	/// </remarks>
	bool Fits(Node part, string element)
	{
		if (part is not Node.Call(var called, _))
			return false;

		if (_namedTypes.ContainsKey(element))
			return ValueTypeOf(called) == element;

		if (!_types.TryGetValue(called, out var type) && !_extents.TryGetValue(called, out type))
			return false;

		type    = AbsentOf(type)    ?? type;
		element = AbsentOf(element) ?? element;

		return _language.Fits(type, element) || string.Equals(Bound(type), Bound(element), StringComparison.Ordinal);
	}

	/// <summary>
	/// Whether a call whose value may be absent (<c>: @T?</c>) joins an array whose elements may not be: it contributes its
	/// value where that is not null, and nothing where it is (§4.1 case 2).
	/// </summary>
	bool SkipsAbsent(RuleSymbol called, string element)
	{
		return _types.TryGetValue(called, out var type) && AbsentOf(type) is not null && AbsentOf(element) is null;
	}

	/// <summary>
	/// The type a declaration wrote to be absent holds where it is not, <c>T</c> of <c>@T?</c>; null for any other type,
	/// one the grammar did not write so among them (an external recognizer's value, as the host spelled it), which is asked
	/// about as it stands.
	/// </summary>
	string? AbsentOf(string type)
	{
		return _absent.Contains(type) ? _language.OptionalElementOf(type) : null;
	}

	/// <summary>
	/// The type a value is kept as: a class that may be absent is the class, whose values a store keeps beside the ones that
	/// cannot be null. A struct that may be absent is another type, <c>Nullable&lt;T&gt;</c>, and stays one.
	/// </summary>
	string Stored(string type)
	{
		return AbsentOf(type) is { } present && _language.IsReferenceType(present) ? present : type;
	}

	/// <summary>The classes that may be absent a sequence gathers beside the class itself (<see cref="RecognitionGraph.AbsentKeptWithClass"/>).</summary>
	readonly HashSet<string> _absentKeptWithClass = new(StringComparer.Ordinal);

	/// <summary>The types the declarations wrote to be absent, <c>@T?</c>, as spelled (<see cref="AbsentOf"/>).</summary>
	readonly HashSet<string> _absent = new(StringComparer.Ordinal);

	/// <summary>
	/// Whether each place a call whose value may be absent joins an array whose elements may not be is marked (GRAM4067,
	/// Information): adding <c>?</c> to a rule's type shortens the arrays that collect it, and the mark says where. The one
	/// switch for it.
	/// </summary>
	static readonly bool MarksAbsentElements = true;

	/// <summary>
	/// Marks where <paramref name="rule"/>'s declaration calls <paramref name="called"/>, whose null values its array skips
	/// (<see cref="MarksAbsentElements"/>); at the rule where the call was not written in it.
	/// </summary>
	void MarkAbsentElement(RuleSymbol rule, RuleSymbol called, string element)
	{
		if (!MarksAbsentElements || rule.Declaration is not { } declaration)
			return;

		var message =
			$"'{called.Name}' is '{_types[called]}' and joins an array of '{element}' here: where it is null it contributes " +
			"nothing, and the array is shorter by it (§4.1 case 2). Declare the array's element with '?' to keep it.";

		var written = Subexpressions(declaration.Body)
			.Where(one => one is Expr.Reference(false, var name, _) && (name == called.Name || name.EndsWith("." + called.Name, StringComparison.Ordinal)))
			.ToList();

		foreach (var place in written.Count > 0 ? written.Select(static one => one.At) : [declaration.At])
		{
			var diagnostic = new GramDiagnostic(AbsentElement, message, place.Position, place.Length, GramSeverity.Info);

			if (!_diagnostics.Contains(diagnostic))
				_diagnostics.Add(diagnostic);
		}
	}

	/// <summary>The C# types the declarations write, by spelling (<see cref="Bound"/>).</summary>
	Dictionary<string, string>? _written;

	/// <summary>
	/// A C# type's name as the generated file binds it: as written where that names a type, else under
	/// the first <c>@using</c> it is declared in.
	/// </summary>
	/// <remarks>
	/// Two spellings of one type, <c>Ns2.Item</c> and <c>Item</c> beside <c>@using Ns2</c>, are one type:
	/// asked by spelling alone, a rule typed by the one did not fit a sequence of the other (GRAM4008).
	/// Whether each spelling exists is asked of every type a declaration writes, bare and under each
	/// import, before the grammar is read; so only such a name is asked about, one a declaration wrote
	/// as it stands (not an array, not a generic), and any other is its own spelling.
	/// </remarks>
	string Bound(string type)
	{
		_written ??= WrittenTypes(_model.Root);

		if (!_language.HasHost || !_written.TryGetValue(type, out var definition) || definition != type ||
			_language.TypeExists(type))
			return type;

		foreach (var import in Imports(_model.Root))
			if (_language.TypeExists(import + "." + type))
				return import + "." + type;

		return type;
	}


	/// <summary>
	/// The strings that are their own text, by their type: the slice they matched is their value, so they are kept out of
	/// <c>_types</c>, which is what a caller is handed a built value of.
	/// </summary>
	readonly Dictionary<RuleSymbol, string> _extents = [];

	/// <summary>Whether a type is one a grammar may write by keyword alone, without <c>@</c> (§2).</summary>
	bool IsTypeKeyword(string name)
	{
		return _language.IsGrammarKeyword(name);
	}

	/// <summary>Whether a spelling is the language's keyword for <paramref name="kind"/>.</summary>
	bool IsKeyword(string spelling, KnownType kind)
	{
		return _language.Classify(spelling, out var form) == kind && form == TypeSpellingForm.Syntax;
	}

	void ComputeResults()
	{
		foreach (var rule in _rules)
		{
			var body    = _bodies[rule];
			var layout  = CaptureLayout.Of(body, BuildsValue, _folds.TryGetValue(rule, out var fold) ? fold.Loop : null);
			var members = new List<ResultMember>();
			var slots   = new Dictionary<string, List<CaptureSlot>>(StringComparer.Ordinal);

			foreach (var slot in layout.Slots)
			{
				if (slots.TryGetValue(slot.Name, out var sharing))
				{
					// The same name in two alternatives is one member — but only if the two
					// agree on what it holds, since a member has one type. Two different
					// rules agree when they declared the same type: `value: Object | value:
					// Array` with both `: @JsonValue` is one member of that type, and is how
					// a value that is one of several things gets written at all.
					//
					// What they must agree on is what the author sees, not how it is kept:
					// a slot under a fold's loop collects because a step is applied once per
					// iteration, and the step's `=>` is handed one of what it collected —
					// which is what lets a name written in a tail stand in the bases too,
					// where the same rule unfolded into several alternatives (§4.3).
					if (!SameValue(sharing[0], slot) || sharing[0].Collects != slot.Collects)
						Report(
							CaptureTypeMismatch,
							$"'{slot.Name}' is captured twice in '{rule.Name}' with different types: " +
								$"{Held(sharing[0])} and {Held(slot)}.",
							rule.Declaration!.At);

					sharing.Add(slot);

					continue;
				}

				slots[slot.Name] = [slot];

				members.Add(new ResultMember(
					slot.Name,
					slot.Rule,
					slot.IsSequence,

					// A sequence is never absent: no iterations is an empty one, the same way
					// a run of no text is "".
					IsOptional: !slot.IsSequence && !Writes(body, slot.Name),
					[])
				{
					Seam   = _seamCaptures.Contains((rule, slot.Name)),
					Trails = _trailCaptures.Contains((rule, slot.Name)),
				});
			}

			for (var i = 0; i < members.Count; i++)
				members[i] = members[i] with
				{
					Slots = slots[members[i].Name].Select(slot => slot.Index).ToList(),
				};

			_results[rule] = _joined.TryGetValue(rule, out var joined) ? MergedMembers(members, joined.Element, joined.Groups) : members;

			if (_gatheredJoins.TryGetValue(rule, out var gathered))
				_results[rule] = GatheredMembers([.. _results[rule]], gathered);
		}
	}

	/// <summary>
	/// The pieces of each repetition a string joins where it stands (<see cref="Joined(RuleSymbol, Node, HashSet{string})"/>),
	/// made one member that gathers their slots in the order they were read.
	/// </summary>
	/// <remarks>
	/// The member is named by the first piece the compiler made; the others it made are gone into it. A name the author
	/// wrote that is one of the pieces stays a member of its own as well, holding what it held, for a guard to read: the
	/// gathering member reads its slots too.
	/// </remarks>
	static List<ResultMember> GatheredMembers(List<ResultMember> members, IReadOnlyList<(string Name, List<string> Captures, List<string> Made)> groups)
	{
		foreach (var (name, captures, made) in groups)
		{
			var found = members.Where(member => captures.Contains(member.Name)).ToList();
			var head  = found.Find(member => member.Name == name);

			if (head is null)
				continue;

			members[members.IndexOf(head)] = head with
			{
				IsSequence = true,
				IsOptional = false,
				Slots      = [.. found.SelectMany(static member => member.Slots).Distinct().OrderBy(static slot => slot)],
				Joins      = [.. found.Where(member => member != head).Select(static member => member.Name)],
			};

			members.RemoveAll(member => member.Name != name && made.Contains(member.Name));
		}

		return members;
	}

	/// <summary>
	/// The captures of each repetition that collects through more than one (gathered by <see cref="CollectSequences"/>),
	/// made one member that gathers their slots in the order they were read.
	/// </summary>
	/// <remarks>
	/// The captures stay in the grammar as they are, so nothing about what is read changes;
	/// what changes is only that their values arrive as one sequence. Where the operands build
	/// values of different types the member holds the sequence's element, which each of them is.
	/// </remarks>
	List<ResultMember> MergedMembers(List<ResultMember> members, string element, IReadOnlyList<List<string>> groups)
	{
		foreach (var group in groups)
		{
			var found = members.Where(member => group.Contains(member.Name) && member is { IsSequence: true, Rule: not null }).ToList();

			if (found.Count < 2)
				continue;

			var types = found.Select(member => Stored(_types[member.Rule!])).Distinct(StringComparer.Ordinal).Count();

			// A class gathered beside the same class that may be absent: one type, whose values are kept in one table.
			if (types == 1 && found.Select(member => _types[member.Rule!]).Distinct(StringComparer.Ordinal).Count() > 1)
				_absentKeptWithClass.UnionWith(found.Select(member => _types[member.Rule!]).Where(type => AbsentOf(type) is not null));

			// Where one of them may be absent and the array's elements may not, the member holds values that may be, and the
			// array takes those that are not null.
			var absent = found.Any(member => SkipsAbsent(member.Rule!, element));

			if (absent)
				_absent.Add(_language.OptionalOf(element));

			// Of one type, the member holds what its first operand that may be absent holds, so that the array leaves its
			// nulls out; a class and the same class that may be absent are one type to keep (Stored).
			var holds = found.Find(member => AbsentOf(_types[member.Rule!]) is not null) ?? found[0];

			var joined = found[0] with
			{
				Rule    = types == 1 ? holds.Rule : found[0].Rule,
				Slots   = [.. found.SelectMany(static member => member.Slots).OrderBy(static slot => slot)],
				Joins   = [.. found.Skip(1).Select(static member => member.Name)],
				Element = types == 1 ? null : absent ? _language.OptionalOf(element) : element,
			};

			members[members.IndexOf(found[0])] = joined;
			members.RemoveAll(member => found.Skip(1).Contains(member));
		}

		return members;
	}

	/// <summary>The captures <see cref="CollectSequences"/> listed together, per rule, with the sequence's element.</summary>
	readonly Dictionary<RuleSymbol, (string Element, List<List<string>> Groups)> _joined = [];

	/// <summary>How many operands of this node would be collected into the sequence.</summary>
	/// <remarks>An inner repetition of one counts once: it collects in order by itself.</remarks>
	int Sites(Node node, string element)
	{
		if (Fits(node, element))
			return 1;

		return node switch
		{
			Node.Sequence(var parts)       => parts.Sum(part => Sites(part, element)),
			Node.Choice(var alternatives)  => alternatives.Sum(alternative => Sites(alternative, element)),
			Node.Repeat(var body, _, _)    => Sites(body, element),
			Node.Atomic(var body)          => Sites(body, element),
			Node.Marked(var body, _)       => Sites(body, element),
			Node.Bind(_, var body, _)      => Sites(body, element),
			Node.Counted(var body, _, _)   => Sites(body, element),
			Node.Block block               => Sites(block.Opener, element) + Sites(block.Body, element),
			Node.Capture(_, var body)      => Fits(body, element) ? 0 : Sites(body, element),
			_                              => 0,
		};
	}

	/// <remarks>
	/// What the author sees, as the comparison it explains does: a slot under a fold's loop is
	/// kept as a sequence and is one value to its step.
	/// </remarks>
	static string Held(CaptureSlot slot)
	{
		return slot.Rule is null
			? "text"
			: slot.Collects
				? $"a sequence of '{slot.Rule.Name}'"
				: $"the value of '{slot.Rule.Name}'";
	}

	/// <summary>Whether a rule has a value of its own — which is to say, any capture.</summary>
	/// <summary>
	/// Whether a rule has a value of its own, rather than the text it matched.
	/// </summary>
	/// <remarks>
	/// Captures give a rule a generated type; a declared type with a <c>=&gt;</c> gives it
	/// the author's own. The second was missing, so <c>Header : @Item = 'H' &amp; eol =&gt;
	/// @(new Head())</c> — a rule that plainly has a value and no captures — was treated as
	/// text, and a capture of it held the characters instead of the <c>Item</c>.
	/// </remarks>
	bool BuildsValue(RuleSymbol rule)
	{
		return !_ownText.Contains(rule) && (_types.ContainsKey(rule) || (_bodies.TryGetValue(rule, out var body) && HasCapture(body)));
	}

	/// <summary>Whether a node makes a capture of this name on some path, by what <see cref="HasCapture"/> counts.</summary>
	static bool Captures(Node node, string name)
	{
		return node switch
		{
			Node.Capture(var captured, var body) => captured == name || Captures(body, name),
			Node.Sequence(var nodes) => nodes.Any(one => Captures(one, name)),
			Node.Choice(var nodes) => nodes.Any(one => Captures(one, name)),
			Node.Repeat(var body, _, _) => Captures(body, name),
			Node.Atomic(var body) => Captures(body, name),
			Node.Marked(var body, _) => Captures(body, name),
			Node.Construct(var built, _) => Captures(built, name),
			Node.Bind(_, var body, _) => Captures(body, name),
			Node.Counted(var body, _, _) => Captures(body, name),
			Node.Block block => Captures(block.Opener, name) || Captures(block.Body, name),
			_ => false,
		};
	}

	static bool HasCapture(Node node)
	{
		return node switch
		{
			Node.Capture => true,
			Node.Sequence(var nodes) => nodes.Any(HasCapture),
			Node.Choice(var nodes) => nodes.Any(HasCapture),
			Node.Repeat(var body, _, _) => HasCapture(body),
			Node.Atomic(var body) => HasCapture(body),
			Node.Marked(var body, _) => HasCapture(body),
			Node.Construct(var built, _) => HasCapture(built),

			// Not a capture itself — a binding makes no member — but what it holds may be.
			Node.Bind(_, var body, _) => HasCapture(body),
			Node.Counted(var body, _, _) => HasCapture(body),

			// What its opener and its body capture; a role pattern captures nothing.
			Node.Block block => HasCapture(block.Opener) || HasCapture(block.Body),

			// Not across a call — that is another rule's result — and not into a lookahead,
			// which consumes nothing and is compiled with its captures stripped.
			_ => false,
		};
	}
}
