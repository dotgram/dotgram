using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

using DotGram.Sql.Ast;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// Every property of a node that could record a written form is either marked <c>[Spelling]</c> or listed here as
/// meaning, with the reason: a flag, a nullable flag, an enum, or a property named as a word (<c>*Keyword</c>,
/// <c>*Word</c>, <c>*Omitted</c>, <c>*Written</c>, <c>*Form</c>, <c>*Spelling</c>, <c>As*</c>). A property added later
/// that matches and is neither fails here, so whoever adds it decides which it is.
/// </summary>
/// <remarks>
/// The properties are found by reflection over the node types and named by the type that declares them, so two records
/// of one name in different families (<c>Expression.Array</c>, <c>DataType.Array</c>) are two entries. An enum-typed
/// property is meaning where its enum is listed in <see cref="MeaningEnums"/>, whose every member names a meaning of its
/// own. An enum that is not wholly meaning — a default written against left out, synonyms inside one kind, a form that
/// depends on the dialect — is not listed by type: each property of it is listed by itself in <see cref="Listed"/>, so
/// a new property of such an enum is found here too.
/// </remarks>
public sealed class SpellingCensusTests
{
	[Fact]
	public void Every_property_that_looks_like_a_spelling_is_one_or_is_listed_as_meaning()
	{
		var nodes    = typeof(Statement).Assembly.GetTypes().Where(static type => type.Namespace == typeof(Statement).Namespace && (type.IsPublic || type.IsNestedPublic) && typeof(ISqlSpan).IsAssignableFrom(type)).ToList();
		var unlisted = Unlisted(nodes);

		Assert.True(nodes.Count > 100, $"{nodes.Count} node types scanned");

		Assert.True(
			unlisted.Count == 0,
			"These properties look like spellings and are neither marked [Spelling] nor listed as meaning; mark each, or add it with its reason:\n"
				+ string.Join("\n", unlisted.Select(Entry)));
	}

	[Fact]
	public void A_listed_property_still_exists_and_is_not_marked()
	{
		foreach (var ((type, name), _) in Listed)
		{
			var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

			Assert.True(property is not null, $"{type.Name}.{name} is listed and does not exist");
			Assert.False(property!.IsDefined(typeof(SpellingAttribute), true), $"{type.Name}.{name} is listed as meaning and marked [Spelling]");
		}
	}

	/// <summary>The check finds a flag added to a node and left unmarked.</summary>
	[Fact]
	public void A_new_unmarked_flag_is_found()
	{
		var found = Unlisted([typeof(Planted)]);

		Assert.Equal(["CommaWritten", "Direction", "Twice"], found.Select(static one => one.Name).Order(StringComparer.Ordinal));
	}

	/// <summary>
	/// A node as a later change might add it: a spelling not marked, a flag of meaning not listed, and a new property of
	/// an enum whose default can be written or left out; a property of an enum that is wholly meaning passes.
	/// </summary>
	sealed record Planted(bool Twice) : ISqlNode
	{
		public bool CommaWritten { get; init; }

		public SortDirection? Direction { get; init; }

		public ComparisonOperator Operator { get; init; }

		[Spelling] public bool Marked { get => _marked.Value; init => _marked = new(value); }

		SqlSpelling<bool> _marked;

		public SqlSpan Span => default;

		public void Locate(int at, int length)
		{
		}
	}

	/// <summary>The properties of the types given that look like spellings and are neither marked nor listed.</summary>
	static List<PropertyInfo> Unlisted(IEnumerable<Type> types)
	{
		var found = new List<PropertyInfo>();

		foreach (var type in types.Where(static type => typeof(ISqlSpan).IsAssignableFrom(type)))
		{
			foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
			{
				if (!property.CanWrite || property.GetIndexParameters().Length > 0 || property.IsDefined(typeof(SpellingAttribute), true))
					continue;

				var held = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

				if (held != typeof(bool) && !held.IsEnum && !Worded.IsMatch(property.Name))
					continue;

				if (held.IsEnum && MeaningEnums.ContainsKey(held))
					continue;

				if (!Listed.ContainsKey((type, property.Name)))
					found.Add(property);
			}
		}

		return found;
	}

	/// <summary>A line to add to <see cref="Listed"/>, with the reason left to write.</summary>
	static string Entry(PropertyInfo property)
	{
		var type = Named(property.DeclaringType!);

		return $"[(typeof({type}), nameof({type}.{property.Name}))] = \"…\",";
	}

	static string Named(Type type)
	{
		return type.DeclaringType is { } outer ? Named(outer) + "." + type.Name : type.Name;
	}

	static readonly Regex Worded = new("(Keyword|Word|Omitted|Written|Form|Spelling)$|^As([A-Z]|$)", RegexOptions.CultureInvariant);

