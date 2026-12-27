using System;
using System.Collections.Generic;

using DotGram.Grammar;
using DotGram.Sql.Ast;

namespace DotGram.Sql.Standard;

// Inside the namespace, where they are asked before DotGram.Sql's own Expression, Query and Statement — the
// tree T-SQL builds, which a using directive above the namespace would lose to.
using Expression = DotGram.Sql.Ast.Expression;
using Query = DotGram.Sql.Ast.Query;
using Statement = DotGram.Sql.Ast.Statement;

/// <summary>
/// How <c>SqlStandard.gram</c> makes the SQL:2023 tree out of what it read: the words and lists a
/// rule captured, turned into nodes (docs/internal/design/sql-ast.md).
/// </summary>
static class Nodes
{
	// ── Names ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// A Unicode delimited identifier, <c>U&amp;"a"</c> or <c>U&amp;"a!0041" UESCAPE '!'</c>: the name as written
	/// up to its closing quote, and the escape character where one was named.
	/// </summary>
	public static Identifier UnicodeIdentifier(string text)
	{
		var close = text.LastIndexOf('"');
		var name  = text.Substring(0, close + 1);
		var rest  = text.Substring(close + 1);
		var quote = rest.IndexOf('\'');

		return new Identifier(name, IdentifierStyle.UnicodeDelimited, quote >= 0 && quote + 1 < rest.Length ? rest[quote + 1] : null);
	}

	/// <summary>
	/// A name made of a word read as a key word, <c>MODULE</c>, and the names after it. The word is an
	/// identifier a rule of its own made, so that a located reading says where it was written, and the
	/// name's span, its parts' first to last, is known.
	/// </summary>
	public static QualifiedName Named(Identifier word, params Identifier[] rest)
	{
		return new QualifiedName(word, rest);
	}

	/// <summary>A name and the parts after it, as many as were read.</summary>
	public static QualifiedName Chain(Identifier first, Identifier[]? rest)
	{
		return new QualifiedName(first, rest);
	}

	/// <summary>A name and one optional part after it.</summary>
	public static QualifiedName Chain(Identifier first, Identifier? second)
	{
		return second is { } part ? new QualifiedName(first, [part]) : new QualifiedName(first);
	}

	/// <summary>What follows a set target's column: an element of it, or the methods that mutate it.</summary>
	public sealed record TargetTail(Expression? Index, SqlList<Identifier>? MutationPath, bool Trigraphs);

	public static AssignmentTarget Assigned(Identifier column, TargetTail tail)
	{
		return new AssignmentTarget(new QualifiedName(column), tail.Index, tail.MutationPath, tail.Trigraphs);
	}

	/// <summary>
	/// A character set's name: its qualifiers, and the SQL language identifier after them, which a rule
	/// of its own made, so that a located reading knows where the name ends.
	/// </summary>
	public static CharacterSetName CharacterSet(Identifier[]? qualifiers, Identifier name)
	{
		if (qualifiers is not { Length: > 0 })
			return new CharacterSetName(new QualifiedName(name));

		var rest = new Identifier[qualifiers.Length];

		Array.Copy(qualifiers, 1, rest, 0, qualifiers.Length - 1);
		rest[rest.Length - 1] = name;

		return new CharacterSetName(new QualifiedName(qualifiers[0], rest));
	}

	// ── §6.3 Value expression primary ──────────────────────────────────────────

	public static Expression Null()
	{
		return new LiteralValue.Null();
	}

	/// <summary>
	/// Whether a bracket's contents are what follows them asks for: a generalized invocation's are a
	/// primary, and a datetime less a datetime is only ever in brackets of its own.
	/// </summary>
	public static bool Brackets(Towers.Typed value, Towers.Bracket tail)
	{
		return tail.Kind switch
		{
			Towers.Parenthesized => true,
			Towers.Bare => (value.Roles & (Towers.Bare | Towers.Parenthesized)) != 0,
			_ => (value.Roles & ~Towers.Difference) != 0,
		};
	}

	/// <summary>
	/// Whether a bracket read as a value holds nothing but a subquery, which the subquery reading
	/// takes instead.
	/// </summary>
	/// <remarks>
	/// <c>((SELECT a FROM t))</c> is both a scalar subquery and a parenthesized value expression, and
	/// only the subquery is a non-parenthesized primary, which an in value list asks for. The bracket
	/// is read before the subquery so that a nest of ordinary brackets costs one reading a level
	/// instead of a reading of everything below it -- 12.5 rule entries a character at any depth
	/// against 200 at a depth of 800. This declines that reading exactly where the older order would
	/// have taken the subquery, so the tree is the one it always was.
	/// </remarks>
	// Nullable for the reason <c>Towers.RolesOf</c> is: the generator writes a guard into more than
	// one reader, and asks it where the capture may not be bound yet. Nothing wrapped is the answer
	// there, so the bracket reading is not declined on account of a value that has not been read.
	public static bool WrapsQuery(Towers.Typed? value)
	{
		return value?.Node is Expression.Parenthesized { Value: Expression.Subquery };
	}

	/// <summary>A bracket's value expression and what followed it: brackets, a row, or a generalized invocation.</summary>
	public static Towers.Typed Bracketed(Towers.Typed value, Towers.Bracket tail)
	{
		return tail.Kind switch
		{
			Towers.Parenthesized when (value.Roles & ~Towers.Difference) == 0
				=> new(new Expression.Parenthesized(value.Node), Towers.Difference | Towers.Parenthesized),
			Towers.Parenthesized => new(new Expression.Parenthesized(value.Node), Towers.Value | Towers.Parenthesized | (value.Roles & Towers.Truth)),
			Towers.Row => new(new Expression.Row(List(value.Node, tail.Rest)), Towers.Row),
			_ => new(new Expression.Member(new Expression.Generalized(value.Node, tail.Type!), MemberAccessKind.Dot, tail.Method!, tail.Arguments), Towers.Value | Towers.Truth | Towers.Bare),
		};
	}

	/// <summary>
	/// A name and what followed it: a row pattern measure called over a window, a routine's invocation, a
	/// static method's, or a chain. The name was read once for all four.
	/// </summary>
	public static Towers.Typed NamedPrimary(Identifier name, Towers.Chained tail)
	{
		return tail.Kind switch
		{
			Towers.AsMeasure      => new(new Expression.Invocation(new QualifiedName(name), []) { WithoutParentheses = true, Over = tail.Over }, Towers.Value | Towers.Truth | Towers.Bare),
			Towers.AsRoutine      => new(new Expression.Invocation(Chain(name, tail.Rest), tail.Arguments.GetValueOrDefault()), Towers.Value | Towers.Truth | Towers.Bare | Towers.Invoked),
			Towers.AsStaticMethod => new(new Expression.Member(new Expression.Reference(Chain(name, tail.Rest)), MemberAccessKind.StaticMethod, tail.Method!, tail.Arguments), Towers.Value | Towers.Truth | Towers.Bare),
			_                     => new(new Expression.Reference(Chain(name, tail.Rest)), Towers.Value | Towers.Truth | Towers.Bare | Towers.Chain),
		};
	}

	/// <summary>The parts read after a name's first, and what followed them, as one: a chain's own parts come after the qualifiers.</summary>
	public static Towers.Chained Qualified(Towers.Chained qualifiers, Towers.Chained tail)
	{
		if (qualifiers.Rest is not { Length: > 0 })
			return tail;

		if (tail.Rest is not { Length: > 0 })
			return tail with { Rest = qualifiers.Rest };

		var parts = new Identifier[qualifiers.Rest.Length + tail.Rest.Length];

		qualifiers.Rest.CopyTo(parts, 0);
		tail.Rest.CopyTo(parts, qualifiers.Rest.Length);

		return tail with { Rest = parts };
	}

	/// <summary>`.SPECIFICTYPE`, with its brackets where they were written.</summary>
	public static Expression.Member SpecificType(string word, string? brackets)
	{
		return new(null!, MemberAccessKind.Dot, new Identifier(word), brackets is null ? null : []);
	}

	/// <summary>A JSON item method: its name, and the numbers in its brackets.</summary>
	public static Expression Method(string word, string? first, string? second)
	{
		var arguments = new List<Argument>();

		if (first is not null)
			arguments.Add(new Argument(NumericLiteral(first)));

		if (second is not null)
			arguments.Add(new Argument(NumericLiteral(second)));

		return new Expression.Member(null!, MemberAccessKind.Dot, new Identifier(word), SqlList.From(arguments));
	}

	/// <summary>A host parameter, `:a INDICATOR :i`, and whether the key word stood before its indicator.</summary>
	public static Expression HostParameter(Identifier name, Identifier? indicator, bool keyword)
	{
		return new Expression.Parameter(ParameterKind.Host, name) { Indicator = indicator, IndicatorKeyword = indicator is not null && keyword };
	}

	public static Expression Current(string word)
	{
		return new Expression.Current(word.ToUpperInvariant() switch
		{
			"CURRENT_CATALOG" => CurrentValue.Catalog,
			"CURRENT_DEFAULT_TRANSFORM_GROUP" => CurrentValue.DefaultTransformGroup,
			"CURRENT_PATH" => CurrentValue.Path,
			"CURRENT_ROLE" => CurrentValue.Role,
			"CURRENT_SCHEMA" => CurrentValue.Schema,
			"CURRENT_USER" => CurrentValue.CurrentUser,
			"SESSION_USER" => CurrentValue.SessionUser,
			"SYSTEM_USER" => CurrentValue.SystemUser,
			"USER" => CurrentValue.User,
			_ => CurrentValue.Value,
		});
	}

	/// <summary>A function the BNF spells out whose arguments are a comma list: its name as written, and the values.</summary>
	public static Expression.Invocation Invoked(string word, Expression first, Expression[]? rest)
	{
		var arguments = new Argument[(rest?.Length ?? 0) + 1];

		arguments[0] = new Argument(first);

		for (var at = 1; at < arguments.Length; at++)
			arguments[at] = new Argument(rest![at - 1]);

		return new Expression.Invocation(new QualifiedName(new Identifier(word)), SqlList.Own(arguments));
	}

	/// <summary>An array or a multiset by enumeration, empty where nothing was written, and whether its brackets were trigraphs.</summary>
	public static Expression Collection(string word, string bracket, Expression? first, Expression[]? rest)
	{
		SqlList<Expression> items = first is null ? [] : List(first, rest);
		var trigraphs = bracket == "??(";

		return (word[0] | 0x20) == 'a' ? new Expression.Array(items, trigraphs) : new Expression.Multiset(items, trigraphs);
	}

	public static CollectionKind CollectionKindOf(string word)
	{
		return (word[0] | 0x20) switch
		{
			'a' => CollectionKind.Array,
			'm' => CollectionKind.Multiset,
			_ => CollectionKind.Table,
		};
	}

	/// <summary>An SQL argument list: nothing, or the first argument and the rest.</summary>
	public static SqlList<Argument> Arguments(Argument? first, Argument[]? rest)
	{
		return first is null ? [] : List(first, rest);
	}

	/// <summary>Values read with their towers, as the nodes alone.</summary>
	public static SqlList<Expression> Values(Towers.Typed first, Towers.Typed[]? rest)
	{
		var all = new Expression[(rest?.Length ?? 0) + 1];

		all[0] = first.Node;

		for (var at = 1; at < all.Length; at++)
			all[at] = rest![at - 1].Node;

		return SqlList.Own(all);
	}

	// ── §6.28 Operators ────────────────────────────────────────────────────────

	public static Ast.MultisetOperator Multiset(string word)
	{
		return (word[0] | 0x20) switch
		{
			'u' => Ast.MultisetOperator.Union,
			'e' => Ast.MultisetOperator.Except,
			_ => Ast.MultisetOperator.Intersect,
		};
	}

	public static SetQuantifier? Quantifier(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'a' ? SetQuantifier.All : SetQuantifier.Distinct;
	}

	// ── §8 Predicates ──────────────────────────────────────────────────────────

	/// <summary>What `IS [NOT] TRUE` said: whether it was written, and what it tests.</summary>
	public readonly record struct Truth(bool Tested, bool Not, Ast.BooleanLiteral Value);