	/// <summary>Enums whose properties are meaning, each with why.</summary>
	static readonly Dictionary<Type, string> MeaningEnums = new()
	{
		[typeof(AddOrDrop)] = "each member is its own meaning",
		[typeof(AllInformationQualifier)] = "each member is its own meaning",
		[typeof(AlterRoutineBehavior)] = "each member is its own meaning",
		[typeof(AssemblyPermissionSet)] = "each member is its own meaning",
		[typeof(AssignmentOperator)] = "each member is its own meaning",
		[typeof(AttachKind)] = "each member is its own meaning",
		[typeof(AvailabilityPermission)] = "each member is its own meaning",
		[typeof(BinaryOperator)] = "each member is its own meaning",
		[typeof(BinaryTypeKind)] = "each member is its own kind; the words written are its spelling property",
		[typeof(BitStringTypeKind)] = "each member is its own meaning",
		[typeof(BlockOperation)] = "each member is its own meaning",
		[typeof(BooleanLiteral)] = "each member is its own meaning",
		[typeof(CharacterLengthUnits)] = "each member is its own meaning",
		[typeof(CharacterTypeKind)] = "each member is its own kind; the words written are its spelling property",
		[typeof(CollectionKind)] = "each member is its own meaning",
		[typeof(ColumnNullability)] = "each member is its own meaning",
		[typeof(ColumnPropertyKind)] = "each member is its own meaning",
		[typeof(ComparisonOperator)] = "each member is its own meaning",
		[typeof(ConditionInformationItemName)] = "each member is its own meaning",
		[typeof(ConstraintCheck)] = "each member is its own meaning",
		[typeof(ConstraintTiming)] = "each member is its own meaning",
		[typeof(ContractSender)] = "each member is its own meaning",
		[typeof(CopyDirection)] = "each member is its own meaning",
		[typeof(CurrentValue)] = "each member is its own meaning",
		[typeof(CursorConcurrency)] = "each member is its own meaning",
		[typeof(CursorScope)] = "each member is its own meaning",
		[typeof(CursorScrollability)] = "each member is its own meaning",
		[typeof(CursorType)] = "each member is its own meaning",
		[typeof(DatabaseContainment)] = "each member is its own meaning",
		[typeof(DatabaseKeyAlgorithm)] = "each member is its own meaning",
		[typeof(DatePartKind)] = "each member is its own meaning",
		[typeof(DateTimeField)] = "each member is its own meaning",
		[typeof(DateTimeLiteralKind)] = "each member is its own meaning",
		[typeof(DateTimeTypeKind)] = "each member is its own meaning",
		[typeof(DefinitionVerb)] = "each member is its own meaning",
		[typeof(DescriptorItem)] = "each member is its own meaning",
		[typeof(DeviceKind)] = "each member is its own meaning",
		[typeof(DiscardTarget)] = "each member is its own meaning",
		[typeof(EmbeddedStaticMode)] = "each member is its own meaning",
		[typeof(EventJoin)] = "each member is its own meaning",
		[typeof(EventScope)] = "each member is its own meaning",
		[typeof(EventSessionState)] = "each member is its own meaning",
		[typeof(ExecutionContextKind)] = "each member is its own meaning",
		[typeof(ExternalPlatform)] = "each member is its own meaning",
		[typeof(ExternalSecurity)] = "each member is its own meaning",
		[typeof(ExtractField)] = "each member is its own meaning",
		[typeof(FetchOrientationKind)] = "each member is its own kind; the words written are its spelling property",
		[typeof(FileGroupAutoGrow)] = "each member is its own meaning",
		[typeof(FileGroupContents)] = "each member is its own meaning",
		[typeof(FileGroupUpdatability)] = "each member is its own meaning",
		[typeof(ForDirectiveKind)] = "each member is its own meaning",
		[typeof(FromFirstOrLast)] = "each member is its own meaning",
		[typeof(FullTextPredicateKind)] = "each member is its own meaning",
		[typeof(GeneratedAlwaysKind)] = "each member is its own meaning",
		[typeof(GenerationStorage)] = "each member is its own meaning",
		[typeof(Grantor)] = "each member is its own meaning",
		[typeof(GraphDirection)] = "each member is its own meaning",
		[typeof(GroupByWith)] = "each member is its own meaning",
		[typeof(IdentityGeneration)] = "each member is its own meaning",
		[typeof(IndexClustering)] = "each member is its own meaning",
		[typeof(IndexStorage)] = "each member is its own meaning",
		[typeof(IsolationLevel)] = "each member is its own meaning",
		[typeof(JoinHint)] = "each member is its own meaning",
		[typeof(JoinKind)] = "each member is its own meaning",
		[typeof(JsonEncoding)] = "each member is its own meaning",
		[typeof(JsonMethodKind)] = "each member is its own meaning",
		[typeof(JsonMode)] = "each member is its own meaning",
		[typeof(JsonPathBinaryOperator)] = "each member is its own meaning",
		[typeof(JsonPathComparisonOperator)] = "each member is its own kind; the words written are its spelling property",
		[typeof(JsonPathLiteralKind)] = "each member is its own meaning",
		[typeof(JsonPathUnaryOperator)] = "each member is its own meaning",
		[typeof(JsonPathVariableKind)] = "each member is its own meaning",
		[typeof(JsonPredicateType)] = "each member is its own meaning",
		[typeof(JsonTableDefaultInnerOuter)] = "each member is its own meaning",
		[typeof(JsonTableDefaultUnionCross)] = "each member is its own meaning",
		[typeof(JsonTableErrorBehavior)] = "each member is its own meaning",
		[typeof(KeyPlaceKind)] = "each member is its own meaning",
		[typeof(KillOption)] = "each member is its own meaning",
		[typeof(LengthFunction)] = "each member is its own kind; the words written are its spelling property",
		[typeof(LengthUnit)] = "each member is its own meaning",
		[typeof(LikeKind)] = "each member is its own meaning",
		[typeof(LockMode)] = "each member is its own meaning",
		[typeof(LockWait)] = "each member is its own meaning",
		[typeof(LockingMode)] = "each member is its own meaning",
		[typeof(MemberAccessKind)] = "each member is its own meaning",
		[typeof(MethodModifier)] = "each member is its own meaning",
		[typeof(MultisetOperator)] = "each member is its own meaning",
		[typeof(NormalForm)] = "each member is its own meaning",
		[typeof(NullDistinctness)] = "each member is its own meaning",
		[typeof(NumericLiteralKind)] = "each member is its own meaning",
		[typeof(NumericTypeKind)] = "each member is its own kind; the words written are its spelling property",
		[typeof(ObjectKind)] = "each member is its own meaning",
		[typeof(OrderingForm)] = "each member is its own meaning",
		[typeof(OverrideKind)] = "each member is its own meaning",
		[typeof(PadCharacteristic)] = "each member is its own meaning",
		[typeof(ParameterKind)] = "each member is its own meaning",
		[typeof(ParameterStyleKind)] = "each member is its own meaning",
		[typeof(PassThroughMode)] = "each member is its own meaning",
		[typeof(PeriodKind)] = "each member is its own meaning",
		[typeof(PeriodOperator)] = "each member is its own meaning",
		[typeof(PlacementKind)] = "each member is its own meaning",
		[typeof(PopulationAction)] = "each member is its own meaning",
		[typeof(PopulationKind)] = "each member is its own meaning",
		[typeof(PrivilegeKind)] = "each member is its own meaning",
		[typeof(PrivilegeObjectKind)] = "each member is its own meaning",
		[typeof(Quantifier)] = "each member is its own kind; the words written are its spelling property",
		[typeof(QueryHintPhrase)] = "each member is its own meaning",
		[typeof(RangeSide)] = "each member is its own meaning",
		[typeof(ReferenceGeneration)] = "each member is its own meaning",
		[typeof(RegexFunction)] = "each member is its own meaning",
		[typeof(RegexPositionStartOrAfter)] = "each member is its own meaning",
		[typeof(ResultOption)] = "each member is its own meaning",
		[typeof(ResultSetsKind)] = "each member is its own meaning",
		[typeof(RevokeOption)] = "each member is its own meaning",
		[typeof(RoutineKind)] = "each member is its own meaning",
		[typeof(RowMarkerKind)] = "each member is its own meaning",
		[typeof(RowPatternInitial)] = "each member is its own meaning",
		[typeof(RowPatternQuantifierKind)] = "each member is its own meaning",
		[typeof(RowPatternSkipKind)] = "each member is its own meaning",
		[typeof(SampleMethod)] = "each member is its own meaning",
		[typeof(SampleUnit)] = "each member is its own meaning",
		[typeof(SavepointLevelKind)] = "each member is its own meaning",
		[typeof(SearchOrder)] = "each member is its own meaning",
		[typeof(SecurableClass)] = "each member is its own meaning",
		[typeof(SetOperator)] = "each member is its own meaning",
		[typeof(SpatialTessellation)] = "each member is its own meaning",
		[typeof(SqlConditionMajor)] = "each member is its own meaning",
		[typeof(SqlDataAccess)] = "each member is its own meaning",
		[typeof(SqlSecurity)] = "each member is its own meaning",
		[typeof(StandardStream)] = "each member is its own meaning",
		[typeof(StatementInformationItemName)] = "each member is its own meaning",
		[typeof(StatisticsKind)] = "each member is its own meaning",
		[typeof(TableKind)] = "each member is its own meaning",
		[typeof(TablePruning)] = "each member is its own meaning",
		[typeof(TableScope)] = "each member is its own meaning",
		[typeof(TableSemantics)] = "each member is its own meaning",
		[typeof(TimeZoneMode)] = "each member is its own meaning",
		[typeof(TopWith)] = "each member is its own meaning",
		[typeof(TransactionAccess)] = "each member is its own meaning",
		[typeof(TransformDirection)] = "each member is its own meaning",
		[typeof(TransitionKind)] = "each member is its own meaning",
		[typeof(TranslateFunction)] = "each member is its own meaning",
		[typeof(TriggerEventKind)] = "each member is its own meaning",
		[typeof(TriggerScope)] = "each member is its own meaning",
		[typeof(TriggerTime)] = "each member is its own meaning",
		[typeof(UnaryOperator)] = "each member is its own meaning",
		[typeof(UniqueKind)] = "each member is its own meaning",
		[typeof(UserTypeCastKind)] = "each member is its own meaning",
		[typeof(VectorBaseType)] = "each member is its own meaning",
		[typeof(WaitForKind)] = "each member is its own meaning",
		[typeof(WebMethodAction)] = "each member is its own meaning",
		[typeof(WildcardKind)] = "each member is its own meaning",
		[typeof(WindowBoundKind)] = "each member is its own meaning",
		[typeof(WindowFrameUnit)] = "each member is its own meaning",
		[typeof(XmlIndexFor)] = "each member is its own meaning",
		[typeof(XmlMode)] = "each member is its own meaning",
		[typeof(XmlTypeModifier)] = "each member is its own meaning",
	};