	/// <summary>Whether a truth test was written, asked by a guard, which may see a nullable struct (Towers.RolesOf).</summary>
	public static bool TestedOf(Truth? truth)
	{
		return truth?.Tested ?? false;
	}

	public static Ast.BooleanLiteral Truthful(string word)
	{
		return (word[0] | 0x20) switch
		{
			't' => Ast.BooleanLiteral.True,
			'f' => Ast.BooleanLiteral.False,
			_ => Ast.BooleanLiteral.Unknown,
		};
	}

	/// <summary>
	/// A predicate's second part with the predicand it follows put in: the one reading of the row, and the
	/// predicate it turned out to be. A comparison is built here, once, from the operator and the right side
	/// the tail kept; the others were built with their left side empty, and `NOT` goes in with it.
	/// </summary>
	public static Expression Predicated(Expression left, Towers.Tail tail)
	{
		switch (tail.Kind)
		{
			case Towers.Comparing:   return new Expression.Comparison(left, tail.Operator, tail.Node!);
			case Towers.Quantifying: return new Expression.QuantifiedComparison(left, tail.Operator, tail.Quantifier.Kind, tail.Subquery!) { QuantifierSpelling = tail.Quantifier.Spelling };
		}

		var not = tail.Not;

		return tail.Node switch
		{
			Expression.Between b => b with { Value = left, Not = not },
			Expression.In i => i with { Value = left, Not = not },
			Expression.Like l => l with { Value = left, Not = not },
			Expression.IsNull n => n with { Value = left, Not = not },
			Expression.IsDistinct d => d with { Left = left, Not = not },
			Expression.IsNormalized n => n with { Value = left, Not = not },
			Expression.MemberOf m => m with { Value = left, Not = not },
			Expression.SubmultisetOf s => s with { Value = left, Not = not },
			Expression.IsSet s => s with { Value = left, Not = not },
			Expression.IsOf o => o with { Value = left, Not = not },
			Expression.Match m => m with { Value = left },
			Expression.Overlaps o => o with { Left = left },
			// Written `IS NOT JSON` after FORMAT, the predicate has its NOT already; after a bare IS, the tail has it.
			Expression.JsonPredicate j => j with { Value = left, Not = j.Not | not },
			Expression.PeriodPredicate p => p with { Left = left is Expression.Reference r ? new PeriodValue.Reference(r.Name) : throw new ArgumentOutOfRangeException(nameof(left), left, "A period predicate names its period by a chain.") },
			_ => throw new ArgumentOutOfRangeException(nameof(tail), tail.Node, "A predicate this method cannot complete."),
		};
	}

	/// <summary>A comparison's tail with the operator written: the node waits for the left side.</summary>
	public static Towers.Tail Compared(Towers.Tail tail, string op)
	{
		return tail with { Operator = ComparisonOf(op) };
	}

	/// <summary>
	/// A comparison, or a quantified one where a quantifier was written, built once with its operands
	/// and its operator (SqlStandard92.gram's <c>Predicate</c>).
	/// </summary>
	public static Expression Compared(Expression left, string op, string? some, Query? sub, Expression? right)
	{
		var compared = ComparisonOf(op);

		if (some is null)
			return new Expression.Comparison(left, compared, right!);

		var (quantifier, spelling) = Quantified(some);

		return new Expression.QuantifiedComparison(left, compared, quantifier, sub!) { QuantifierSpelling = spelling };
	}

	/// <summary>The operator of a comparison, from the longer spellings to the single characters.</summary>
	static ComparisonOperator ComparisonOf(string op)
	{
		return op switch
		{
			"<>" => ComparisonOperator.NotEqual,
			"<=" => ComparisonOperator.LessOrEqual,
			">=" => ComparisonOperator.GreaterOrEqual,
			"="  => ComparisonOperator.Equal,
			"<"  => ComparisonOperator.Less,
			_    => ComparisonOperator.Greater,
		};
	}

	/// <summary>A quantifier and the word it was written by: ALL, ANY, or SOME, which is ANY.</summary>
	public static (Ast.Quantifier Kind, QuantifierSpelling Spelling) Quantified(string word)
	{
		return (word[0] | 0x20) switch
		{
			's'                              => (Ast.Quantifier.Any, QuantifierSpelling.Some),
			'a' when (word[1] | 0x20) == 'l' => (Ast.Quantifier.All, QuantifierSpelling.Any),
			_                                => (Ast.Quantifier.Any, QuantifierSpelling.Any),
		};
	}

	public static Ast.MatchType? Matching(string? word)
	{
		return word is null ? null : (word[0] | 0x20) switch
		{
			's' => Ast.MatchType.Simple,
			'p' => Ast.MatchType.Partial,
			_ => Ast.MatchType.Full,
		};
	}

	/// <summary>`UNIQUE NULLS [NOT] DISTINCT`: null where nothing was said.</summary>
	public static NullDistinctness? Nulls(string? distinct, string? not)
	{
		return distinct is null ? null : not is null ? NullDistinctness.Distinct : NullDistinctness.NotDistinct;
	}

	public static BetweenSymmetry? Symmetry(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'a' ? BetweenSymmetry.Asymmetric : BetweenSymmetry.Symmetric;
	}

	public static Expression Membership(string word, bool of, Expression collection)
	{
		return (word[0] | 0x20) == 'm'
			? new Expression.MemberOf(null!, false, of, collection)
			: new Expression.SubmultisetOf(null!, false, of, collection);
	}

	public static NormalForm? Form(string? word)
	{
		return word?.ToUpperInvariant() switch
		{
			null => null,
			"NFC" => NormalForm.NFC,
			"NFD" => NormalForm.NFD,
			"NFKC" => NormalForm.NFKC,
			_ => NormalForm.NFKD,
		};
	}

	public static JsonPredicateType? JsonType(string? word)
	{
		return word?.ToUpperInvariant() switch
		{
			null => null,
			"VALUE" => JsonPredicateType.Value,
			"ARRAY" => JsonPredicateType.Array,
			"OBJECT" => JsonPredicateType.Object,
			_ => JsonPredicateType.Scalar,
		};
	}

	/// <summary>`WITH UNIQUE KEYS` or `WITHOUT UNIQUE KEYS`, from the words written: null where none were.</summary>
	public static JsonKeyUniqueness? Uniqueness(string? words)
	{
		if (words is null)
			return null;

		return words.TrimStart().StartsWith("WITHOUT", StringComparison.OrdinalIgnoreCase) ? JsonKeyUniqueness.WithoutUniqueKeys : JsonKeyUniqueness.WithUniqueKeys;
	}

	/// <summary>Whether a key uniqueness constraint's words end in its noise word KEYS: the default where none were written.</summary>
	public static JsonKeyUniquenessSpelling UniquenessSpelling(string? words)
	{
		return words is null || words.TrimEnd().EndsWith("KEYS", StringComparison.OrdinalIgnoreCase) ? JsonKeyUniquenessSpelling.Keys : JsonKeyUniquenessSpelling.KeysOmitted;
	}

	/// <summary>IS JSON, its key uniqueness constraint from the words written.</summary>
	public static Expression JsonPredicate(Expression value, JsonInputClause? input, bool not, JsonPredicateType? type, string? uniqueness)
	{
		return new Expression.JsonPredicate(value, input, not, type, Uniqueness(uniqueness)) { UniquenessSpelling = UniquenessSpelling(uniqueness) };
	}

	/// <summary>JSON_OBJECT, its key uniqueness constraint from the words written.</summary>
	public static Expression JsonObject(SqlList<JsonMember> members, JsonNullHandling? nulls, string? uniqueness, JsonOutput? output)
	{
		return new Expression.JsonObject(members, nulls, Uniqueness(uniqueness), output) { UniquenessSpelling = UniquenessSpelling(uniqueness) };
	}

	/// <summary>JSON_OBJECTAGG, its key uniqueness constraint from the words written.</summary>
	public static Expression JsonObjectAggregate(JsonMember pair, JsonNullHandling? nulls, string? uniqueness, JsonOutput? output)
	{
		return new Expression.JsonObjectAggregate(pair, nulls, Uniqueness(uniqueness), output) { UniquenessSpelling = UniquenessSpelling(uniqueness) };
	}

	/// <summary>JSON(x), its key uniqueness constraint from the words written.</summary>
	public static Expression JsonParse(Expression value, JsonInputClause? input, string? uniqueness)
	{
		return new Expression.JsonParse(value, input, Uniqueness(uniqueness)) { UniquenessSpelling = UniquenessSpelling(uniqueness) };
	}

	/// <summary>JSON_QUERY, its wrapper behavior from the words written.</summary>
	public static Expression JsonQuery(JsonApiCommon common, JsonOutput? output, string? wrapper, JsonQuotes? quotes, JsonQueryBehavior? onEmpty, JsonQueryBehavior? onError)
	{
		return new Expression.JsonQuery(common, output, Wrapper(wrapper), quotes, onEmpty, onError) { WrapperSpelling = WrapperSpelling(wrapper) };
	}

	public static JsonEncoding? Encoding(string? word)
	{
		return word?.ToUpperInvariant() switch
		{
			null => null,
			"UTF8" => JsonEncoding.Utf8,
			"UTF16" => JsonEncoding.Utf16,
			_ => JsonEncoding.Utf32,
		};
	}

	public static PeriodOperator Period(string word, bool immediately)
	{
		return word.ToUpperInvariant() switch
		{
			"OVERLAPS" => PeriodOperator.Overlaps,
			"EQUALS" => PeriodOperator.Equals,
			"PRECEDES" when immediately => PeriodOperator.ImmediatelyPrecedes,
			"PRECEDES" => PeriodOperator.Precedes,
			_ when immediately => PeriodOperator.ImmediatelySucceeds,
			_ => PeriodOperator.Succeeds,
		};
	}

	// ── §6.30–6.36 Value functions ─────────────────────────────────────────────

	/// <summary>A name read as a key word, as the one part of a routine's name.</summary>
	public static QualifiedName Name(string word)
	{
		return new(new Identifier(word));
	}

	/// <summary>A function the BNF spells out whose arguments are a comma list: its name as written, and the arguments written, in order.</summary>
	public static Expression.Invocation Call(string word, params Expression?[] arguments)
	{
		var written = new List<Argument>(arguments.Length);

		foreach (var argument in arguments)
			if (argument is not null)
				written.Add(new Argument(argument));

		return new Expression.Invocation(Name(word), SqlList.From(written));
	}

	/// <summary>What a regular expression function searches: a pattern, its flags, the string, where to start, and the units.</summary>
	public sealed record Search(Expression Pattern, Expression? Flag, Expression Value, Expression? From, CharacterLengthUnits? Using);

	public static Expression.Regex Regex(RegexFunction function, Search search)
	{
		return new(function, search.Pattern, search.Value) { Flag = search.Flag, From = search.From, Using = search.Using };
	}

	public static RegexPositionStartOrAfter? StartOrAfter(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 's' ? RegexPositionStartOrAfter.Start : RegexPositionStartOrAfter.After;
	}

	public static LengthFunction LengthFunctionOf(string word)
	{
		return LengthFunction.CharacterLength;
	}

	/// <summary>CHAR_LENGTH or CHARACTER_LENGTH, the one function, and the name it was written by.</summary>
	public static Expression CharacterLength(string word, Expression value, CharacterLengthUnits? units)
	{
		var spelling = word.Length > "CHAR_LENGTH".Length ? LengthFunctionSpelling.CharacterLength : LengthFunctionSpelling.CharLength;

		return new Expression.Length(LengthFunction.CharacterLength, value, units) { FunctionSpelling = spelling };
	}

	public static int UnitCode(string units)
	{
		return (units[0] | 0x20) == 'c' ? 1 : 2;
	}

	public static CharacterLengthUnits? UnitsOf(int code)
	{
		return code switch
		{
			1 => CharacterLengthUnits.Characters,
			2 => CharacterLengthUnits.Octets,
			_ => null,
		};
	}

	public static CharacterLengthUnits? UnitsOf(string? units)
	{
		return units is null ? null : UnitsOf(UnitCode(units));
	}