	/// <summary>
	/// Flags, worded properties and properties of enums that are not wholly meaning, each with why. A reason that begins
	/// "default written or left out", "implied default", "synonyms inside one kind", "quoting" or "unsure" names a written
	/// form that still takes part in equality because marking it needs more than the attribute.
	/// </summary>
	static readonly Dictionary<(Type Record, string Property), string> Listed = new()
	{
		// Properties of enums that are not wholly meaning, each listed by itself.
		[(typeof(AlterColumnAction.DropScope), nameof(AlterColumnAction.DropScope.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(AlterTableAction.DropColumn), nameof(AlterTableAction.DropColumn.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(AlterTableAction.DropConstraint), nameof(AlterTableAction.DropConstraint.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(AlterTableAction.DropPeriod), nameof(AlterTableAction.DropPeriod.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(AlterTableAction.DropSystemVersioning), nameof(AlterTableAction.DropSystemVersioning.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(CursorProperties), nameof(CursorProperties.Holdability))] = "implied default: where the dialect's reference names WITHOUT HOLD the default, its parser sets it with HoldabilityOmitted, a spelling; where none names it, null and WITHOUT HOLD still differ",
		[(typeof(CursorProperties), nameof(CursorProperties.Returnability))] = "default written or left out: null and WITHOUT RETURN mean the same; WITH RETURN is meaning",
		[(typeof(CursorProperties), nameof(CursorProperties.Sensitivity))] = "default written or left out, by dialect: the standard defaults to ASENSITIVE",
		[(typeof(EmbeddedSql.DeclareSection), nameof(EmbeddedSql.DeclareSection.EndPrefix))] = "unsure: EXEC SQL against &SQL( is fixed by the host language, not by the statement",
		[(typeof(EmbeddedSql.DeclareSection), nameof(EmbeddedSql.DeclareSection.EndTerminator))] = "unsure: END-EXEC, ; and ) are fixed by the host language, not by the statement",
		[(typeof(EmbeddedSql.DeclareSection), nameof(EmbeddedSql.DeclareSection.Prefix))] = "unsure: EXEC SQL against &SQL( is fixed by the host language, not by the statement",
		[(typeof(EmbeddedSql.DeclareSection), nameof(EmbeddedSql.DeclareSection.Terminator))] = "unsure: END-EXEC, ; and ) are fixed by the host language, not by the statement",
		[(typeof(EmbeddedSql.Statement), nameof(EmbeddedSql.Statement.Prefix))] = "unsure: EXEC SQL against &SQL( is fixed by the host language, not by the statement",
		[(typeof(EmbeddedSql.Statement), nameof(EmbeddedSql.Statement.Terminator))] = "unsure: END-EXEC, ; and ) are fixed by the host language, not by the statement",
		[(typeof(Expression.Between), nameof(Expression.Between.Symmetry))] = "default written or left out: null and ASYMMETRIC mean the same; SYMMETRIC is meaning",
		[(typeof(Expression.Invocation), nameof(Expression.Invocation.Nulls))] = "default written or left out: null and RESPECT NULLS mean the same; IGNORE NULLS is meaning",
		[(typeof(Expression.Invocation), nameof(Expression.Invocation.Quantifier))] = "default written or left out: null and ALL mean the same (SELECT, an aggregate's argument, GROUP BY); DISTINCT is meaning",
		[(typeof(Expression.Invocation), nameof(Expression.Invocation.Semantics))] = "default written or left out: null and RUNNING mean the same; FINAL is meaning",
		[(typeof(Expression.JsonArrayAggregate), nameof(Expression.JsonArrayAggregate.Nulls))] = "implied default: where the dialect's reference names ABSENT ON NULL the default, its parser sets it with NullsOmitted, a spelling; where none names it, null and ABSENT ON NULL still differ",
		[(typeof(Expression.JsonArrayAggregate), nameof(Expression.JsonArrayAggregate.Semantics))] = "default written or left out: null and RUNNING mean the same; FINAL is meaning",
		[(typeof(Expression.JsonArray), nameof(Expression.JsonArray.Nulls))] = "implied default: where the dialect's reference names ABSENT ON NULL the default, its parser sets it with NullsOmitted, a spelling; where none names it, null and ABSENT ON NULL still differ",
		[(typeof(Expression.JsonArrayQuery), nameof(Expression.JsonArrayQuery.Nulls))] = "default written or left out, per function: JSON_OBJECT defaults to NULL ON NULL, JSON_ARRAY to ABSENT ON NULL",
		[(typeof(Expression.JsonExists), nameof(Expression.JsonExists.OnError))] = "default written or left out: null and FALSE ON ERROR mean the same; the others are meaning",
		[(typeof(Expression.JsonObjectAggregate), nameof(Expression.JsonObjectAggregate.Nulls))] = "implied default: where the dialect's reference names NULL ON NULL the default, its parser sets it with NullsOmitted, a spelling; where none names it, null and NULL ON NULL still differ",
		[(typeof(Expression.JsonObjectAggregate), nameof(Expression.JsonObjectAggregate.Semantics))] = "default written or left out: null and RUNNING mean the same; FINAL is meaning",
		[(typeof(Expression.JsonObjectAggregate), nameof(Expression.JsonObjectAggregate.Uniqueness))] = "default written or left out: null and WITHOUT UNIQUE KEYS mean the same; whether KEYS is written is UniquenessSpelling",
		[(typeof(Expression.JsonObject), nameof(Expression.JsonObject.Nulls))] = "implied default: where the dialect's reference names NULL ON NULL the default, its parser sets it with NullsOmitted, a spelling; where none names it, null and NULL ON NULL still differ",
		[(typeof(Expression.JsonObject), nameof(Expression.JsonObject.Uniqueness))] = "default written or left out: null and WITHOUT UNIQUE KEYS mean the same; whether KEYS is written is UniquenessSpelling",
		[(typeof(Expression.JsonParse), nameof(Expression.JsonParse.Uniqueness))] = "default written or left out: null and WITHOUT UNIQUE KEYS mean the same; whether KEYS is written is UniquenessSpelling",
		[(typeof(Expression.JsonPredicate), nameof(Expression.JsonPredicate.Uniqueness))] = "default written or left out: null and WITHOUT UNIQUE KEYS mean the same; whether KEYS is written is UniquenessSpelling",
		[(typeof(Expression.JsonQuery), nameof(Expression.JsonQuery.OnEmpty))] = "default written or left out: null and NULL ON EMPTY / NULL ON ERROR mean the same; the others are meaning",
		[(typeof(Expression.JsonQuery), nameof(Expression.JsonQuery.OnError))] = "default written or left out: null and NULL ON EMPTY / NULL ON ERROR mean the same; the others are meaning",
		[(typeof(Expression.JsonQuery), nameof(Expression.JsonQuery.Wrapper))] = "default written or left out: WITH and WITH UNCONDITIONAL mean the same, and null is WITHOUT; whether ARRAY is written is WrapperSpelling",
		[(typeof(Expression.Match), nameof(Expression.Match.Type))] = "default written or left out: null and MATCH SIMPLE mean the same; FULL and PARTIAL are meaning",
		[(typeof(Expression.MultisetOperation), nameof(Expression.MultisetOperation.Quantifier))] = "default written or left out: null and ALL mean the same (SELECT, an aggregate's argument, GROUP BY); DISTINCT is meaning",
		[(typeof(Expression.Trim), nameof(Expression.Trim.Specification))] = "implied default: where the dialect's reference names BOTH the default, its parser sets it with SpecificationOmitted, a spelling; where none names it, null and BOTH still differ",
		[(typeof(GroupByClause), nameof(GroupByClause.Quantifier))] = "default written or left out: null and ALL mean the same (SELECT, an aggregate's argument, GROUP BY); DISTINCT is meaning",
		[(typeof(Identifier), nameof(Identifier.Style))] = "quoting: [a], \"a\" and a are one name in T-SQL, but PostgreSQL folds an unquoted name and not a quoted one, and Text keeps the quotes: dialect-dependent",
		[(typeof(IndexElement), nameof(IndexElement.Direction))] = "implied default: where the dialect's reference names ASC the default, its parser sets it with DirectionOmitted, a spelling; where none names it, null and ASC still differ",
		[(typeof(IndexElement), nameof(IndexElement.Nulls))] = "default written or left out, by dialect and direction: PostgreSQL sorts nulls last under ASC and first under DESC",
		[(typeof(JsonPath), nameof(JsonPath.Mode))] = "default written or left out: null and lax mean the same; strict is meaning",
		[(typeof(JsonQuotes), nameof(JsonQuotes.Behavior))] = "default written or left out: null and KEEP QUOTES mean the same; OMIT QUOTES is meaning",
		[(typeof(JsonTableColumn.Formatted), nameof(JsonTableColumn.Formatted.OnEmpty))] = "default written or left out: null and NULL ON EMPTY / NULL ON ERROR mean the same; the others are meaning",
		[(typeof(JsonTableColumn.Formatted), nameof(JsonTableColumn.Formatted.OnError))] = "default written or left out: null and NULL ON EMPTY / NULL ON ERROR mean the same; the others are meaning",
		[(typeof(JsonTableColumn.Formatted), nameof(JsonTableColumn.Formatted.Wrapper))] = "default written or left out: WITH and WITH UNCONDITIONAL mean the same, and null is WITHOUT; whether ARRAY is written is WrapperSpelling",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Mode))] = "implied default: where the dialect's reference names IN the default, its parser sets it with ModeOmitted, a spelling; where none names it, null and IN still differ",
		[(typeof(Query.Select), nameof(Query.Select.Quantifier))] = "implied default: where the dialect's reference names ALL the default, its parser sets it with QuantifierOmitted, a spelling; where none names it, null and ALL still differ",
		[(typeof(ReferencesSpecification), nameof(ReferencesSpecification.Match))] = "implied default: where the dialect's reference names MATCH SIMPLE the default, its parser sets it with MatchOmitted, a spelling; where none names it, null and MATCH SIMPLE still differ",
		[(typeof(ReferencesSpecification), nameof(ReferencesSpecification.OnDelete))] = "implied default: where the dialect's reference names NO ACTION the default, its parser sets it with OnDeleteOmitted, a spelling; where none names it, null and NO ACTION still differ",
		[(typeof(ReferencesSpecification), nameof(ReferencesSpecification.OnUpdate))] = "implied default: where the dialect's reference names NO ACTION the default, its parser sets it with OnUpdateOmitted, a spelling; where none names it, null and NO ACTION still differ",
		[(typeof(RevokeBody.Privileges), nameof(RevokeBody.Privileges.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(RevokeBody.Roles), nameof(RevokeBody.Roles.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(RoutineCharacteristic.NullCall), nameof(RoutineCharacteristic.NullCall.Value))] = "default written or left out: null and CALLED ON NULL INPUT mean the same; RETURNS NULL ON NULL INPUT is meaning",
		[(typeof(RoutineOption.NullCall), nameof(RoutineOption.NullCall.Mode))] = "default written or left out: null and CALLED ON NULL INPUT mean the same; RETURNS NULL ON NULL INPUT is meaning",
		[(typeof(RowPatternClause), nameof(RowPatternClause.RowsPerMatch))] = "ALL ROWS PER MATCH is SHOW EMPTY MATCHES: a default inside the enum; the enum needs a split first",
		[(typeof(SortItem), nameof(SortItem.Direction))] = "implied default: where the dialect's reference names ASC the default, its parser sets it with DirectionOmitted, a spelling; where none names it, null and ASC still differ",
		[(typeof(SortItem), nameof(SortItem.NullOrdering))] = "default written or left out, by dialect and direction: PostgreSQL sorts nulls last under ASC and first under DESC",
		[(typeof(Statement.Commit), nameof(Statement.Commit.Chain))] = "implied default: where the dialect's reference names AND NO CHAIN the default, its parser sets it with ChainOmitted, a spelling; where none names it, null and AND NO CHAIN still differ",
		[(typeof(Statement.CreateTable), nameof(Statement.CreateTable.OnCommit))] = "default written or left out, by dialect: PostgreSQL defaults to PRESERVE ROWS, the standard to DELETE ROWS",
		[(typeof(Statement.CreateView), nameof(Statement.CreateView.CheckOption))] = "implied default: where the dialect's reference names CASCADED the default, its parser sets it with CheckOptionOmitted, a spelling; where none names it, null and CASCADED still differ",
		[(typeof(Statement.DeclareLocalTemporaryTable), nameof(Statement.DeclareLocalTemporaryTable.OnCommit))] = "implied default: where the dialect's reference names ON COMMIT DELETE ROWS the default, its parser sets it with OnCommitOmitted, a spelling; where none names it, null and ON COMMIT DELETE ROWS still differ",
		[(typeof(Statement.DropAssertion), nameof(Statement.DropAssertion.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(Statement.DropCast), nameof(Statement.DropCast.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(Statement.DropCollation), nameof(Statement.DropCollation.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropDomain), nameof(Statement.DropDomain.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropObject), nameof(Statement.DropObject.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropOrdering), nameof(Statement.DropOrdering.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(Statement.DropRole), nameof(Statement.DropRole.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(Statement.DropRoutine), nameof(Statement.DropRoutine.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropSchema), nameof(Statement.DropSchema.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropSequence), nameof(Statement.DropSequence.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropTable), nameof(Statement.DropTable.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropTransform), nameof(Statement.DropTransform.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(Statement.DropTrigger), nameof(Statement.DropTrigger.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropType), nameof(Statement.DropType.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.DropView), nameof(Statement.DropView.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.Rollback), nameof(Statement.Rollback.Chain))] = "implied default: where the dialect's reference names AND NO CHAIN the default, its parser sets it with ChainOmitted, a spelling; where none names it, null and AND NO CHAIN still differ",
		[(typeof(Statement.SetNames), nameof(Statement.SetNames.Scope))] = "default written or left out: null and SESSION mean the same in PostgreSQL's SET; LOCAL is meaning",
		[(typeof(Statement.SetParameter), nameof(Statement.SetParameter.Scope))] = "implied default: where the dialect's reference names SESSION the default, its parser sets it with ScopeOmitted, a spelling; where none names it, null and SESSION still differ",
		[(typeof(Statement.SetRole), nameof(Statement.SetRole.Scope))] = "implied default: where the dialect's reference names SESSION the default, its parser sets it with ScopeOmitted, a spelling; where none names it, null and SESSION still differ",
		[(typeof(Statement.SetSchema), nameof(Statement.SetSchema.Scope))] = "default written or left out: null and SESSION mean the same in PostgreSQL's SET; LOCAL is meaning",
		[(typeof(Statement.SetSessionAuthorization), nameof(Statement.SetSessionAuthorization.Scope))] = "implied default: where the dialect's reference names SESSION the default, its parser sets it with ScopeOmitted, a spelling; where none names it, null and SESSION still differ",
		[(typeof(Statement.SetSessionCharacteristics), nameof(Statement.SetSessionCharacteristics.Scope))] = "default written or left out: null and SESSION mean the same in PostgreSQL's SET; LOCAL is meaning",
		[(typeof(Statement.SetTimeZone), nameof(Statement.SetTimeZone.Scope))] = "implied default: where the dialect's reference names SESSION the default, its parser sets it with ScopeOmitted, a spelling; where none names it, null and SESSION still differ",
		[(typeof(Statement.SetTransactionSnapshot), nameof(Statement.SetTransactionSnapshot.Scope))] = "default written or left out: null and SESSION mean the same in PostgreSQL's SET; LOCAL is meaning",
		[(typeof(Statement.TruncateTable), nameof(Statement.TruncateTable.Behavior))] = "implied default: where the dialect's reference names RESTRICT the default, its parser sets it with BehaviorOmitted, a spelling; where none names it, null and RESTRICT still differ",
		[(typeof(Statement.TruncateTable), nameof(Statement.TruncateTable.Identity))] = "implied default: where the dialect's reference names CONTINUE IDENTITY the default, its parser sets it with IdentityOmitted, a spelling; where none names it, null and CONTINUE IDENTITY still differ",
		[(typeof(SystemTimeSpecification.Between), nameof(SystemTimeSpecification.Between.Symmetry))] = "default written or left out: null and ASYMMETRIC mean the same; SYMMETRIC is meaning",
		[(typeof(TableContents.AsQuery), nameof(TableContents.AsQuery.Data))] = "implied default: where the dialect's reference names WITH DATA the default, its parser sets it with DataOmitted, a spelling; where none names it, null and WITH DATA still differ",
		[(typeof(TransformAlterAction), nameof(TransformAlterAction.Behavior))] = "default written or left out: null and RESTRICT mean the same in the standard and PostgreSQL; CASCADE is meaning",
		[(typeof(TriggerAction), nameof(TriggerAction.Granularity))] = "default written or left out: null and FOR EACH STATEMENT mean the same; FOR EACH ROW is meaning",
		[(typeof(WindowFrame), nameof(WindowFrame.Exclusion))] = "implied default: where the dialect's reference names EXCLUDE NO OTHERS the default, its parser sets it with ExclusionOmitted, a spelling; where none names it, null and EXCLUDE NO OTHERS still differ",
		// Flags and worded properties.
		[(typeof(ActivationSetting.Status), nameof(ActivationSetting.Status.On))] = "the value set",
		[(typeof(AlterColumnAction.Property), nameof(AlterColumnAction.Property.Add))] = "ADD against DROP of a column property",
		[(typeof(AlterDatabaseAction.Modify), nameof(AlterDatabaseAction.Modify.ManualCutover))] = "WITH MANUAL_CUTOVER: the change waits for a manual cutover",
		[(typeof(AlterTableAction.AlterConstraint), nameof(AlterTableAction.AlterConstraint.Enforced))] = "ENFORCED against NOT ENFORCED: whether the constraint is checked",
		[(typeof(AlterTableAction.ChangeTracking), nameof(AlterTableAction.ChangeTracking.Enable))] = "the value set",
		[(typeof(AlterTableAction.CheckConstraints), nameof(AlterTableAction.CheckConstraints.All))] = "all against the ones named",
		[(typeof(AlterTableAction.DropColumn), nameof(AlterTableAction.DropColumn.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(AlterTableAction.DropConstraint), nameof(AlterTableAction.DropConstraint.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(AlterTableAction.FileTableNamespace), nameof(AlterTableAction.FileTableNamespace.Enable))] = "the value set",
		[(typeof(AlterTableAction.Rebuild), nameof(AlterTableAction.Rebuild.All))] = "PARTITION = ALL against no PARTITION: the per-partition options are read only with the former",
		[(typeof(AlterTableAction.Triggers), nameof(AlterTableAction.Triggers.All))] = "all against the ones named",
		[(typeof(AlterTableAction.Triggers), nameof(AlterTableAction.Triggers.Enable))] = "the value set",
		[(typeof(AlterTypeAction.AddMethod), nameof(AlterTypeAction.AddMethod.Overriding))] = "OVERRIDING: the method replaces an inherited one",
		[(typeof(Argument), nameof(Argument.NamedAssignment))] = "named against positional; it is set exactly when Name is (the writer refuses the rest)",
		[(typeof(Argument), nameof(Argument.Variadic))] = "VARIADIC: the array is spread over the variadic parameters",
		[(typeof(Assignment), nameof(Assignment.Parenthesized))] = "(a) = (1) assigns from a row, a = (1) a value",
		[(typeof(AsymmetricKeySource.File), nameof(AsymmetricKeySource.File.Executable))] = "EXECUTABLE FILE: the file is a program holding the key, not a key file",
		[(typeof(CertificateChange.ActiveForBeginDialog), nameof(CertificateChange.ActiveForBeginDialog.On))] = "the value set",
		[(typeof(CertificateSource.File), nameof(CertificateSource.File.Executable))] = "EXECUTABLE FILE: the file is a program holding the certificate, not a certificate file",
		[(typeof(ColumnOption.Default), nameof(ColumnOption.Default.WithValues))] = "WITH VALUES: the rows already there take the default",
		[(typeof(CommonTableExpression), nameof(CommonTableExpression.Materialized))] = "MATERIALIZED against NOT MATERIALIZED against neither: the planner's choice is forced or left",
		[(typeof(ConnectionTarget), nameof(ConnectionTarget.Default))] = "CONNECT TO DEFAULT: the default connection, not a named one",
		[(typeof(ConstraintCharacteristics), nameof(ConstraintCharacteristics.Deferrable))] = "default: null and false: NOT DEFERRABLE is the default; true is meaning",
		[(typeof(ConstraintCharacteristics), nameof(ConstraintCharacteristics.Enforced))] = "implied default: where the dialect's reference names ENFORCED the default, its parser sets it with EnforcedOmitted, a spelling; where none names it, null and ENFORCED still differ",
		[(typeof(Constraint.Check), nameof(Constraint.Check.NotForReplication))] = "NOT FOR REPLICATION: the check is skipped for replication agents",
		[(typeof(Constraint.Connection), nameof(Constraint.Connection.OnDeleteCascade))] = "ON DELETE CASCADE: the edges go with a deleted node",
		[(typeof(Constraint.Default), nameof(Constraint.Default.WithValues))] = "WITH VALUES: the rows already there take the default",
		[(typeof(Constraint), nameof(Constraint.NoInherit))] = "NO INHERIT: the children do not take the constraint",
		[(typeof(Constraint), nameof(Constraint.NotValid))] = "NOT VALID: the rows already there are not checked",
		[(typeof(CorrespondingClause), nameof(CorrespondingClause.By))] = "CORRESPONDING BY (list) against all common columns",
		[(typeof(CursorProperties), nameof(CursorProperties.Binary))] = "BINARY: the rows come back in binary form",
		[(typeof(CursorProperties), nameof(CursorProperties.TypeWarning))] = "TYPE_WARNING: a message when the cursor type is converted",
		[(typeof(CursorReference), nameof(CursorReference.Global))] = "GLOBAL: the cursor of the session, not of the module",
		[(typeof(CursorReference), nameof(CursorReference.Local))] = "LOCAL: the cursor of the module",
		[(typeof(CursorReference), nameof(CursorReference.Ptf))] = "PTF: a polymorphic table function cursor",
		[(typeof(DataType.Binary), nameof(DataType.Binary.Max))] = "as Character.Max",
		[(typeof(DataType.Character), nameof(DataType.Character.Max))] = "moved out of [Spelling] by the first census: varchar(MAX) against varchar",
		[(typeof(DataType.Named), nameof(DataType.Named.Max))] = "a length of MAX against none: another type",
		[(typeof(DataType.UserDefined), nameof(DataType.UserDefined.Max))] = "a length of MAX against none: another type",
		[(typeof(DataType.Vector), nameof(DataType.Vector.Max))] = "a length of MAX against none: another type",
		[(typeof(DescribeBody.Input), nameof(DescribeBody.Input.WithNesting))] = "WITH NESTING against WITHOUT NESTING: whether nested descriptor items are described",
		[(typeof(DescribeBody.Output), nameof(DescribeBody.Output.WithNesting))] = "as DescribeBody.Input.WithNesting",
		[(typeof(DescriptorReference), nameof(DescriptorReference.Global))] = "GLOBAL: the descriptor of the session",
		[(typeof(DescriptorReference), nameof(DescriptorReference.Local))] = "LOCAL: the descriptor of the module",
		[(typeof(DescriptorReference), nameof(DescriptorReference.Ptf))] = "PTF: a polymorphic table function descriptor",
		[(typeof(EventPredicate.Like), nameof(EventPredicate.Like.Negated))] = "negation",
		[(typeof(Expression.Between), nameof(Expression.Between.Not))] = "negation",
		[(typeof(Expression.Cast), nameof(Expression.Cast.Try))] = "TRY_ returns NULL where the other raises",
		[(typeof(Expression.Convert), nameof(Expression.Convert.Try))] = "TRY_ returns NULL where the other raises",
		[(typeof(Expression.In), nameof(Expression.In.Not))] = "negation",
		[(typeof(Expression.Invocation), nameof(Expression.Invocation.GraphPath))] = "WITHIN GROUP (GRAPH PATH): the aggregate runs over the nodes of a path",
		[(typeof(Expression.Invocation), nameof(Expression.Invocation.WithoutParentheses))] = "a row pattern measure m OVER w against a call m() OVER w",
		[(typeof(Expression.IsDistinct), nameof(Expression.IsDistinct.Not))] = "negation",
		[(typeof(Expression.IsDocument), nameof(Expression.IsDocument.Not))] = "negation",
		[(typeof(Expression.IsNormalized), nameof(Expression.IsNormalized.Not))] = "negation",
		[(typeof(Expression.IsNull), nameof(Expression.IsNull.Not))] = "negation",
		[(typeof(Expression.IsOf), nameof(Expression.IsOf.Not))] = "negation",
		[(typeof(Expression.IsSet), nameof(Expression.IsSet.Not))] = "negation",
		[(typeof(Expression.IsTruth), nameof(Expression.IsTruth.Not))] = "negation",
		[(typeof(Expression.JsonPredicate), nameof(Expression.JsonPredicate.Not))] = "negation",
		[(typeof(Expression.Like), nameof(Expression.Like.Not))] = "negation",
		[(typeof(Expression.Match), nameof(Expression.Match.UniqueKeyword))] = "MATCH UNIQUE also asks that the match be one row",
		[(typeof(Expression.MemberOf), nameof(Expression.MemberOf.Not))] = "negation",
		[(typeof(Expression.OdbcEscape), nameof(Expression.OdbcEscape.Called))] = "unsure: {fn f()} against {fn f}: no page says a driver reads both as one call",
		[(typeof(Expression.Parse), nameof(Expression.Parse.Try))] = "TRY_ returns NULL where the other raises",
		[(typeof(Expression.Regex), nameof(Expression.Regex.AllOccurrences))] = "all against the ones named",
		[(typeof(Expression.SubmultisetOf), nameof(Expression.SubmultisetOf.Not))] = "negation",
		[(typeof(Expression.TableArgument), nameof(Expression.TableArgument.TableKeyword))] = "unsure: TABLE (t) against a call: the BNF alone does not show the same argument",
		[(typeof(FetchOrientation), nameof(FetchOrientation.All))] = "all against the ones named",
		[(typeof(FileGroup), nameof(FileGroup.Default))] = "DEFAULT: new objects go to this filegroup",
		[(typeof(FullTextAlteration.AlterColumn), nameof(FullTextAlteration.AlterColumn.Add))] = "ADD against DROP of STATISTICAL_SEMANTICS",
		[(typeof(FullTextAlteration.SetSearchPropertyList), nameof(FullTextAlteration.SetSearchPropertyList.Off))] = "the value set",
		[(typeof(FullTextAlteration.SetStopList), nameof(FullTextAlteration.SetStopList.Off))] = "the value set",
		[(typeof(FullTextAlteration.SetStopList), nameof(FullTextAlteration.SetStopList.System))] = "SYSTEM: the system stoplist, not a named one",
		[(typeof(FullTextCatalogAction.Rebuild), nameof(FullTextCatalogAction.Rebuild.AccentSensitivity))] = "ON, OFF or unsaid: unsaid keeps the catalog's setting, which may be either",
		[(typeof(FullTextIndexColumn), nameof(FullTextIndexColumn.StatisticalSemantics))] = "STATISTICAL_SEMANTICS: the column is indexed for semantic search too",
		[(typeof(GrantBody.Privileges), nameof(GrantBody.Privileges.AsPrincipal))] = "AS principal: the grantor",
		[(typeof(GrantBody.Privileges), nameof(GrantBody.Privileges.GrantOption))] = "WITH GRANT OPTION: the grantee may grant on",
		[(typeof(GrantBody.Privileges), nameof(GrantBody.Privileges.HierarchyOption))] = "WITH HIERARCHY OPTION: the grant reaches the subtables",
		[(typeof(GrantBody.Roles), nameof(GrantBody.Roles.AdminOption))] = "WITH ADMIN OPTION: the grantee may grant the role on",
		[(typeof(GraphNode), nameof(GraphNode.LastNode))] = "LAST_NODE(x): the last node of a path, not a table",
		[(typeof(GraphPattern.ShortestPath), nameof(GraphPattern.ShortestPath.AnchorLast))] = "unsure: the anchor first or last may fix different ends of the path",
		[(typeof(GroupByClause), nameof(GroupByClause.AllKeyword))] = "T-SQL GROUP BY ALL keeps the groups the WHERE emptied",
		[(typeof(GroupingElement.Ordinary), nameof(GroupingElement.Ordinary.DistributedAggregation))] = "WITH (DISTRIBUTED_AGG): the rows are moved to be aggregated together",
		[(typeof(GroupingElement.Ordinary), nameof(GroupingElement.Ordinary.Parenthesized))] = "(a, b) is one grouping set of two columns where a, b is two elements: the same in a plain GROUP BY, not inside ROLLUP or CUBE",
		[(typeof(HostParameterDeclaration.Parameter), nameof(HostParameterDeclaration.Parameter.Locator))] = "AS LOCATOR: passed as a locator, not a value",
		[(typeof(IndexAlteration.Rebuild), nameof(IndexAlteration.Rebuild.AllPartitions))] = "as Rebuild.All",
		[(typeof(IndexDefinition), nameof(IndexDefinition.Unique))] = "UNIQUE: duplicates are refused",
		[(typeof(JsonTableDefinition), nameof(JsonTableDefinition.Primitive))] = "JSON_TABLE_PRIMITIVE is another function",
		[(typeof(Limit), nameof(Limit.Percent))] = "PERCENT: the count is a percentage of the rows",
		[(typeof(Limit), nameof(Limit.WithTies))] = "WITH TIES: the rows tied with the last one are returned too",
		[(typeof(ListaggOverflow), nameof(ListaggOverflow.Truncate))] = "TRUNCATE against ERROR on overflow",
		[(typeof(ListaggOverflow), nameof(ListaggOverflow.WithCount))] = "WITH COUNT against WITHOUT COUNT: whether the count of dropped values is appended",
		[(typeof(LiteralValue.BitString), nameof(LiteralValue.BitString.Hexadecimal))] = "moved out of [Spelling] by the first census: the same body read as hexits or bits",
		[(typeof(LiteralValue.String), nameof(LiteralValue.String.National))] = "N'…' is a national string in every dialect, PostgreSQL's of the type character, not one with an N in it",
		[(typeof(LoginSource.Password), nameof(LoginSource.Password.Hashed))] = "HASHED: the value is a hash, not the password",
		[(typeof(LoginSource.Password), nameof(LoginSource.Password.MustChange))] = "MUST_CHANGE: the password is changed at the first login",
		[(typeof(MasterKeyChange.Regenerate), nameof(MasterKeyChange.Regenerate.Force))] = "FORCE: regenerates even where some keys cannot be decrypted",
		[(typeof(MergeInsertAction), nameof(MergeInsertAction.DefaultValues))] = "DEFAULT VALUES: a row of defaults, not the values listed",
		[(typeof(MergeInsertAction), nameof(MergeInsertAction.DoNothing))] = "DO NOTHING: no row is inserted",
		[(typeof(MessageValidation.Named), nameof(MessageValidation.Named.Word))] = "the validation named: VALID_XML WITH SCHEMA COLLECTION and the like, a value",
		[(typeof(MethodSpecification), nameof(MethodSpecification.Overriding))] = "OVERRIDING: the method replaces an inherited one",
		[(typeof(MethodSpecification), nameof(MethodSpecification.SelfAsLocator))] = "SELF AS LOCATOR: the subject passed as a locator",
		[(typeof(MethodSpecification), nameof(MethodSpecification.SelfAsResult))] = "SELF AS RESULT: the method returns its subject",
		[(typeof(ObjectReference.OnTable), nameof(ObjectReference.OnTable.DomainWord))] = "COMMENT ON CONSTRAINT c ON DOMAIN d names a domain's constraint, ON t a table's",
		[(typeof(OptimizeForVariable), nameof(OptimizeForVariable.Unknown))] = "UNKNOWN: optimised for no value, not for the one given",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Locator))] = "AS LOCATOR: passed as a locator, not a value",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Nullable))] = "NULL / NOT NULL on a parameter: whether NULL may be passed",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.ReadOnly))] = "READONLY: a table-valued parameter that cannot be changed",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Result))] = "RESULT: the parameter is the function's result",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Varying))] = "VARYING: a cursor parameter whose result set varies",
		[(typeof(QuantifiedOperator.Like), nameof(QuantifiedOperator.Like.Not))] = "negation",
		[(typeof(QueueChange.Reorganize), nameof(QueueChange.Reorganize.LobCompaction))] = "default written or left out: null and ON mean the same; OFF is meaning",
		[(typeof(QueueOption.PoisonMessageHandling), nameof(QueueOption.PoisonMessageHandling.On))] = "the value set",
		[(typeof(QueueOption.Retention), nameof(QueueOption.Retention.On))] = "the value set",
		[(typeof(QueueOption.Status), nameof(QueueOption.Status.On))] = "the value set",
		[(typeof(ReferencesSpecification), nameof(ReferencesSpecification.NotForReplication))] = "NOT FOR REPLICATION: the key is not enforced for replication agents",
		[(typeof(ReturnsDefinition), nameof(ReturnsDefinition.CastFromLocator))] = "CAST FROM … AS LOCATOR: the result is cast from a locator",
		[(typeof(ReturnsDefinition), nameof(ReturnsDefinition.Locator))] = "AS LOCATOR: the result is a locator",
		[(typeof(ReturnsDefinition), nameof(ReturnsDefinition.OnlyPassThrough))] = "ONLY PASS THROUGH: the function returns only the columns passed through",
		[(typeof(ReturnsDefinition), nameof(ReturnsDefinition.TableKeyword))] = "RETURNS TABLE: a table function, not a scalar one",
		[(typeof(RevokeBody.Privileges), nameof(RevokeBody.Privileges.AsPrincipal))] = "AS principal: the grantor",
		[(typeof(RevokeBody.Roles), nameof(RevokeBody.Roles.AdminOptionFor))] = "ADMIN OPTION FOR: revokes the right to grant, not the role",
		[(typeof(RoutineCharacteristic.Deterministic), nameof(RoutineCharacteristic.Deterministic.Value))] = "the value set",
		[(typeof(RoutineDefinition), nameof(RoutineDefinition.ForReplication))] = "FOR REPLICATION: the procedure runs only for replication",
		[(typeof(RoutineDefinition), nameof(RoutineDefinition.SpecificMethod))] = "SPECIFIC METHOD: the method named by its specific name",
		[(typeof(RoutineDefinition), nameof(RoutineDefinition.StaticDispatch))] = "STATIC DISPATCH: the method chosen by the declared type",
		[(typeof(RoutineDesignator), nameof(RoutineDesignator.SpecificKeyword))] = "SPECIFIC f names a routine by its specific name, not its name",
		[(typeof(RowOrder), nameof(RowOrder.Unique))] = "UNIQUE: the sorted data has no duplicates, which the reader relies on",
		[(typeof(RowPatternQuantifier), nameof(RowPatternQuantifier.Reluctant))] = "a reluctant quantifier matches as few rows as it can",
		[(typeof(RowsetColumn), nameof(RowsetColumn.AsJson))] = "AS JSON: the column holds the JSON fragment, not a scalar",
		[(typeof(ScopedConfigurationAction.Set), nameof(ScopedConfigurationAction.Set.Secondary))] = "FOR SECONDARY: the setting is for the secondary replicas",
		[(typeof(SecurityPolicyChange.State), nameof(SecurityPolicyChange.State.On))] = "the value set",
		[(typeof(SelectIntoTable), nameof(SelectIntoTable.Unlogged))] = "UNLOGGED: the new table is not written to the write-ahead log",
		[(typeof(SequenceOption.Cycle), nameof(SequenceOption.Cycle.Value))] = "the value set",
		[(typeof(SequenceOption.Logged), nameof(SequenceOption.Logged.Value))] = "the value set",
		[(typeof(SequenceOption.Max), nameof(SequenceOption.Max.No))] = "the value set",
		[(typeof(SequenceOption.Min), nameof(SequenceOption.Min.No))] = "the value set",
		[(typeof(ServiceMasterKeyChange.Regenerate), nameof(ServiceMasterKeyChange.Regenerate.Force))] = "FORCE: regenerates even where some keys cannot be decrypted",
		[(typeof(SetOption.IdentityInsert), nameof(SetOption.IdentityInsert.On))] = "the value set",
		[(typeof(SetOption.Offsets), nameof(SetOption.Offsets.Keyword))] = "which key word SET OFFSETS reports",
		[(typeof(SetOption.Offsets), nameof(SetOption.Offsets.On))] = "the value set",
		[(typeof(SetOption.Statistics), nameof(SetOption.Statistics.On))] = "the value set",
		[(typeof(SetOption.Switch), nameof(SetOption.Switch.On))] = "the value set",
		[(typeof(Statement.AddSignature), nameof(Statement.AddSignature.Counter))] = "COUNTER SIGNATURE: the signature grants nothing by itself",
		[(typeof(Statement.AlterAssembly), nameof(Statement.AlterAssembly.DropAllFiles))] = "all against the ones named",
		[(typeof(Statement.AlterAssembly), nameof(Statement.AlterAssembly.UncheckedData))] = "WITH UNCHECKED DATA: the persisted data is not checked",
		[(typeof(Statement.AlterAssembly), nameof(Statement.AlterAssembly.Visibility))] = "VISIBILITY = ON, OFF or unsaid: whether the assembly is visible for CLR objects",
		[(typeof(Statement.AlterDatabase), nameof(Statement.AlterDatabase.Current))] = "CURRENT: the database in use, not a named one",
		[(typeof(Statement.AlterIndex), nameof(Statement.AlterIndex.All))] = "all against the ones named",
		[(typeof(Statement.AlterResourceGovernor), nameof(Statement.AlterResourceGovernor.ReconfigureAfter))] = "a second statement, RECONFIGURE, that applies the change",
		[(typeof(Statement.BeginTransaction), nameof(Statement.BeginTransaction.Distributed))] = "DISTRIBUTED: a distributed transaction, under the coordinator",
		[(typeof(Statement.Commit), nameof(Statement.Commit.DelayedDurability))] = "default written or left out: null and OFF mean the same (the database setting rules either way); ON is meaning",
		[(typeof(Statement.Copy), nameof(Statement.Copy.Program))] = "PROGRAM: the file is a command to run, not a path",
		[(typeof(Statement.CreateCast), nameof(Statement.CreateCast.AsAssignment))] = "AS ASSIGNMENT: the cast is applied in assignments without being asked",
		[(typeof(Statement.CreateCertificate), nameof(Statement.CreateCertificate.ActiveForBeginDialog))] = "implied default: where the dialect's reference names ON the default, its parser sets it with ActiveForBeginDialogOmitted, a spelling; where none names it, null and ON still differ",
		[(typeof(Statement.CreateEventNotification), nameof(Statement.CreateEventNotification.FanIn))] = "WITH FAN_IN: one notification for many identical events",
		[(typeof(Statement.CreateFullTextCatalog), nameof(Statement.CreateFullTextCatalog.AccentSensitivity))] = "ON, OFF or unsaid: unsaid takes the database's setting, which may be either",
		[(typeof(Statement.CreateFullTextCatalog), nameof(Statement.CreateFullTextCatalog.Default))] = "AS DEFAULT: the default catalog of the database",
		[(typeof(Statement.CreatePartitionScheme), nameof(Statement.CreatePartitionScheme.All))] = "all against the ones named",
		[(typeof(Statement.CreateSecurityPolicy), nameof(Statement.CreateSecurityPolicy.NotForReplication))] = "NOT FOR REPLICATION: the policy is skipped for replication agents",
		[(typeof(Statement.CreateTable), nameof(Statement.CreateTable.IfNotExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.CreateTable), nameof(Statement.CreateTable.SystemVersioning))] = "WITH SYSTEM VERSIONING: the table keeps its history",
		[(typeof(Statement.CreateTable), nameof(Statement.CreateTable.Unlogged))] = "UNLOGGED: the table is not written to the write-ahead log",
		[(typeof(Statement.CreateTrigger), nameof(Statement.CreateTrigger.Append))] = "WITH APPEND: another trigger of the same kind is added, not a replacement",
		[(typeof(Statement.CreateTrigger), nameof(Statement.CreateTrigger.NotForReplication))] = "NOT FOR REPLICATION: the trigger does not fire for replication agents",
		[(typeof(Statement.CreateView), nameof(Statement.CreateView.Recursive))] = "RECURSIVE: the view may name itself",
		[(typeof(Statement.CreateXmlIndex), nameof(Statement.CreateXmlIndex.Primary))] = "PRIMARY: the primary XML index, not a secondary one",
		[(typeof(Statement.Deny), nameof(Statement.Deny.AsPrincipal))] = "AS principal: the grantor",
		[(typeof(Statement.Deny), nameof(Statement.Deny.Cascade))] = "CASCADE: the permission is denied to those the principal granted it to as well",
		[(typeof(Statement.DisableTrigger), nameof(Statement.DisableTrigger.All))] = "all against the ones named",
		[(typeof(Statement.DropAggregate), nameof(Statement.DropAggregate.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropAssembly), nameof(Statement.DropAssembly.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropAssembly), nameof(Statement.DropAssembly.NoDependents))] = "WITH NO DEPENDENTS: the dependent assemblies stay",
		[(typeof(Statement.DropAsymmetricKey), nameof(Statement.DropAsymmetricKey.RemoveProviderKey))] = "REMOVE PROVIDER KEY: the key goes from the provider too",
		[(typeof(Statement.DropCast), nameof(Statement.DropCast.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropCollation), nameof(Statement.DropCollation.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropDatabase), nameof(Statement.DropDatabase.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropDefault), nameof(Statement.DropDefault.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropDomain), nameof(Statement.DropDomain.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropIndex), nameof(Statement.DropIndex.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropObject), nameof(Statement.DropObject.Concurrently))] = "CONCURRENTLY: the index is dropped without blocking writes",
		[(typeof(Statement.DropObject), nameof(Statement.DropObject.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropRole), nameof(Statement.DropRole.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropRoutine), nameof(Statement.DropRoutine.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropRule), nameof(Statement.DropRule.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropSchema), nameof(Statement.DropSchema.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropSecurityPolicy), nameof(Statement.DropSecurityPolicy.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropSequence), nameof(Statement.DropSequence.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropSignature), nameof(Statement.DropSignature.Counter))] = "COUNTER SIGNATURE: a countersignature, not a signature",
		[(typeof(Statement.DropSymmetricKey), nameof(Statement.DropSymmetricKey.RemoveProviderKey))] = "REMOVE PROVIDER KEY: the key goes from the provider too",
		[(typeof(Statement.DropSynonym), nameof(Statement.DropSynonym.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropTable), nameof(Statement.DropTable.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropTrigger), nameof(Statement.DropTrigger.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropType), nameof(Statement.DropType.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropUser), nameof(Statement.DropUser.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropView), nameof(Statement.DropView.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropView), nameof(Statement.DropView.Materialized))] = "MATERIALIZED: the views are materialized views",
		[(typeof(Statement.EnableTrigger), nameof(Statement.EnableTrigger.All))] = "all against the ones named",
		[(typeof(Statement.EndConversation), nameof(Statement.EndConversation.Cleanup))] = "WITH CLEANUP: the conversation ends without telling the other side",
		[(typeof(Statement.ExecuteAs), nameof(Statement.ExecuteAs.NoRevert))] = "WITH NO REVERT: the context cannot be reverted",
		[(typeof(Statement.KillQueryNotificationSubscription), nameof(Statement.KillQueryNotificationSubscription.All))] = "all against the ones named",
		[(typeof(Statement.LockTable), nameof(Statement.LockTable.NoWait))] = "NOWAIT: fails at once rather than waiting for the lock",
		[(typeof(Statement.ReadText), nameof(Statement.ReadText.HoldLock))] = "HOLDLOCK: the value is locked until the transaction ends",
		[(typeof(Statement.Reconfigure), nameof(Statement.Reconfigure.Override))] = "WITH OVERRIDE: values out of the recommended range are taken",
		[(typeof(StatementReference), nameof(StatementReference.Global))] = "GLOBAL: the prepared statement of the session",
		[(typeof(StatementReference), nameof(StatementReference.Local))] = "LOCAL: the prepared statement of the module",
		[(typeof(Statement.RestoreMasterKey), nameof(Statement.RestoreMasterKey.Force))] = "FORCE: restores even where some keys cannot be decrypted",
		[(typeof(Statement.RestoreServiceMasterKey), nameof(Statement.RestoreServiceMasterKey.Force))] = "FORCE: restores even where some keys cannot be decrypted",
		[(typeof(Statement.RestoreSymmetricKey), nameof(Statement.RestoreSymmetricKey.Force))] = "FORCE: restores even where some keys cannot be decrypted",
		[(typeof(Statement.Return), nameof(Statement.Return.NullKeyword))] = "RETURN NULL returns a value, RETURN alone none",
		[(typeof(Statement.SetCollation), nameof(Statement.SetCollation.NoCollation))] = "SET NO COLLATION: drops the collation",
		[(typeof(Statement.SetParameter), nameof(Statement.SetParameter.FromCurrent))] = "FROM CURRENT: the value the session has now, not a value given",
		[(typeof(Statement.SetRole), nameof(Statement.SetRole.None))] = "SET ROLE NONE: no role",
		[(typeof(Statement.SetTimeZone), nameof(Statement.SetTimeZone.Local))] = "SET TIME ZONE LOCAL: the default time zone, not a value",
		[(typeof(Statement.SetTransaction), nameof(Statement.SetTransaction.Local))] = "LOCAL: the setting is for the local branch of the transaction",
		[(typeof(Statement.SetUser), nameof(Statement.SetUser.NoReset))] = "WITH NORESET: the change cannot be reset",
		[(typeof(Statement.Shutdown), nameof(Statement.Shutdown.NoWait))] = "WITH NOWAIT: the server stops without waiting for statements to end",
		[(typeof(Statement.UpdateText), nameof(Statement.UpdateText.Bulk))] = "BULK: the data comes as a bulk stream",
		[(typeof(Statement.UpdateText), nameof(Statement.UpdateText.Log))] = "WITH LOG: the change is logged",
		[(typeof(Statement.WriteText), nameof(Statement.WriteText.Bulk))] = "BULK: the data comes as a bulk stream",
		[(typeof(Statement.WriteText), nameof(Statement.WriteText.Log))] = "WITH LOG: the change is logged",
		[(typeof(StopListAction.Add), nameof(StopListAction.Add.Word))] = "the stopword added: a value",
		[(typeof(StopListAction.Drop), nameof(StopListAction.Drop.Word))] = "the stopword dropped: a value",
		[(typeof(TableSource.ChangeTableChanges), nameof(TableSource.ChangeTableChanges.ForceSeek))] = "FORCESEEK: the change table is read with a seek",
		[(typeof(TableSource.ChangeTableVersion), nameof(TableSource.ChangeTableVersion.ForceSeek))] = "FORCESEEK: the change table is read with a seek",
		[(typeof(TableSource.Function), nameof(TableSource.Function.WithOrdinality))] = "WITH ORDINALITY: a column numbering the rows",
		[(typeof(TableSource.Join), nameof(TableSource.Join.Natural))] = "NATURAL: joined on the columns of the same name",
		[(typeof(TableSource.Named), nameof(TableSource.Named.ForPath))] = "FOR PATH: the table is read as the nodes or edges of a path",
		[(typeof(TableSource.Named), nameof(TableSource.Named.Only))] = "ONLY: the table without its subtables",
		[(typeof(TableSource.RowsFrom), nameof(TableSource.RowsFrom.WithOrdinality))] = "WITH ORDINALITY: a column numbering the rows",
		[(typeof(TableSource.Subquery), nameof(TableSource.Subquery.ForPath))] = "FOR PATH: the query is read as the nodes or edges of a path",
		[(typeof(TableSource.Subquery), nameof(TableSource.Subquery.Lateral))] = "LATERAL lets the subquery name the FROM items before it",
		[(typeof(TableSource.Unnest), nameof(TableSource.Unnest.WithOrdinality))] = "WITH ORDINALITY: a column numbering the rows",
		[(typeof(TopClause), nameof(TopClause.Percent))] = "PERCENT: the count is a percentage of the rows",
		[(typeof(TransactionMode.Deferrable), nameof(TransactionMode.Deferrable.Not))] = "negation",
		[(typeof(TransformAlterAction), nameof(TransformAlterAction.Add))] = "ADD against DROP",
		[(typeof(TransformGroupCharacteristic), nameof(TransformGroupCharacteristic.DefaultGroup))] = "DEFAULT TRANSFORM GROUP against a type's group",
		[(typeof(TriggerAction), nameof(TriggerAction.AtomicBlock))] = "BEGIN ATOMIC … END is a block of statements run as one",
		[(typeof(TypeTest), nameof(TypeTest.Only))] = "ONLY: the exact type, not a subtype",
		[(typeof(UpdatabilityClause), nameof(UpdatabilityClause.ReadOnly))] = "READ ONLY against FOR UPDATE: whether the cursor updates",
		[(typeof(UserTypeOption.Final), nameof(UserTypeOption.Final.Value))] = "the value set",
		[(typeof(UserTypeOption.Instantiable), nameof(UserTypeOption.Instantiable.Value))] = "the value set",
		[(typeof(WithClause), nameof(WithClause.Recursive))] = "WITH RECURSIVE: the queries may name themselves",
		[(typeof(WorkloadPool), nameof(WorkloadPool.External))] = "EXTERNAL: an external resource pool, not a resource pool",
	};
}