	public static ExtractField ExtractFieldOf(string word)
	{
		return word.ToUpperInvariant() switch
		{
			"YEAR" => Ast.ExtractField.Year,
			"MONTH" => Ast.ExtractField.Month,
			"DAY" => Ast.ExtractField.Day,
			"HOUR" => Ast.ExtractField.Hour,
			"MINUTE" => Ast.ExtractField.Minute,
			"SECOND" => Ast.ExtractField.Second,
			"TIMEZONE_HOUR" => Ast.ExtractField.TimezoneHour,
			_ => Ast.ExtractField.TimezoneMinute,
		};
	}

	public static TranslateFunction TranslateOf(string word)
	{
		return (word[0] | 0x20) == 'c' ? TranslateFunction.Convert : TranslateFunction.Translate;
	}

	/// <summary>`NORMALIZE`: the value, the form, and the result's length with its multiplier and units.</summary>
	public static Expression Normalized(Expression value, string? form, Length? length)
	{
		var size = length?.LargeObject;

		return new Expression.Normalize(value, Form(form), size is null ? null : NumericLiteral(size.Value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
		{
			MaxLengthMultiplier = size?.Multiplier,
			MaxLengthUnit       = length?.Unit,
		};
	}

	/// <summary>What follows a substring's string: `FROM`, `FOR` and units (kind 0, or 1 with units), or `SIMILAR` and `ESCAPE` (kind 2).</summary>
	public sealed record SubstringParts(int Kind, Expression? From, Expression? For, CharacterLengthUnits? Using, Expression? Pattern, Expression? Escape);

	/// <summary>A character substring, or a binary one where no units are named; `SIMILAR` a character one's alone.</summary>
	public static bool SubstringFits(Towers.Typed? value, SubstringParts? tail)
	{
		var roles = Towers.RolesOf(value);
		var kind  = tail?.Kind ?? 0;

		return kind == 2 ? (roles & Towers.Character) != 0 : Towers.Characters(roles, kind == 1);
	}

	public static Expression Substring(Expression value, SubstringParts tail)
	{
		return tail.Kind == 2
			? new Expression.SubstringSimilar(value, tail.Pattern!, tail.Escape!)
			: new Expression.Substring(value, tail.From!, tail.For, tail.Using);
	}

	/// <summary>A trim's operands as read, and what they can be: the towers of the character and the source together.</summary>
	public sealed record TrimParts(int Roles, TrimSpecification? Specification, Expression? Character, bool From, Expression Source);

	public static int RolesOf(TrimParts? parts)
	{
		return parts?.Roles ?? 0;
	}

	/// <summary>What <c>TRIM (</c> began with: the trim specification, the characters to trim and the <c>FROM</c>, where each was written.</summary>
	internal sealed record TrimHead(string? How, Expression? What, string? From);

	public static TrimSpecification TrimSpecificationOf(string word)
	{
		return (word[0] | 0x20) switch
		{
			'l' => TrimSpecification.Leading,
			't' => TrimSpecification.Trailing,
			_ => TrimSpecification.Both,
		};
	}

	public static Expression Trimmed(TrimParts parts)
	{
		return Trim(parts.Specification, parts.Character, parts.From, parts.Source);
	}

	/// <summary>A trim; BOTH where no specification was written, which the standard calls implicit.</summary>
	public static Expression Trim(TrimSpecification? specification, Expression? character, bool from, Expression source)
	{
		return new Expression.Trim(specification ?? TrimSpecification.Both, character, from, source) { SpecificationOmitted = specification is null };
	}

	public static Expression CurrentTime(string word, string? precision)
	{
		return new Expression.Current(
			word.ToUpperInvariant() switch
			{
				"CURRENT_TIMESTAMP" => CurrentValue.Timestamp,
				"CURRENT_TIME" => CurrentValue.Time,
				"LOCALTIMESTAMP" => CurrentValue.LocalTimestamp,
				_ => CurrentValue.LocalTime,
			},
			null,
			precision is null ? null : NumericLiteral(precision));
	}

	// ── §6.10 Window functions, §10.9 Aggregates ───────────────────────────────

	/// <summary>An aggregate with `RUNNING` or `FINAL` before it.</summary>
	public static Expression WithSemantics(Expression aggregate, string word)
	{
		return aggregate switch
		{
			Expression.Invocation i => i with { Semantics = SemanticsOf(word) },
			Expression.JsonArrayAggregate a => a with { Semantics = SemanticsOf(word) },
			Expression.JsonObjectAggregate o => o with { Semantics = SemanticsOf(word) },
			_ => throw new ArgumentOutOfRangeException(nameof(aggregate), aggregate, "An aggregate this method does not know."),
		};
	}

	/// <summary>An aggregate with the window it is computed over, where one was named.</summary>
	public static Expression WithOver(Expression aggregate, WindowReference? over)
	{
		return over is null ? aggregate : aggregate switch
		{
			Expression.Invocation i => i with { Over = over },
			Expression.JsonArrayAggregate a => a with { Over = over },
			Expression.JsonObjectAggregate o => o with { Over = over },
			_ => throw new ArgumentOutOfRangeException(nameof(aggregate), aggregate, "An aggregate this method does not know."),
		};
	}

	/// <summary>An aggregate with its `FILTER`.</summary>
	public static Expression Filtered(Expression aggregate, FilterClause filter)
	{
		return aggregate switch
		{
			Expression.Invocation i => i with { Filter = filter },
			Expression.JsonArrayAggregate a => a with { Filter = filter },
			Expression.JsonObjectAggregate o => o with { Filter = filter },
			_ => throw new ArgumentOutOfRangeException(nameof(aggregate), aggregate, "An aggregate this method does not know."),
		};
	}

	public static RowPatternSemantics SemanticsOf(string word)
	{
		return (word[0] | 0x20) == 'r' ? RowPatternSemantics.Running : RowPatternSemantics.Final;
	}

	public static NullTreatment? NullTreatmentOf(string? words)
	{
		return words is null ? null : (words.TrimStart()[0] | 0x20) == 'r' ? NullTreatment.RespectNulls : NullTreatment.IgnoreNulls;
	}

	public static FromFirstOrLast? FirstOrLast(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'f' ? FromFirstOrLast.First : FromFirstOrLast.Last;
	}

	/// <summary>A row marker, and the sign and delta after it where they were written.</summary>
	public static Expression Marked(string word, string? sign, Expression? delta)
	{
		return new Expression.RowMarker(
			word.ToUpperInvariant() switch
			{
				"BEGIN_PARTITION" => RowMarkerKind.BeginPartition,
				"BEGIN_FRAME" => RowMarkerKind.BeginFrame,
				"CURRENT_ROW" => RowMarkerKind.CurrentRow,
				"FRAME_ROW" => RowMarkerKind.FrameRow,
				"END_FRAME" => RowMarkerKind.EndFrame,
				_ => RowMarkerKind.EndPartition,
			},
			SignOf(sign), delta);
	}

	/// <summary>`ON OVERFLOW TRUNCATE`: the filler where one was written, and `WITH COUNT` or `WITHOUT COUNT`.</summary>
	public static ListaggOverflow Truncated(string? filler, string count)
	{
		return new(true, filler is null ? null : StringLiteral(filler), count.Length == 4);
	}

	// ── JSON ───────────────────────────────────────────────────────────────────

	/// <summary>A list whose first element may not have been written, and then none was.</summary>
	public static SqlList<T> ListOrEmpty<T>(T? first, T[]? rest) where T : class
	{
		return first is null ? [] : List(first, rest);
	}

	public static JsonNullHandling? NullHandling(string? words)
	{
		return words is null ? null : (words.TrimStart()[0] | 0x20) == 'n' ? JsonNullHandling.NullOnNull : JsonNullHandling.AbsentOnNull;
	}

	/// <summary>A wrapper behavior from its words: `WITHOUT [ARRAY]`, `WITH [CONDITIONAL | UNCONDITIONAL] [ARRAY]`.</summary>
	public static JsonWrapperBehavior? Wrapper(string? words)
	{
		if (words is null)
			return null;

		var upper = words.ToUpperInvariant();

		if (upper.TrimStart().StartsWith("WITHOUT", StringComparison.Ordinal))
			return JsonWrapperBehavior.WithoutArray;

		if (upper.Contains("UNCONDITIONAL"))
			return JsonWrapperBehavior.WithUnconditionalArray;

		if (upper.Contains("CONDITIONAL"))
			return JsonWrapperBehavior.WithConditionalArray;

		return JsonWrapperBehavior.WithArray;
	}

	/// <summary>Whether a wrapper behavior's words end in its noise word ARRAY: the default where none were written.</summary>
	public static JsonWrapperBehaviorSpelling WrapperSpelling(string? words)
	{
		return words is null || words.TrimEnd().EndsWith("ARRAY", StringComparison.OrdinalIgnoreCase) ? JsonWrapperBehaviorSpelling.Array : JsonWrapperBehaviorSpelling.ArrayOmitted;
	}

	public static JsonQueryBehavior? QueryBehavior(string? words)
	{
		if (words is null)
			return null;

		var upper = words.ToUpperInvariant().Trim();

		return upper.StartsWith("ERROR", StringComparison.Ordinal) ? JsonQueryBehavior.Error
			: upper.StartsWith("NULL", StringComparison.Ordinal) ? JsonQueryBehavior.Null
			: upper.EndsWith("ARRAY", StringComparison.Ordinal) ? JsonQueryBehavior.EmptyArray
			: JsonQueryBehavior.EmptyObject;
	}

	public static JsonExistsErrorBehavior? ExistsBehavior(string? word)
	{
		return word?.ToUpperInvariant() switch
		{
			null => null,
			"TRUE" => JsonExistsErrorBehavior.True,
			"FALSE" => JsonExistsErrorBehavior.False,
			"UNKNOWN" => JsonExistsErrorBehavior.Unknown,
			_ => JsonExistsErrorBehavior.Error,
		};
	}

	// ── §6.39 The path language ────────────────────────────────────────────────

	/// <summary>A path operator and the operand after it.</summary>
	public sealed record PathOperated(string Operator, JsonPathExpression Operand);

	public static JsonPathExpression PathFold(JsonPathExpression first, PathOperated[]? rest)
	{
		foreach (var (op, operand) in rest ?? [])
			first = new JsonPathExpression.Binary(first, op switch
			{
				"+" => JsonPathBinaryOperator.Add,
				"-" => JsonPathBinaryOperator.Subtract,
				"*" => JsonPathBinaryOperator.Multiply,
				"/" => JsonPathBinaryOperator.Divide,
				_   => JsonPathBinaryOperator.Modulo,
			}, operand);

		return first;
	}

	/// <summary>The signs in front of a path operand, innermost last.</summary>
	/// <remarks>
	/// Each sign is its own token capture, so `signs` is the array of operators actually matched —
	/// never the source text between them. That is what keeps a comment between two signs, as in
	/// `- /*+*/ - $`, from being read for a third sign it only looks like it contains.
	/// </remarks>
	public static JsonPathExpression PathSigned(JsonPathUnaryOperator[]? signs, JsonPathExpression operand)
	{
		for (var at = (signs?.Length ?? 0) - 1; at >= 0; at--)
			operand = new JsonPathExpression.Unary(signs![at], operand);

		return operand;
	}

	public static JsonPathExpression PathAccessed(JsonPathExpression primary, JsonPathAccessor[]? accessors)
	{
		foreach (var accessor in accessors ?? [])
			primary = new JsonPathExpression.Access(primary, accessor);

		return primary;
	}

	/// <summary>
	/// Whether an item method's precision and scale, which the path language holds as <c>int</c>s, fit; the
	/// SQL accessor keeps them as the literals they were written as, and is not asked.
	/// </summary>
	public static bool FitsMethod(Expression? method)
	{
		if (method is not Expression.Member { Arguments: { } arguments })
			return true;

		foreach (var argument in arguments)
			if (argument.Value is LiteralValue.Numeric number && !Fits(number.Text))
				return false;

		return true;
	}

	/// <summary>An item method in the path language, from the method the SQL accessor reads it as.</summary>
	public static JsonMethod PathMethod(Expression method)
	{
		var member    = (Expression.Member)method;
		var arguments = member.Arguments ?? [];
		int? First()
		{
			return arguments.Count > 0 ? Integer(((LiteralValue.Numeric)arguments[0].Value).Text) : null;
		}

		int? Second()
		{
			return arguments.Count > 1 ? Integer(((LiteralValue.Numeric)arguments[1].Value).Text) : null;
		}

		return member.Name.Text.ToUpperInvariant() switch
		{
			"TYPE"         => new JsonMethod(JsonMethodKind.Type),
			"SIZE"         => new JsonMethod(JsonMethodKind.Size),
			"DOUBLE"       => new JsonMethod(JsonMethodKind.Double),
			"CEILING"      => new JsonMethod(JsonMethodKind.Ceiling),
			"FLOOR"        => new JsonMethod(JsonMethodKind.Floor),
			"ABS"          => new JsonMethod(JsonMethodKind.Abs),
			"KEYVALUE"     => new JsonMethod(JsonMethodKind.KeyValue),
			"BIGINT"       => new JsonMethod(JsonMethodKind.BigInt),
			"BOOLEAN"      => new JsonMethod(JsonMethodKind.Boolean),
			"DATETIME"     => new JsonMethod(JsonMethodKind.DateTime),
			"DATE"         => new JsonMethod(JsonMethodKind.Date),
			"INTEGER"      => new JsonMethod(JsonMethodKind.Integer),
			"NUMBER"       => new JsonMethod(JsonMethodKind.Number),
			"STRING"       => new JsonMethod(JsonMethodKind.String),
			"DECIMAL"      => new JsonMethod(JsonMethodKind.Decimal, First(), Second()),
			"TIMESTAMP_TZ" => new JsonMethod(JsonMethodKind.TimestampTz, First()),
			"TIMESTAMP"    => new JsonMethod(JsonMethodKind.Timestamp, First()),
			"TIME_TZ"      => new JsonMethod(JsonMethodKind.TimeTz, First()),
			_              => new JsonMethod(JsonMethodKind.Time, First()),
		};
	}

	public static JsonPathPredicate PathOr(JsonPathPredicate first, JsonPathPredicate[]? rest)
	{
		return rest is not { Length: > 0 } ? first : new JsonPathPredicate.Or(List(first, rest));
	}

	/// <summary>A JSON path comparison from the operator written: every operator of the standard's JSON comp op.</summary>
	public static JsonPathPredicate PathComparison(JsonPathExpression left, string op, JsonPathExpression right)
	{
		var (kind, spelling) = op switch
		{
			"==" => (JsonPathComparisonOperator.Equal,          JsonPathComparisonOperatorSpelling.LessGreater),
			"<>" => (JsonPathComparisonOperator.NotEqual,       JsonPathComparisonOperatorSpelling.LessGreater),
			"!=" => (JsonPathComparisonOperator.NotEqual,       JsonPathComparisonOperatorSpelling.Exclamation),
			"<=" => (JsonPathComparisonOperator.LessOrEqual,    JsonPathComparisonOperatorSpelling.LessGreater),
			">=" => (JsonPathComparisonOperator.GreaterOrEqual, JsonPathComparisonOperatorSpelling.LessGreater),
			"<"  => (JsonPathComparisonOperator.Less,           JsonPathComparisonOperatorSpelling.LessGreater),
			">"  => (JsonPathComparisonOperator.Greater,        JsonPathComparisonOperatorSpelling.LessGreater),
			_    => throw new ArgumentOutOfRangeException(nameof(op), op, "The grammar reads no other JSON path comparison operator."),
		};

		return new JsonPathPredicate.Comparison(left, kind, right) { OperatorSpelling = spelling };
	}

	// ── §7.6 Row pattern recognition, §7.11 Windows, §10.10 Sort specifications ─

	/// <summary>`MATCH_RECOGNIZE`: what its common syntax said, with its partitioning, order, measures and rows per match.</summary>
	public static RowPatternClause Recognized(SqlList<Expression>? partition, OrderByClause? order, SqlList<RowPatternMeasure>? measures, RowsPerMatch? rows, RowPatternClause common)
	{
		return common with { PartitionBy = partition ?? [], OrderBy = order, Measures = measures ?? [], RowsPerMatch = rows };
	}

	public static RowsPerMatch AllRows(string? handling)
	{
		return handling is null ? RowsPerMatch.All : (handling.TrimStart()[0] | 0x20) switch
		{
			's' => RowsPerMatch.AllShowEmpty,
			'o' => RowsPerMatch.AllOmitEmpty,
			_ => RowsPerMatch.AllWithUnmatched,
		};
	}

	/// <summary>The common syntax of a row pattern: the skip, `INITIAL` or `SEEK`, the pattern, its subsets and its definitions.</summary>
	public static RowPatternClause Common(RowPatternSkip? skip, string? initial, RowPattern pattern, SqlList<RowPatternSubset>? subsets, RowPatternDefinition first, RowPatternDefinition[]? rest)
	{
		return new([], null, [], null, skip, initial is null ? null : (initial[0] | 0x20) == 'i' ? RowPatternInitial.Initial : RowPatternInitial.Seek, pattern, subsets ?? [], List(first, rest));
	}

	public static RowPattern Alternation(RowPattern first, RowPattern[]? rest)
	{
		return rest is not { Length: > 0 } ? first : new RowPattern.Alternation(List(first, rest));
	}

	public static RowPattern Sequence(RowPattern first, RowPattern[]? rest)
	{
		return rest is not { Length: > 0 } ? first : new RowPattern.Sequence(List(first, rest));
	}

	/// <summary>A window frame: the measures before it, its units, extent and exclusion, and the row pattern after it.</summary>
	public static WindowFrame Framed(SqlList<RowPatternMeasure>? measures, string units, WindowFrameExtent extent, WindowFrameExclusion? exclusion, RowPatternClause? common)
	{
		var unit = (units[0] | 0x20) switch
		{
			'r' when (units[1] | 0x20) == 'o' => WindowFrameUnit.Rows,
			'r'                               => WindowFrameUnit.Range,
			_                                 => WindowFrameUnit.Groups,
		};

		var pattern = common is null && measures is null ? null : (common ?? new RowPatternClause([], null, [], null, null, null, null, [], [])) with { Measures = measures ?? [] };

		return new WindowFrame(unit, extent, exclusion, pattern);
	}

	public static WindowFrameExclusion Exclusion(string words)
	{
		return (words.TrimStart()[0] | 0x20) switch
		{
			'c' => WindowFrameExclusion.CurrentRow,
			'g' => WindowFrameExclusion.Group,
			't' => WindowFrameExclusion.Ties,
			_ => WindowFrameExclusion.NoOthers,
		};
	}

	/// <summary>
	/// A query's order, each key written with no direction ASC with <see cref="SortItem.DirectionOmitted"/>: the standard's
	/// rule for the sort direction where DESC is not written. The orders of a window, an aggregate and WITHIN GROUP are not
	/// under that rule and keep a null direction.
	/// </summary>
	public static OrderByClause? Ascending(OrderByClause? order)
	{
		if (order is null)
			return null;

		var items = new SortItem[order.Items.Count];

		for (var at = 0; at < items.Length; at++)
		{
			var item = order.Items[at];

			items[at] = item.Direction is null ? item with { Direction = SortDirection.Asc, DirectionOmitted = true } : item;
		}

		return order with { Items = SqlList.Own(items) };
	}

	public static SortItem Sorted(Expression key, string? direction, string? nulls)
	{
		return new(key,
			direction is null ? null : (direction[0] | 0x20) == 'a' ? SortDirection.Asc : SortDirection.Desc,
			nulls is null ? null : (nulls[0] | 0x20) == 'f' ? NullOrdering.First : NullOrdering.Last);
	}

	// ── §11 Triggers and SQL-invoked routines ──────────────────────────────────

	/// <summary>A triggered SQL statement: the statements, and whether they were a `BEGIN ATOMIC` block.</summary>
	public sealed record Triggered(SqlList<Statement> Statements, bool Atomic);

	/// <summary>`FOR EACH ROW` or `FOR EACH STATEMENT`.</summary>
	public static TriggerGranularity? GranularityOf(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'r' ? TriggerGranularity.Row : TriggerGranularity.Statement;
	}

	/// <summary>A parameter's type, and whether `AS LOCATOR` followed it.</summary>
	public sealed record ParameterTyped(DataType Type, bool Locator);

	/// <summary>A table parameter's semantics, and a set's pruning.</summary>
	public sealed record TableSemanticsOf(TableSemantics Semantics, TablePruning? Pruning);

	/// <summary>`IN`, `OUT` or `INOUT`.</summary>
	public static ParameterMode? ModeOf(string? word)
	{
		return word is null ? null : word.Length == 2 ? ParameterMode.In : word.Length == 3 ? ParameterMode.Out : ParameterMode.InOut;
	}

	/// <summary>`SQL SECURITY INVOKER` or `SQL SECURITY DEFINER`.</summary>
	public static SqlSecurity? SecurityOf(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'i' ? SqlSecurity.Invoker : SqlSecurity.Definer;
	}

	// ── §14, §16–§23 Statements ────────────────────────────────────────────────

	/// <summary>A key word as the member of <typeparamref name="T"/> spelled like it: `ABSOLUTE`, `ROW_COUNT`, `KEY_TYPE`.</summary>
	public static T EnumOf<T>(string word) where T : struct
	{
		return (T)Enum.Parse(typeof(T), word.Replace("_", ""), true);
	}

	/// <summary>A target: a name, or an element of the array it names.</summary>
	public static Expression Target(QualifiedName name, string? bracket, Expression? index)
	{
		return index is null
			? new Expression.Reference(name)
			: new Expression.Element(new Expression.Reference(name), index, null, bracket == "??(");
	}

	public static Statement SetValue(string word, Expression value)
	{
		return (word[0] | 0x20) switch
		{
			'c' => new Statement.SetCatalog { Value = value },
			's' => new Statement.SetSchema { Value = value },
			'n' => new Statement.SetNames { Value = value },
			_ => new Statement.SetPath { Value = value },
		};
	}

	/// <summary>
	/// The identifier a statement, a descriptor or a cursor is named by, where it was named by one alone;
	/// with a scope before it, or a value of another kind, the name is an extended one.
	/// </summary>
	static Identifier? Alone(string? scope, Expression value)
	{
		return scope is null && value is Expression.Reference { Name.Count: 1 } reference ? reference.Name[0] : null;
	}

	static bool IsGlobal(string? scope)
	{
		return scope is not null && (scope[0] | 0x20) == 'g';
	}

	static bool IsLocal(string? scope)
	{
		return scope is not null && (scope[0] | 0x20) == 'l';
	}

	public static StatementReference StatementName(string? scope, Expression value)
	{
		return Alone(scope, value) is { } name
			? new StatementReference(name)
			: new StatementReference(null, value, IsGlobal(scope), IsLocal(scope));
	}

	public static DescriptorReference DescriptorName(string? scope, Expression value, bool ptf)
	{
		return Alone(scope, value) is { } name
			? new DescriptorReference(name, null, ptf)
			: new DescriptorReference(null, value, ptf, IsGlobal(scope), IsLocal(scope));
	}

	public static CursorReference CursorName(string? scope, Expression value, bool ptf)
	{
		return Alone(scope, value) is { } name
			? new CursorReference(new QualifiedName(name), null, ptf)
			: new CursorReference(null, value, ptf, IsGlobal(scope), IsLocal(scope));
	}

	/// <summary>What `ALL` is qualified by in a diagnostics statement, and a condition's number.</summary>
	public sealed record AllOf(AllInformationQualifier Qualifier, Expression? Number);

	/// <summary>`USING [SQL] DESCRIPTOR d`.</summary>
	public sealed record UsingDescriptor(bool SqlKeyword, DescriptorReference Descriptor);

	/// <summary>What a copy descriptor statement says after its source: the item's index and what it takes, where an item is copied, and the target.</summary>
	public sealed record CopyTail(Expression? SourceIndex, SqlList<DescriptorCopyOption>? Options, DescriptorReference Target, Expression? TargetIndex);

	public static DescriptorCopy Copy(DescriptorReference source, CopyTail tail)
	{
		return tail.SourceIndex is null
			? new DescriptorCopy.Whole(source, tail.Target)
			: new DescriptorCopy.Item(source, tail.SourceIndex, tail.Options.GetValueOrDefault(), tail.Target, tail.TargetIndex!);
	}

	// ── §11 Schema definition and manipulation ─────────────────────────────────

	/// <summary>`TRANSFORMS`, rather than `TRANSFORM`.</summary>
	public static bool IsPlural(string keyword)
	{
		return keyword.Length == 10;
	}

	/// <summary>The kinds of transform a group drops, one or both.</summary>
	public static SqlList<TransformDirection> Directions(TransformDirection first, TransformDirection? second)
	{
		return second is { } other ? [first, other] : [first];
	}

	/// <summary>A schema's name and its authorization, either or both.</summary>
	public sealed record SchemaNaming(QualifiedName? Name, AuthorizationIdentifier? Authorization);

	/// <summary>A schema's default character set and path, and whether the path was written first.</summary>
	public sealed record SchemaDefaults(CharacterSetName? CharacterSet, PathSpecification? Path, bool PathFirst);

	public static Statement.CreateSchema Schema(SchemaNaming naming, SchemaDefaults? defaults, Statement[]? elements)
	{
		return new()
		{
			Name = naming.Name,
			Authorization = naming.Authorization,
			DefaultCharacterSet = defaults?.CharacterSet,
			Path = defaults?.Path,
			PathFirst = defaults?.PathFirst ?? false,
			Elements = SqlList.Own(elements ?? []),
		};
	}

	/// <summary>`GLOBAL TEMPORARY` or `LOCAL TEMPORARY`.</summary>
	public static TableScope? ScopeOf(string? words)
	{
		return words is null ? null : (words.TrimStart()[0] | 0x20) == 'g' ? TableScope.GlobalTemporary : TableScope.LocalTemporary;
	}

	/// <summary>`PRESERVE` or `DELETE` of `ON COMMIT … ROWS`.</summary>
	public static TableCommitAction? CommitOf(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'p' ? TableCommitAction.Preserve : TableCommitAction.Delete;
	}

	public static LikeOption LikeOptionOf(string inclusion, string kind)
	{
		var including = (inclusion[0] | 0x20) == 'i';

		return (kind[0] | 0x20) switch
		{
			'i' => including ? LikeOption.IncludingIdentity : LikeOption.ExcludingIdentity,
			'd' => including ? LikeOption.IncludingDefaults : LikeOption.ExcludingDefaults,
			_   => including ? LikeOption.IncludingGenerated : LikeOption.ExcludingGenerated,
		};
	}

	/// <summary>`PERIOD FOR SYSTEM_TIME`, or an application time period's name.</summary>
	public sealed record PeriodName(PeriodKind Kind, Identifier? Name);

	/// <summary>A period added, and the two columns added with it where they were.</summary>
	public static AlterTableAction AddPeriod(PeriodDefinition period, ColumnDefinition? first, string? firstKeyword, ColumnDefinition? second, string? secondKeyword)
	{
		return new AlterTableAction.AddPeriod(
			period,
			first is null || second is null
				? []
				: [new AlterTableAction.AddColumn(first, firstKeyword is not null), new AlterTableAction.AddColumn(second, secondKeyword is not null)]);
	}

	/// <summary>`WITH [CASCADED | LOCAL] CHECK OPTION`, where it was written: the level; CASCADED where none was written, which the standard calls implicit.</summary>
	public static CheckOption? CheckOptionOf(string? check, string? level)
	{
		return check is null ? null : level is null || (level[0] | 0x20) == 'c' ? CheckOption.Cascaded : CheckOption.Local;
	}

	/// <summary>A referential triggered action's rules, and whether the delete rule was written first.</summary>
	public sealed record ReferentialRules(ReferentialAction? OnUpdate, ReferentialAction? OnDelete, bool DeleteFirst);

	/// <summary>A REFERENCES clause; NO ACTION for a rule not written, which the standard calls implicit.</summary>
	public static ReferencesSpecification References(QualifiedName table, SqlList<Identifier>? columns, Identifier? period, string? match, ReferentialRules? rules)
	{
		var update = rules?.OnUpdate;
		var delete = rules?.OnDelete;

		return new ReferencesSpecification(table, columns ?? [], period, Matching(match), update ?? ReferentialAction.NoAction, delete ?? ReferentialAction.NoAction, rules?.DeleteFirst ?? false)
		{
			OnUpdateOmitted = update is null,
			OnDeleteOmitted = delete is null,
		};
	}

	/// <summary>`NO PAD` or `PAD SPACE`.</summary>
	public static PadCharacteristic? PaddingOf(string? words)
	{
		return words is null ? null : (words.TrimStart()[0] | 0x20) == 'n' ? PadCharacteristic.NoPad : PadCharacteristic.PadSpace;
	}

	/// <summary>`GRANT OPTION FOR` or `HIERARCHY OPTION FOR`.</summary>
	public static RevokeOption? RevokeOptionOf(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'g' ? RevokeOption.GrantOptionFor : RevokeOption.HierarchyOptionFor;
	}

	/// <summary>The privileges granted or revoked, and the object they are on.</summary>
	public sealed record PrivilegesOn(SqlList<Privilege> Items, PrivilegeObject Object);

	public static PrivilegeKind PrivilegeKindOf(string word)
	{
		return word.ToUpperInvariant() switch
		{
			"INSERT" => PrivilegeKind.Insert,
			"UPDATE" => PrivilegeKind.Update,
			"REFERENCES" => PrivilegeKind.References,
			"DELETE" => PrivilegeKind.Delete,
			"USAGE" => PrivilegeKind.Usage,
			"TRIGGER" => PrivilegeKind.Trigger,
			"UNDER" => PrivilegeKind.Under,
			_ => PrivilegeKind.Execute,
		};
	}

	/// <summary>A routine type: its kind, and a method's modifier where one was written.</summary>
	public sealed record RoutineTypeOf(RoutineKind Kind, MethodModifier? Modifier);

	public static RoutineTypeOf Method(string? modifier)
	{
		return new(RoutineKind.Method, modifier is null ? null : (modifier[0] | 0x20) switch
		{
			'i' => MethodModifier.Instance,
			's' => MethodModifier.Static,
			_ => MethodModifier.Constructor,
		});
	}

	// ── §14 Data change statements ─────────────────────────────────────────────

	/// <summary>What an insert statement says after its table: the columns, the override, and the source.</summary>
	public sealed record InsertBody(SqlList<Identifier> Columns, OverrideKind? Override, InsertSource Source);

	public static IdentityRestart? RestartOf(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'c' ? IdentityRestart.Continue : IdentityRestart.Restart;
	}

	// ── §7 Query expressions ───────────────────────────────────────────────────

	/// <summary>What a table expression holds: its clauses, in the order written.</summary>
	public sealed record TableExpression(FromClause From, Expression? Where, GroupByClause? GroupBy, Expression? Having, WindowClause? Window);

	/// <summary>`SELECT`, its quantifier, its list, and its table expression.</summary>
	public static Query.Select Specified(string? quantifier, SqlList<SelectColumn> columns, TableExpression table)
	{
		// Without DISTINCT no duplicate is eliminated: ALL, which the standard leaves implicit.
		return new()
		{
			Quantifier = Quantifier(quantifier) ?? SetQuantifier.All,
			QuantifierOmitted = quantifier is null,
			Columns = columns,
			From = table.From,
			Where = table.Where,
			GroupBy = table.GroupBy,
			Having = table.Having,
			Window = table.Window,
		};
	}

	/// <summary>Names of one part each as qualified names, which the locking clause's OF holds; the empty list for none.</summary>
	public static SqlList<QualifiedName> Qualified(SqlList<Identifier>? names)
	{
		if (names is not { } list || list.Count == 0)
			return [];

		var qualified = new QualifiedName[list.Count];

		for (var at = 0; at < qualified.Length; at++)
			qualified[at] = new QualifiedName(list[at]);

		return SqlList.Own(qualified);
	}

	/// <summary>`TABLE t`, which is `SELECT * FROM t` and says so.</summary>
	public static Query.Select Tabled(QualifiedName name)
	{
		return new() { Columns = Everything(), From = new FromClause([new TableSource.Named(name)]), Table = true };
	}

	public static SqlList<SelectColumn> Everything()
	{
		return [new SelectColumn.All()];
	}

	/// <summary>What follows a select sublist's expression: a name and whether `AS` stood before it, or `AS` and the fields' names.</summary>
	public sealed record Fields(Identifier? Alias, bool AsKeyword, SqlList<Identifier>? Columns);

	public static bool RenamesFields(Fields? fields)
	{
		return fields?.Columns is not null;
	}

	/// <summary>A select sublist: a qualified asterisk where the expression ends in `.*` and no name follows, a derived column where one does.</summary>
	public static SelectColumn Selected(Expression value, Fields fields)
	{
		if (value is Expression.Wildcard { Kind: WildcardKind.Member } all && fields.Alias is null)
			return new SelectColumn.QualifiedAll(all.Target, fields.Columns);

		return new SelectColumn.ExpressionItem(value, fields.Alias, fields.AsKeyword);
	}

	/// <summary>A value of a table value constructor as the row it is: an explicit row's values, or a value alone.</summary>
	public static SqlList<RowValue> Rows(Expression first, Expression[]? rest)
	{
		var rows = new RowValue[(rest?.Length ?? 0) + 1];

		for (var at = 0; at < rows.Length; at++)
		{
			var value = at == 0 ? first : rest![at - 1];

			rows[at] = value is Expression.Row row ? new RowValue(row.Items, row.RowKeyword) : new RowValue([value]);
		}

		return SqlList.Own(rows);
	}

	/// <summary>
	/// A body and the clauses around it, which are the body's: of its whole result where it has set
	/// operations. The body has none of its own — a query with clauses is an operand only in brackets,
	/// where they are the bracketed query's.
	/// </summary>
	public static Query Expressed(Query body, WithClause? with, OrderByClause? order, Limit? offset, Limit? fetch)
	{
		if (with is null && order is null && offset is null && fetch is null)
			return body;

		return body with { With = with, OrderBy = Ascending(order), Limit = Limited(offset, fetch) };
	}

	/// <summary>`OFFSET` and `FETCH`, each read as a limit of its own, as one.</summary>
	static Limit? Limited(Limit? offset, Limit? fetch)
	{
		if (offset is null)
			return fetch;

		if (fetch is null)
			return offset;

		return offset with
		{
			Count = fetch.Count,
			Percent = fetch.Percent,
			WithTies = fetch.WithTies,
			FetchRowWord = fetch.FetchRowWord,
			Position = fetch.Position,
		};
	}

	/// <summary>A query in the brackets of a query primary: a node of its own, so that what is inside them is told from what follows.</summary>
	public static Query InBrackets(Query query)
	{
		return new Query.Parenthesized(query);
	}

	/// <summary>
	/// An operand and the operations after it, appended to the operations it has: the list is a left
	/// fold, so `A INTERSECT B UNION C` is one list. An operand in brackets has none outside them, so
	/// what is inside is never added to.
	/// </summary>
	public static Query Combined(Query first, SetOperation[]? rest)
	{
		if (rest is not { Length: > 0 })
			return first;

		if (first.SetOperations.Count == 0)
			return first with { SetOperations = SqlList.Own(rest) };

		var operations = first.SetOperations;

		// Appended, not copied: the fold hands every step the list of the one before (SqlList.Appended).
		foreach (var operation in rest)
			operations = operations.Appended(operation);

		return first with { SetOperations = operations };
	}

	/// <summary>One `UNION`, `EXCEPT` or `INTERSECT`, its quantifier and correspondence, and the operand after it.</summary>
	public static SetOperation Operation(string word, string? quantifier, CorrespondingClause? corresponding, Query operand)
	{
		var all = Quantifier(quantifier) == SetQuantifier.All;
		var kind = (word[0] | 0x20) switch
		{
			'u' => all ? SetOperator.UnionAll : SetOperator.Union,
			'e' => all ? SetOperator.ExceptAll : SetOperator.Except,
			_   => all ? SetOperator.IntersectAll : SetOperator.Intersect,
		};

		return new SetOperation(kind, operand) { Distinct = quantifier is not null && !all, Corresponding = corresponding };
	}

	/// <summary>A cursor specification: a query as a statement, and the updatability written after it.</summary>
	public static Statement.Select Cursor(Query query, LockingClause? locking)
	{
		return new Statement.Select { Query = locking is null ? query : query with { Locking = [locking] } };
	}

	public static RowWord RowWordOf(string word)
	{
		return word.Length == 3 ? RowWord.Row : RowWord.Rows;
	}

	/// <summary>A fetch first quantity and whether `PERCENT` followed it.</summary>
	public sealed record Quantity(Expression Value, bool Percent);

	public static Limit Fetched(string position, Quantity? quantity, string rows, string mode)
	{
		return new()
		{
			Position = (position[0] | 0x20) == 'f' ? FetchPosition.First : FetchPosition.Next,
			Count = quantity?.Value,
			Percent = quantity?.Percent ?? false,
			FetchRowWord = RowWordOf(rows),
			WithTies = (mode.TrimStart()[0] | 0x20) != 'o',
		};
	}

	/// <summary>A with list element's search clause and cycle clause, either or both.</summary>
	public sealed record SearchOrCycle(SearchClause? Search, CycleClause? Cycle);

	// ── §7.6 Table references ──────────────────────────────────────────────────

	/// <summary>A table source, and whether it is a joined table in brackets, which a sample clause after it ends.</summary>
	public sealed record Factor(TableSource Source, bool JoinedTable);

	/// <summary>A correlation name, a row pattern recognition clause with the output's name, or both.</summary>
	public sealed record Correlation(Alias? Alias, Recognition? Recognition);

	public sealed record Recognition(RowPatternClause Clause, Alias? Alias);

	/// <summary>A table source with its correlation name, and the recognition over it where one was written.</summary>
	public static Factor Correlate(TableSource source, Correlation? correlation)
	{
		if (correlation?.Alias is { } alias)
			source = source switch
			{
				TableSource.Named named         => named with { Alias = alias },
				TableSource.Subquery subquery   => subquery with { Alias = alias },
				TableSource.Unnest unnest       => unnest with { Alias = alias },
				TableSource.Function function   => function with { Alias = alias },
				TableSource.TableFunction table => table with { Alias = alias },
				TableSource.JsonTable json      => json with { Alias = alias },
				TableSource.DataChange change   => change with { Alias = alias },
				_                               => throw new ArgumentOutOfRangeException(nameof(source), source, "A table source that takes no correlation name."),
			};

		if (correlation?.Recognition is { } recognition)
			source = new TableSource.RowPatternRecognition(source, recognition.Clause, recognition.Alias);

		return new Factor(source, false);
	}

	/// <summary>The joins read after a factor, and the partitioning of the factor before the first.</summary>
	public sealed record Joins(SqlList<Expression>? Partition, SqlList<JoinStep>? Steps);

	/// <summary>One join: its type as written, whether it is natural, the table on its right with that table's partitioning, and its specification.</summary>
	public sealed record JoinStep(JoinKind? Kind, bool Natural, bool Outer, TableSource Right, JoinSpecification? Specification, SqlList<Expression>? RightPartition);

	/// <summary>A qualified or natural join from its join type's words.</summary>
	public static JoinStep Step(string? type, bool natural, TableSource right, JoinSpecification? specification, SqlList<Expression>? partition)
	{
		JoinKind? kind = type is null ? null : (type.TrimStart()[0] | 0x20) switch
		{
			'i' => JoinKind.Inner,
			'l' => JoinKind.Left,
			'r' => JoinKind.Right,
			_   => JoinKind.Full,
		};

		var outer = type is not null && type.IndexOf("OUTER", StringComparison.OrdinalIgnoreCase) >= 0;

		return new JoinStep(kind, natural, outer, right, specification, partition);
	}

	/// <summary>A factor and the joins after it, from the left.</summary>
	public static TableSource Joined(TableSource left, Joins joins)
	{
		if (joins.Steps is not { Count: > 0 } steps)
			return left;

		for (var at = 0; at < steps.Count; at++)
		{
			var step = steps[at];

			left = new TableSource.Join
			{
				Left           = left,
				Right          = step.Right,
				Kind           = step.Kind,
				Natural        = step.Natural,
				OuterKeyword   = step.Outer,
				Specification  = step.Specification,
				LeftPartition  = at == 0 ? joins.Partition : null,
				RightPartition = step.RightPartition,
			};
		}

		return left;
	}

	/// <summary>A qualified join's right side: a table and its partitioning, or the joins it goes on into.</summary>
	public sealed record JoinOperand(TableSource Source, SqlList<Expression>? Partition);

	public static JoinOperand Operand(TableSource factor, Joins tail)
	{
		return tail.Steps is { Count: > 0 }
			? new JoinOperand(Joined(factor, tail), null)
			: new JoinOperand(factor, tail.Partition);
	}

	/// <summary>A parenthesized joined table holds a join, or a joined table in brackets.</summary>
	public static bool JoinsOrJoined(Factor? factor, Joins? joins)
	{
		return (factor?.JoinedTable ?? false) || joins?.Steps is { Count: > 0 };
	}

	// ── §7.11 JSON table ───────────────────────────────────────────────────────

	public static JsonTableErrorBehavior? TableError(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'e' && (word[1] | 0x20) == 'r' ? JsonTableErrorBehavior.Error : JsonTableErrorBehavior.Empty;
	}

	/// <summary>
	/// What a part of a JSON table column said, and which kind of column only it belongs to: 0 either, 1 a
	/// regular column's, 2 a formatted one's.
	/// </summary>
	public sealed record ColumnPart(int Kind)
	{
		public JsonRepresentation?         Format          { get; init; }
		public JsonWrapperBehavior?        Wrapper         { get; init; }
		public JsonWrapperBehaviorSpelling WrapperSpelling { get; init; }
		public JsonQuotes?                 Quotes          { get; init; }
		public JsonValueBehavior? Value { get; init; }
		public JsonQueryBehavior? Query { get; init; }
	}

	/// <summary>
	/// What was said to happen on an empty result, where a behaviour and its <c>ON</c> are read once
	/// and the word after <c>ON</c> says which it was: <paramref name="first"/> where it said
	/// <c>EMPTY</c>, and nothing where it said <c>ERROR</c> or nothing was said.
	/// </summary>
	public static T? OnEmpty<T>(T? first, string? empty) where T : class
	{
		return empty is null ? null : first;
	}

	/// <summary>
	/// What was said to happen on an error: <paramref name="first"/> where it said <c>ERROR</c>, and
	/// the second behaviour where the first was said of an empty result.
	/// </summary>
	public static T? OnError<T>(T? first, string? empty, T? second) where T : class
	{
		return empty is null ? first : second;
	}

	public static int ColumnKinds(ColumnPart? format, ColumnPart? wrapper, ColumnPart? empty, ColumnPart? error)
	{
		return (format?.Kind ?? 0) | (wrapper?.Kind ?? 0) | (empty?.Kind ?? 0) | (error?.Kind ?? 0);
	}

	/// <summary>A regular column, or a formatted one where any part said so.</summary>
	public static JsonTableColumn TypedColumn(Identifier name, DataType type, ColumnPart format, string? path, ColumnPart wrapper, ColumnPart empty, ColumnPart error)
	{
		return ColumnKinds(format, wrapper, empty, error) == 2
			? new JsonTableColumn.Formatted(name, type, format.Format, path, wrapper.Wrapper, wrapper.Quotes, empty.Query, error.Query) { WrapperSpelling = wrapper.WrapperSpelling }
			: new JsonTableColumn.Regular(name, type, path, empty.Value, error.Value);
	}

	public static JsonTablePlan DefaultPlan(string? innerOuter, string? unionCross, bool unionCrossFirst)
	{
		return new JsonTablePlan.Default(
			innerOuter is null ? null : (innerOuter[0] | 0x20) == 'i' ? JsonTableDefaultInnerOuter.Inner : JsonTableDefaultInnerOuter.Outer,
			unionCross is null ? null : (unionCross[0] | 0x20) == 'u' ? JsonTableDefaultUnionCross.Union : JsonTableDefaultUnionCross.Cross,
			unionCrossFirst && innerOuter is not null);
	}

	/// <summary>What follows a plan primary: `OUTER` or `INNER` and a child (1), `UNION` or `CROSS` and siblings (2), or nothing.</summary>
	public sealed record PlanTail(int Kind, string? Word, JsonTablePlan[]? Plans);

	/// <summary>A parent is a name; a plan in brackets alone is no plan.</summary>
	public static bool PlanFits(JsonTablePlan? primary, PlanTail? tail)
	{
		return (tail?.Kind ?? 0) == 2 || primary is JsonTablePlan.Name;
	}

	public static JsonTablePlan Plan(JsonTablePlan primary, PlanTail tail)
	{
		return tail.Kind switch
		{
			1 => (tail.Word![0] | 0x20) == 'o'
				? new JsonTablePlan.Outer(((JsonTablePlan.Name)primary).Value, tail.Plans![0])
				: new JsonTablePlan.Inner(((JsonTablePlan.Name)primary).Value, tail.Plans![0]),
			2 => (tail.Word![0] | 0x20) == 'u'
				? new JsonTablePlan.Union(List(primary, tail.Plans))
				: new JsonTablePlan.Cross(List(primary, tail.Plans)),
			_ => primary,
		};
	}

	// ── Lists ──────────────────────────────────────────────────────────────────

	/// <summary>The first of a list and the rest of it, as one list in the order written.</summary>
	public static SqlList<T> List<T>(T first, T[]? rest)
	{
		if (rest is not { Length: > 0 })
			return [first];

		var all = new T[rest.Length + 1];

		all[0] = first;
		Array.Copy(rest, 0, all, 1, rest.Length);

		return SqlList.Own(all);
	}

	// ── §5.3 Literals ──────────────────────────────────────────────────────────

	/// <summary>A number as written, its sign in front where one was, and which of the numeric literals it is.</summary>
	public static LiteralValue NumericLiteral(string text)
	{
		var body = text.Length > 0 && (text[0] == '+' || text[0] == '-') ? text.Substring(1) : text;
		var kind =
			body.Length > 1 && body[0] == '0' && (body[1] | 0x20) == 'x' ? NumericLiteralKind.HexInteger :
			body.Length > 1 && body[0] == '0' && (body[1] | 0x20) == 'o' ? NumericLiteralKind.OctalInteger :
			body.Length > 1 && body[0] == '0' && (body[1] | 0x20) == 'b' ? NumericLiteralKind.BinaryInteger :
			body.IndexOf('e') >= 0 || body.IndexOf('E') >= 0 ? NumericLiteralKind.Approximate :
			body.IndexOf('.') >= 0 ? NumericLiteralKind.Decimal :
			NumericLiteralKind.DecimalInteger;

		return new LiteralValue.Numeric(text, kind);
	}

	/// <summary>An introduced literal, once its character set has been read in front of it.</summary>
	/// <remarks>
	/// The character set and the literal are captured where they were written, so a period or a
	/// quote inside a delimited name in the introducer is part of that name and nothing else:
	/// <c>_u&amp;".s".x'a'</c> names a set of two parts, and <c>_u&amp;"'s".x'a'</c> a literal that
	/// begins at the quote after the name. Searching the text for the first period or the first
	/// quote answered otherwise, which is what reading the parts is for.
	/// </remarks>
	public static LiteralValue IntroducedIn(CharacterSetName characterSet, LiteralValue body)
	{
		return body is LiteralValue.String written ? written with { CharacterSet = characterSet } : body;
	}

	/// <summary>The literal after an introducer, <c>'a'</c> or <c>U&amp;'a'</c>, and a Unicode literal's escape specifier.</summary>
	public static LiteralValue IntroducedString(string written, string? escape)
	{
		return String(written, escape is { Length: > 0 } specified ? specified[specified.IndexOf('\'') + 1] : null, null);
	}

	/// <summary>
	/// A character string literal of any kind as its token holds it: SQL-92's introducer, <c>_latin1'a'</c>, read into its
	/// character set; the parts from the letter or the first quote to the last quote, read into the value; and a Unicode
	/// literal's escape specifier, which ends the token where one was written.
	/// </summary>
	public static LiteralValue StringLiteral(string text)
	{
		CharacterSetName? characterSet = null;

		var start = 0;
		var end   = text.Length;

		if (text[0] == '_')
		{
			start        = text.IndexOf('\'');
			characterSet = CharacterSet(text.Substring(1, start - 1));
		}

		var escaped = text.Length > DefaultEscape.Length && text.EndsWith(DefaultEscape, StringComparison.OrdinalIgnoreCase) && (text[start] | 0x20) == 'u';

		if (escaped)
			end -= DefaultEscape.Length;

		return String(start == 0 && end == text.Length ? text : text.Substring(start, end - start), escaped ? '\\' : null, characterSet);
	}

	static LiteralValue String(string written, char? escape, CharacterSetName? characterSet)
	{
		var value = QuotedText.String(SqlDialect.StandardSql, written, escape, out var national, out var plain)
			?? throw new ArgumentException($"`{RefusalText.Quoted(written)}` is no string the standard reads.", nameof(written));

		return new LiteralValue.String(value, national, characterSet) { Spelling = QuotedText.Spelling(written, plain, escape) };
	}

	/// <summary>
	/// Whether a Unicode string literal's escapes name characters: none names zero, a surrogate or a code point past the
	/// last, which no character string holds.
	/// </summary>
	public static bool Reads(string text)
	{
		var end = text.EndsWith(DefaultEscape, StringComparison.OrdinalIgnoreCase) ? text.Length - DefaultEscape.Length : text.Length;

		return QuotedText.String(SqlDialect.StandardSql, text.Substring(0, end), null, out _, out _) is not null;
	}

	/// <summary>
	/// The one escape specifier the BNF reads, a part of the token with nothing inside it: the Syntax
	/// Rules choose another character, and a separator ends the token.
	/// </summary>
	const string DefaultEscape = "UESCAPE'\\'";

	/// <summary>A binary string literal: its hex digits in capitals, and how it was written where that is not <c>X'…'</c> and capitals.</summary>
	public static LiteralValue BinaryLiteral(string text)
	{
		var digits = QuotedText.Binary(SqlDialect.StandardSql, text, out var plain)
			?? throw new ArgumentException($"`{RefusalText.Quoted(text)}` is no binary string the standard reads.", nameof(text));

		return new LiteralValue.Binary(digits) { Spelling = QuotedText.Spelling(text, plain) };
	}

	/// <summary>SQL-92's bit string literal, <c>B'0101'</c>: its bits, and how it was written where the letter is small.</summary>
	public static LiteralValue BitStringLiteral(string text)
	{
		var bits = QuotedText.Bits(SqlDialect.StandardSql, text, out _, out var plain)
			?? throw new ArgumentException($"`{RefusalText.Quoted(text)}` is no bit string SQL-92 reads.", nameof(text));

		return new LiteralValue.BitString(bits) { Spelling = QuotedText.Spelling(text, plain) };
	}

	/// <summary>A date, a time or a timestamp: the value of the string in its token, from its first quote.</summary>
	public static LiteralValue DateTimeLiteral(DateTimeLiteralKind kind, string token)
	{
		return new LiteralValue.DateTime(kind, Constant(token));
	}

	/// <summary>An interval: the value of the string in its token, from its first quote, its qualifier and its sign.</summary>
	public static LiteralValue IntervalLiteral(string token, IntervalQualifier qualifier, UnaryOperator? sign)
	{
		return new LiteralValue.Interval(Constant(token), qualifier, sign);
	}

	/// <summary>The value of the string a typed literal's token holds after its key word, from its first quote.</summary>
	static string Constant(string token)
	{
		var quoted = token.Substring(token.IndexOf('\''));

		return QuotedText.Typed(SqlDialect.StandardSql, quoted, out _)
			?? throw new ArgumentException($"`{RefusalText.Quoted(token)}` holds no string the standard reads.", nameof(token));
	}

	public static LiteralValue BooleanLiteral(string word)
	{
		return new LiteralValue.Boolean((word[0] | 0x20) switch
		{
			't' => Ast.BooleanLiteral.True,
			'f' => Ast.BooleanLiteral.False,
			_ => Ast.BooleanLiteral.Unknown,
		});
	}

	public static UnaryOperator? SignOf(string? sign)
	{
		return sign switch
		{
			"+" => UnaryOperator.Plus,
			"-" => UnaryOperator.Minus,
			_ => null,
		};
	}

	/// <summary>A character set's name as an introducer writes it, the dots between its parts.</summary>
	static CharacterSetName CharacterSet(string dotted)
	{
		var parts = dotted.Split('.');
		var names = new Identifier[parts.Length];

		for (var at = 0; at < parts.Length; at++)
			names[at] = new Identifier(parts[at], parts[at].Length > 0 && parts[at][0] == '"' ? IdentifierStyle.Delimited : IdentifierStyle.Regular);

		return new CharacterSetName(new QualifiedName(SqlList.Own(names)));
	}

	// ── Numbers inside a production ────────────────────────────────────────────

	/// <summary>
	/// An unsigned integer as the BNF writes one — in any radix, with underscores — or null. Asked only
	/// where <see cref="Fits(string?)"/> was asked first: a record holds the number as an <c>int</c>, and the
	/// grammar refuses one that does not fit rather than cut it to what does.
	/// </summary>
	public static int? Integer(string? text)
	{
		if (text is null)
			return null;

		if (TryLong(text, out var value) && value <= int.MaxValue)
			return (int)value;

		throw new ArgumentOutOfRangeException(nameof(text), text, "A number the grammar refuses before a record takes it.");
	}

	/// <summary>Whether a number written where a record holds an <c>int</c> fits one; nothing written fits.</summary>
	public static bool Fits(string? text)
	{
		return text is null || TryLong(text, out var value) && value <= int.MaxValue;
	}

	/// <summary>Whether a number written where a record holds a <c>long</c> fits one; nothing written fits.</summary>
	public static bool FitsLong(string? text)
	{
		return text is null || TryLong(text, out _);
	}

	/// <summary>Whether a length written as one token with its multiplier, `2K`, fits a <c>long</c>.</summary>
	public static bool FitsSize(string? token)
	{
		return token is null || TryLong(token.Substring(0, token.Length - 1), out _);
	}

	static long Long(string text)
	{
		if (TryLong(text, out var value))
			return value;

		throw new ArgumentOutOfRangeException(nameof(text), text, "A number the grammar refuses before a record takes it.");
	}

	/// <summary>
	/// The value of an unsigned integer in any of the BNF's radixes, its underscores skipped, or false
	/// where it is beyond a <c>long</c>. The digits are the radix's own: the lexical rules let no other through.
	/// </summary>
	static bool TryLong(string text, out long value)
	{
		var radix = 10;
		var at    = 0;

		if (text.Length > 2 && text[0] == '0')
		{
			switch (text[1] | 0x20)
			{
				case 'x': radix = 16; at = 2; break;
				case 'o': radix = 8;  at = 2; break;
				case 'b': radix = 2;  at = 2; break;
			}
		}

		value = 0;

		for (; at < text.Length; at++)
		{
			var ch = text[at];

			if (ch == '_')
				continue;

			var digit = ch <= '9' ? ch - '0' : (ch | 0x20) - 'a' + 10;

			if (value > (long.MaxValue - digit) / radix)
				return false;

			value = value * radix + digit;
		}

		return true;
	}

	// ── §10.1 Interval qualifier ───────────────────────────────────────────────

	public static DateTimeField Field(string word)
	{
		return word.ToUpperInvariant() switch
		{
			"YEAR" => DateTimeField.Year,
			"MONTH" => DateTimeField.Month,
			"DAY" => DateTimeField.Day,
			"HOUR" => DateTimeField.Hour,
			"MINUTE" => DateTimeField.Minute,
			_ => DateTimeField.Second,
		};
	}

	/// <summary>A start field and an end field: the start's precision, and the end's fractional one.</summary>
	public static IntervalQualifier Qualifier(IntervalQualifier start, IntervalQualifier end)
	{
		return new(start.Start, start.LeadingPrecision, end.Start, end.FractionalPrecision);
	}

	// ── §6.1 Data types ────────────────────────────────────────────────────────

	/// <summary>A collection type's suffix: `ARRAY` with its cardinality and its brackets, or `MULTISET`.</summary>
	public readonly record struct Suffix(bool Multiset, int? Cardinality, bool Trigraphs);

	public static Suffix ArraySuffix(string? bracket, string? cardinality)
	{
		return new(false, Integer(cardinality), bracket == "??(");
	}

	public static Suffix MultisetSuffix()
	{
		return new(true, null, false);
	}

	/// <summary>A type and the collection suffixes after it, each wrapping what stands before it.</summary>
	public static DataType Collected(DataType type, Suffix[]? suffixes)
	{
		foreach (var suffix in suffixes ?? [])
			type = suffix.Multiset ? new DataType.Multiset(type) : new DataType.Array(type, suffix.Cardinality, suffix.Trigraphs);

		return type;
	}

	/// <summary>A length as a character string type writes it: a number or a large object's size, and its units.</summary>
	public readonly record struct Length(int? Characters, LargeObjectSize? LargeObject, LengthUnit? Unit);

	public static Length LengthOf(string number, string? units)
	{
		return new(Integer(number), null, Units(units));
	}

	public static Length LengthOf(LargeObjectSize size, string? units)
	{
		return new(null, size, Units(units));
	}

	/// <summary>A length written as one token with its multiplier: `2K` is two and a `K`.</summary>
	public static LargeObjectSize Size(string token)
	{
		return new(Long(token.Substring(0, token.Length - 1)), token[token.Length - 1]);
	}

	public static LargeObjectSize Size(string number, string? multiplier)
	{
		return new(Long(number), multiplier is null ? null : multiplier[0]);
	}

	static LengthUnit? Units(string? units)
	{
		return units is null ? null : (units[0] | 0x20) == 'c' ? LengthUnit.Characters : LengthUnit.Octets;
	}

	/// <summary>A character string type by its spelling — the words written, one space between them — and its length.</summary>
	public static DataType Character(string spelling, Length? length)
	{
		var (kind, written) = string.Join(" ", spelling.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) switch
		{
			"CHARACTER"                       => (CharacterTypeKind.Character,                    CharacterTypeSpelling.Character),
			"CHAR"                            => (CharacterTypeKind.Character,                    CharacterTypeSpelling.Char),
			"CHARACTER VARYING"               => (CharacterTypeKind.CharacterVarying,             CharacterTypeSpelling.Character),
			"CHAR VARYING"                    => (CharacterTypeKind.CharacterVarying,             CharacterTypeSpelling.Char),
			"VARCHAR"                         => (CharacterTypeKind.CharacterVarying,             CharacterTypeSpelling.Varchar),
			"CHARACTER LARGE OBJECT"          => (CharacterTypeKind.CharacterLargeObject,         CharacterTypeSpelling.Character),
			"CHAR LARGE OBJECT"               => (CharacterTypeKind.CharacterLargeObject,         CharacterTypeSpelling.Char),
			"CLOB"                            => (CharacterTypeKind.CharacterLargeObject,         CharacterTypeSpelling.Clob),
			"NATIONAL CHARACTER"              => (CharacterTypeKind.NationalCharacter,            CharacterTypeSpelling.Character),
			"NATIONAL CHAR"                   => (CharacterTypeKind.NationalCharacter,            CharacterTypeSpelling.Char),
			"NCHAR"                           => (CharacterTypeKind.NationalCharacter,            CharacterTypeSpelling.Nchar),
			"NATIONAL CHARACTER VARYING"      => (CharacterTypeKind.NationalCharacterVarying,     CharacterTypeSpelling.Character),
			"NATIONAL CHAR VARYING"           => (CharacterTypeKind.NationalCharacterVarying,     CharacterTypeSpelling.Char),
			"NCHAR VARYING"                   => (CharacterTypeKind.NationalCharacterVarying,     CharacterTypeSpelling.Nchar),
			"NATIONAL CHARACTER LARGE OBJECT" => (CharacterTypeKind.NationalCharacterLargeObject, CharacterTypeSpelling.Character),
			"NCHAR LARGE OBJECT"              => (CharacterTypeKind.NationalCharacterLargeObject, CharacterTypeSpelling.Nchar),
			_                                 => (CharacterTypeKind.NationalCharacterLargeObject, CharacterTypeSpelling.Nclob),
		};

		return new DataType.Character(kind, length?.Characters, length?.Unit, LargeObject: length?.LargeObject) { KindSpelling = written };
	}

	/// <summary>A character string type with the character set and the collation written after it.</summary>
	public static DataType Characters(DataType type, CharacterSetName? characterSet, CollationName? collation)
	{
		return characterSet is null && collation is null ? type : ((DataType.Character)type) with { CharacterSet = characterSet, Collation = collation };
	}

	public static DataType Binary(string spelling, string? length, LargeObjectSize? size)
	{
		var (kind, written) = spelling switch
		{
			"BINARY"              => (BinaryTypeKind.Binary,            BinaryTypeSpelling.Binary),
			"BINARY VARYING"      => (BinaryTypeKind.BinaryVarying,     BinaryTypeSpelling.Binary),
			"VARBINARY"           => (BinaryTypeKind.BinaryVarying,     BinaryTypeSpelling.Varbinary),
			"BINARY LARGE OBJECT" => (BinaryTypeKind.BinaryLargeObject, BinaryTypeSpelling.Binary),
			_                     => (BinaryTypeKind.BinaryLargeObject, BinaryTypeSpelling.Blob),
		};

		return new DataType.Binary(kind, Integer(length), size) { KindSpelling = written };
	}

	public static DataType NumericType(string spelling, string? precision, string? scale)
	{
		var (kind, written) = spelling.ToUpperInvariant() switch
		{
			"NUMERIC"          => (NumericTypeKind.Numeric,         NumericTypeSpelling.Name),
			"DECIMAL"          => (NumericTypeKind.Decimal,         NumericTypeSpelling.Name),
			"DEC"              => (NumericTypeKind.Decimal,         NumericTypeSpelling.Dec),
			"SMALLINT"         => (NumericTypeKind.SmallInt,        NumericTypeSpelling.Name),
			"INTEGER"          => (NumericTypeKind.Integer,         NumericTypeSpelling.Name),
			"INT"              => (NumericTypeKind.Integer,         NumericTypeSpelling.Int),
			"BIGINT"           => (NumericTypeKind.BigInt,          NumericTypeSpelling.Name),
			"FLOAT"            => (NumericTypeKind.Float,           NumericTypeSpelling.Name),
			"REAL"             => (NumericTypeKind.Real,            NumericTypeSpelling.Name),
			"DOUBLE PRECISION" => (NumericTypeKind.DoublePrecision, NumericTypeSpelling.Name),
			_                  => (NumericTypeKind.DecFloat,        NumericTypeSpelling.Name),
		};

		return new DataType.Numeric(kind, Integer(precision), Integer(scale)) { KindSpelling = written };
	}

	public static DataType DateTime(string word, string? precision, string? zone)
	{
		return new DataType.DateTime(
			(word.Length > 4 ? DateTimeTypeKind.Timestamp : DateTimeTypeKind.Time),
			Integer(precision),
			zone is null ? null : (zone.Length > 4 ? TimeZoneMode.Without : TimeZoneMode.With));
	}

	// ── SQL-92 (SqlStandard92.gram) ────────────────────────────────────────────
	//
	// What Sql92Parser's grammar is written differently from this one for, brought to the shape this
	// grammar builds: the same text is the same tree whichever of the two read it. None of these throws: what
	// the tree cannot hold, the grammar refuses before it gets here.

	/// <summary>`+`, `-`, `||`, `*` or `/` between two values.</summary>
	public static Expression Arithmetic(Expression left, string op, Expression right)
	{
		var binary = op switch
		{
			"+"  => BinaryOperator.Add,
			"-"  => BinaryOperator.Subtract,
			"*"  => BinaryOperator.Multiply,
			"/"  => BinaryOperator.Divide,
			_    => BinaryOperator.Concatenate,
		};

		return new Expression.Binary(left, binary, right);
	}

	/// <summary>
	/// A value in brackets. Brackets around nothing but a subquery are the subquery's own, around its
	/// query: <c>((SELECT a FROM t))</c> is a subquery of a bracketed query, as <see cref="WrapsQuery"/>
	/// has it read here.
	/// </summary>
	public static Expression Parenthesized(Expression value)
	{
		return value is Expression.Subquery subquery
			? new Expression.Subquery(new Query.Parenthesized(subquery.Query))
			: new Expression.Parenthesized(value);
	}

	/// <summary>
	/// A predicate read as a tail, its left operand left empty, with the row it follows put in: SQL-92's
	/// predicates other than the comparisons, which <c>Predicate</c> builds whole (<see cref="Compared(Expression, string, string?, Query?, Expression?)"/>).
	/// </summary>
	public static Expression Predicated(Expression left, Expression tail)
	{
		return tail switch
		{
			Expression.Between b  => b with { Value = left },
			Expression.In i       => i with { Value = left },
			Expression.Like l     => l with { Value = left },
			Expression.IsNull n   => n with { Value = left },
			Expression.Match m    => m with { Value = left },
			Expression.Overlaps o => o with { Left = left },
			_ => throw new ArgumentOutOfRangeException(nameof(tail), tail, "A predicate this method cannot complete."),
		};
	}

	/// <summary>A SQL-92 predicate with `NOT` in it, where it was written: BETWEEN, IN and LIKE take one.</summary>
	public static Expression Negated(Expression predicate, bool not)
	{
		return !not ? predicate : predicate switch
		{
			Expression.Between b => b with { Not = true },
			Expression.In i      => i with { Not = true },
			Expression.Like l    => l with { Not = true },
			_ => throw new ArgumentOutOfRangeException(nameof(predicate), predicate, "A predicate that takes no NOT."),
		};
	}

	/// <summary>
	/// A qualified name from the text it was read from: its parts, each a regular name or a delimited one with
	/// its quotes, and the periods between them, with whatever spacing and comments the grammar's trivia let
	/// stand there skipped.
	/// </summary>
	/// <remarks>
	/// For a text the grammar read as <c>NameWord &amp; ('.' &amp; NameWord)*</c>, so every part is there and well
	/// formed; on any other text it still answers, with what it found, rather than throw.
	/// </remarks>
	public static QualifiedName NameOf(string text)
	{
		var parts = new List<Identifier>(2);
		var at    = 0;

		while (at < text.Length)
		{
			var c = text[at];

			if (c == '-' && at + 1 < text.Length && text[at + 1] == '-')
			{
				var end = text.IndexOfAny(['\r', '\n'], at);

				at = end < 0 ? text.Length : end;
			}
			else if (c == '/' && at + 1 < text.Length && text[at + 1] == '*')
			{
				var end = text.IndexOf("*/", at + 2, StringComparison.Ordinal);

				at = end < 0 ? text.Length : end + 2;
			}
			else if (c == '"')
			{
				var end = at + 1;

				while (end < text.Length && (text[end] != '"' || end + 1 < text.Length && text[end + 1] == '"'))
					end += text[end] == '"' ? 2 : 1;

				end = Math.Min(end + 1, text.Length);
				parts.Add(new Identifier(text.Substring(at, end - at), IdentifierStyle.Delimited));
				at = end;
			}
			else if (char.IsLetterOrDigit(c) || c == '_' || char.IsSurrogate(c))
			{
				var end = at + 1;

				while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_' || char.IsSurrogate(text[end])))
					end++;

				parts.Add(new Identifier(text.Substring(at, end - at)));
				at = end;
			}
			else
				at++;
		}

		return parts.Count == 1 ? new QualifiedName(parts[0]) : new QualifiedName(parts[0], parts.GetRange(1, parts.Count - 1).ToArray());
	}

	/// <summary>A select sublist's expression with no name after it.</summary>
	public static readonly Fields Unnamed = new(null, false, null);

	/// <summary>
	/// Whether a name was written with `AS` before it: the text read for the two is longer than the name.
	/// </summary>
	/// <remarks>
	/// Read off the text rather than captured as the key word: captured on its own, the optional `AS` is
	/// named among what was expected where a reading after the name is refused, and the refusals of this
	/// grammar are held to what they were.
	/// </remarks>
	public static bool Worded(string text, Identifier name)
	{
		return text.Length > name.Text.Length;
	}

	/// <summary>What a typed literal holds after its key word: its string, from the first quote on.</summary>
	public static string Quoted(string token)
	{
		return token.Substring(token.IndexOf('\''));
	}

	/// <summary>
	/// Whether digits name a number the tree holds as an <see cref="int"/>: a length, a precision or a scale. Asked
	/// by a guard, which may ask before the capture is bound; nothing bound fits.
	/// </summary>
	public static bool FitsInt(string? digits)
	{
		return digits is not null && int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);
	}

	/// <summary>A character string type from the words written for it, and its length.</summary>
	public static DataType CharacterType(string words, string? length)
	{
		return Character(Words(words), length is null ? null : LengthOf(length, null));
	}

	/// <summary>
	/// The words of a text read as one capture, a space between each: what stood between them, comments
	/// included, taken out.
	/// </summary>
	/// <remarks>
	/// A type's words are captured as one text rather than one by one: an optional word captured on its
	/// own, such as `VARYING`, is named among what was expected where a reading after it is refused, and
	/// the refusals of this grammar are held to what they were. A comment is `--` to the end of the line —
	/// a carriage return or a line feed — or `/*` to the first `*/`, as the grammar's trivia has them.
	/// </remarks>
	public static string Words(string text)
	{
		var words = new System.Text.StringBuilder(text.Length);
		var at    = 0;

		while (at < text.Length)
		{
			if (text[at] == '-' && at + 1 < text.Length && text[at + 1] == '-')
			{
				var end = text.IndexOfAny(['\r', '\n'], at);

				at = end < 0 ? text.Length : end;
				words.Append(' ');
			}
			else if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '*')
			{
				var end = text.IndexOf("*/", at + 2, StringComparison.Ordinal);

				at = end < 0 ? text.Length : end + 2;
				words.Append(' ');
			}
			else
			{
				words.Append(text[at]);
				at++;
			}
		}

		return string.Join(" ", words.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
	}

	/// <summary>
	/// The sign a text read as one capture begins with, where it begins with one: captured on its own, an
	/// optional sign is named among what was expected, as an optional word is (<see cref="Words"/>).
	/// </summary>
	public static UnaryOperator? LeadingSign(string text)
	{
		return text.Length > 0 ? SignOf(text.Substring(0, 1)) : null;
	}

	/// <summary>`BIT` or `BIT VARYING` from the words written for it, and its length (SQL-92's own type).</summary>
	public static DataType BitString(string words, string? length)
	{
		var kind = Words(words).EndsWith("VARYING", StringComparison.OrdinalIgnoreCase) ? BitStringTypeKind.BitVarying : BitStringTypeKind.Bit;

		return new DataType.BitString(kind, Integer(length));
	}

	/// <summary>A qualified or natural join: its type's words, whether it is natural, and its condition or its columns.</summary>
	public static TableSource Joined(TableSource left, string? type, bool natural, TableSource right, Expression? on, SqlList<Identifier>? columns)
	{
		JoinSpecification? specification = on is not null ? new JoinSpecification.On(on) : columns is { } named ? new JoinSpecification.Using(named) : null;

		var step = Step(type, natural, right, specification, null);

		return new TableSource.Join
		{
			Left          = left,
			Right         = step.Right,
			Kind          = step.Kind,
			Natural       = step.Natural,
			OuterKeyword  = step.Outer,
			Specification = step.Specification,
		};
	}
}
