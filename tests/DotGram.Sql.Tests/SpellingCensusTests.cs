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
/// property is meaning where its enum is listed: every member of such an enum names a meaning of its own, or the enum
/// mixes a meaning with a spelling and needs a type of its own before its spelling can leave equality.
/// </remarks>
public sealed class SpellingCensusTests
{
	[Fact]
	public void Every_property_that_looks_like_a_spelling_is_one_or_is_listed_as_meaning()
	{
		var nodes    = typeof(Statement).Assembly.GetTypes().Where(static type => type.Namespace == typeof(Statement).Namespace && (type.IsPublic || type.IsNestedPublic));
		var unlisted = Unlisted(nodes);

		Assert.True(
			unlisted.Count == 0,
			"These properties look like spellings and are neither marked [Spelling] nor listed as meaning; mark each, or add it with its reason:\n"
				+ string.Join("\n", unlisted.Select(Entry)));
	}

	[Fact]
	public void A_listed_property_still_exists_and_is_not_marked()
	{
		foreach (var ((type, name), _) in MeaningFlags)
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

		Assert.Equal(["CommaWritten", "Twice"], found.Select(static one => one.Name).Order(StringComparer.Ordinal));
	}

	/// <summary>A node as a later change might add it: a spelling not marked, and a flag of meaning not listed.</summary>
	sealed record Planted(bool Twice) : ISqlNode
	{
		public bool CommaWritten { get; init; }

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

				if (!MeaningFlags.ContainsKey((type, property.Name)))
					found.Add(property);
			}
		}

		return found;
	}

	/// <summary>A line to add to <see cref="MeaningFlags"/> or <see cref="MeaningEnums"/>, with the reason left to write.</summary>
	static string Entry(PropertyInfo property)
	{
		var held = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

		if (held.IsEnum)
			return $"[typeof({held.Name})] = \"…\",";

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
		[typeof(BetweenSymmetry)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(BinaryOperator)] = "each member is its own meaning",
		[typeof(BinaryTypeKind)] = "mixed: BLOB/BINARY LARGE OBJECT, VARBINARY/BINARY VARYING are members beside the kinds. The kind and the spelling share one enum: slotting it would drop the …",
		[typeof(BitStringTypeKind)] = "each member is its own meaning",
		[typeof(BlockOperation)] = "each member is its own meaning",
		[typeof(BooleanLiteral)] = "each member is its own meaning",
		[typeof(ChainMode)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(CharacterLengthUnits)] = "each member is its own meaning",
		[typeof(CharacterTypeKind)] = "mixed: CHAR/CHARACTER, VARCHAR/CHAR VARYING/CHARACTER VARYING, NCHAR/NATIONAL CHAR… are members beside the kinds. The kind and the spelling share one enum: …",
		[typeof(CheckOption)] = "mixed: WITH CHECK OPTION (Unqualified) is CASCADED (PG docs CREATE VIEW: \"CASCADED is assumed if neither … is specified\"). The kind and the spelling share …",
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
		[typeof(CursorHoldability)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(CursorReturnability)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(CursorScope)] = "each member is its own meaning",
		[typeof(CursorScrollability)] = "each member is its own meaning",
		[typeof(CursorSensitivity)] = "each member is its own meaning",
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
		[typeof(DropBehavior)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(EmbeddedPrefix)] = "unsure: standard: the prefix is fixed by the host language (MUMPS uses &SQL(); whether the tree should compare it is a question of what the tree is of, not …",
		[typeof(EmbeddedStaticMode)] = "each member is its own meaning",
		[typeof(EmbeddedTerminator)] = "unsure: as EmbeddedPrefix",
		[typeof(EventJoin)] = "each member is its own meaning",
		[typeof(EventScope)] = "each member is its own meaning",
		[typeof(EventSessionState)] = "each member is its own meaning",
		[typeof(ExecutionContextKind)] = "each member is its own meaning",
		[typeof(ExternalPlatform)] = "each member is its own meaning",
		[typeof(ExternalSecurity)] = "each member is its own meaning",
		[typeof(ExtractField)] = "each member is its own meaning",
		[typeof(FetchOrientationKind)] = "mixed: NEXT / FORWARD (with no count), PRIOR / BACKWARD (PG docs FETCH: FORWARD \"same as NEXT\", BACKWARD \"same as PRIOR\"). The kind and the spelling …",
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
		[typeof(IdentifierStyle)] = "each member is its own meaning",
		[typeof(IdentityGeneration)] = "each member is its own meaning",
		[typeof(IdentityRestart)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(IndexClustering)] = "each member is its own meaning",
		[typeof(IndexStorage)] = "each member is its own meaning",
		[typeof(IsolationLevel)] = "each member is its own meaning",
		[typeof(JoinHint)] = "each member is its own meaning",
		[typeof(JoinKind)] = "each member is its own meaning",
		[typeof(JsonEncoding)] = "each member is its own meaning",
		[typeof(JsonExistsErrorBehavior)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(JsonKeyUniqueness)] = "mixed: WITH UNIQUE / WITH UNIQUE KEYS, WITHOUT UNIQUE / WITHOUT UNIQUE KEYS. The kind and the spelling share one enum: slotting it would drop the kind; a …",
		[typeof(JsonMethodKind)] = "each member is its own meaning",
		[typeof(JsonMode)] = "each member is its own meaning",
		[typeof(JsonNullHandling)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(JsonPathBinaryOperator)] = "each member is its own meaning",
		[typeof(JsonPathComparisonOperator)] = "mixed: != (NotEqualBang) / <> (NotEqual). The kind and the spelling share one enum: slotting it would drop the kind; a split is a type change, outside this task",
		[typeof(JsonPathLiteralKind)] = "each member is its own meaning",
		[typeof(JsonPathMode)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(JsonPathUnaryOperator)] = "each member is its own meaning",
		[typeof(JsonPathVariableKind)] = "each member is its own meaning",
		[typeof(JsonPredicateType)] = "each member is its own meaning",
		[typeof(JsonQueryBehavior)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(JsonQuotesBehavior)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(JsonTableDefaultInnerOuter)] = "each member is its own meaning",
		[typeof(JsonTableDefaultUnionCross)] = "each member is its own meaning",
		[typeof(JsonTableErrorBehavior)] = "each member is its own meaning",
		[typeof(JsonWrapperBehavior)] = "mixed: WITH / WITH ARRAY / WITH UNCONDITIONAL [ARRAY], WITHOUT / WITHOUT ARRAY; and null is WITHOUT. The kind and the spelling share one enum: slotting it …",
		[typeof(KeyPlaceKind)] = "each member is its own meaning",
		[typeof(KillOption)] = "each member is its own meaning",
		[typeof(LengthFunction)] = "mixed: CHAR_LENGTH / CHARACTER_LENGTH. The kind and the spelling share one enum: slotting it would drop the kind; a split is a type change, outside this task",
		[typeof(LengthUnit)] = "each member is its own meaning",
		[typeof(LikeKind)] = "each member is its own meaning",
		[typeof(LockMode)] = "each member is its own meaning",
		[typeof(LockWait)] = "each member is its own meaning",
		[typeof(LockingMode)] = "each member is its own meaning",
		[typeof(DotGram.Sql.Ast.MatchType)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(MemberAccessKind)] = "each member is its own meaning",
		[typeof(MethodModifier)] = "each member is its own meaning",
		[typeof(MultisetOperator)] = "each member is its own meaning",
		[typeof(NormalForm)] = "each member is its own meaning",
		[typeof(NullCallMode)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(NullDistinctness)] = "each member is its own meaning",
		[typeof(NullOrdering)] = "each member is its own meaning",
		[typeof(NullTreatment)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(NumericLiteralKind)] = "each member is its own meaning",
		[typeof(NumericTypeKind)] = "mixed: INT/INTEGER/INT4, DEC/DECIMAL, FLOAT8/DOUBLE PRECISION, INT2/SMALLINT… are members beside the kinds. The kind and the spelling share one enum: …",
		[typeof(ObjectKind)] = "each member is its own meaning",
		[typeof(OrderingForm)] = "each member is its own meaning",
		[typeof(OverrideKind)] = "each member is its own meaning",
		[typeof(PadCharacteristic)] = "each member is its own meaning",
		[typeof(ParameterKind)] = "each member is its own meaning",
		[typeof(ParameterMode)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(ParameterStyleKind)] = "each member is its own meaning",
		[typeof(PassThroughMode)] = "each member is its own meaning",
		[typeof(PeriodKind)] = "each member is its own meaning",
		[typeof(PeriodOperator)] = "each member is its own meaning",
		[typeof(PlacementKind)] = "each member is its own meaning",
		[typeof(PopulationAction)] = "each member is its own meaning",
		[typeof(PopulationKind)] = "each member is its own meaning",
		[typeof(PrivilegeKind)] = "each member is its own meaning",
		[typeof(PrivilegeObjectKind)] = "each member is its own meaning",
		[typeof(Quantifier)] = "mixed: SOME / ANY (one quantifier in the standard and every dialect). The kind and the spelling share one enum: slotting it would drop the kind; a split is …",
		[typeof(QueryHintPhrase)] = "each member is its own meaning",
		[typeof(RangeSide)] = "each member is its own meaning",
		[typeof(ReferenceGeneration)] = "each member is its own meaning",
		[typeof(ReferentialAction)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(RegexFunction)] = "each member is its own meaning",
		[typeof(RegexPositionStartOrAfter)] = "each member is its own meaning",
		[typeof(ResultOption)] = "each member is its own meaning",
		[typeof(ResultSetsKind)] = "each member is its own meaning",
		[typeof(RevokeOption)] = "each member is its own meaning",
		[typeof(RoutineKind)] = "each member is its own meaning",
		[typeof(RowMarkerKind)] = "each member is its own meaning",
		[typeof(RowPatternInitial)] = "each member is its own meaning",
		[typeof(RowPatternQuantifierKind)] = "each member is its own meaning",
		[typeof(RowPatternSemantics)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(RowPatternSkipKind)] = "each member is its own meaning",
		[typeof(RowsPerMatch)] = "mixed: ALL ROWS PER MATCH / ALL ROWS PER MATCH SHOW EMPTY MATCHES (the standard's default). The kind and the spelling share one enum: slotting it would drop …",
		[typeof(SampleMethod)] = "each member is its own meaning",
		[typeof(SampleUnit)] = "each member is its own meaning",
		[typeof(SavepointLevelKind)] = "each member is its own meaning",
		[typeof(SearchOrder)] = "each member is its own meaning",
		[typeof(SecurableClass)] = "each member is its own meaning",
		[typeof(SetOperator)] = "each member is its own meaning",
		[typeof(SetQuantifier)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(SetScope)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(SortDirection)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(SpatialTessellation)] = "each member is its own meaning",
		[typeof(SqlConditionMajor)] = "each member is its own meaning",
		[typeof(SqlDataAccess)] = "each member is its own meaning",
		[typeof(SqlSecurity)] = "each member is its own meaning",
		[typeof(StandardStream)] = "each member is its own meaning",
		[typeof(StatementInformationItemName)] = "each member is its own meaning",
		[typeof(StatisticsKind)] = "each member is its own meaning",
		[typeof(StringLiteralKind)] = "each member is its own meaning",
		[typeof(TableCommitAction)] = "each member is its own meaning",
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
		[typeof(TriggerGranularity)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(TriggerScope)] = "each member is its own meaning",
		[typeof(TriggerTime)] = "each member is its own meaning",
		[typeof(TrimSpecification)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(UnaryOperator)] = "each member is its own meaning",
		[typeof(UniqueKind)] = "each member is its own meaning",
		[typeof(UserTypeCastKind)] = "each member is its own meaning",
		[typeof(VectorBaseType)] = "each member is its own meaning",
		[typeof(WaitForKind)] = "each member is its own meaning",
		[typeof(WebMethodAction)] = "each member is its own meaning",
		[typeof(WildcardKind)] = "each member is its own meaning",
		[typeof(WindowBoundKind)] = "each member is its own meaning",
		[typeof(WindowFrameExclusion)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(WindowFrameUnit)] = "each member is its own meaning",
		[typeof(WithDataMode)] = "default: the default written against left out: the same meaning, but other members are meaning. Needs a normalised compared field (as FetchRowWord), not …",
		[typeof(XmlIndexFor)] = "each member is its own meaning",
		[typeof(XmlMode)] = "each member is its own meaning",
		[typeof(XmlTypeModifier)] = "each member is its own meaning",
	};

	/// <summary>Flags and worded properties that are meaning, each with why.</summary>
	static readonly Dictionary<(Type Record, string Property), string> MeaningFlags = new()
	{
		[(typeof(ActivationSetting.Status), nameof(ActivationSetting.Status.On))] = "the value set",
		[(typeof(AlterColumnAction.Property), nameof(AlterColumnAction.Property.Add))] = "ALTER TABLE (Transact-SQL). ADD or DROP one of a column's properties: ADD ROWGUIDCOL, DROP PERSISTED, ADD MASKED WITH (FUNCTION = …",
		[(typeof(AlterDatabaseAction.Modify), nameof(AlterDatabaseAction.Modify.ManualCutover))] = "ALTER DATABASE (Transact-SQL), the Azure syntax. MODIFY (edition options) [WITH MANUAL_CUTOVER].",
		[(typeof(AlterTableAction.AlterConstraint), nameof(AlterTableAction.AlterConstraint.Enforced))] = "ENFORCED against NOT ENFORCED: whether the constraint is checked",
		[(typeof(AlterTableAction.ChangeTracking), nameof(AlterTableAction.ChangeTracking.Enable))] = "the value set",
		[(typeof(AlterTableAction.CheckConstraints), nameof(AlterTableAction.CheckConstraints.All))] = "all against the ones named",
		[(typeof(AlterTableAction.DropColumn), nameof(AlterTableAction.DropColumn.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(AlterTableAction.DropConstraint), nameof(AlterTableAction.DropConstraint.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(AlterTableAction.FileTableNamespace), nameof(AlterTableAction.FileTableNamespace.Enable))] = "the value set",
		[(typeof(AlterTableAction.Rebuild), nameof(AlterTableAction.Rebuild.All))] = "PARTITION = ALL against no PARTITION: the per-partition options (DATA_COMPRESSION ON PARTITIONS) are read only with the former",
		[(typeof(AlterTableAction.Triggers), nameof(AlterTableAction.Triggers.All))] = "all against the ones named",
		[(typeof(AlterTableAction.Triggers), nameof(AlterTableAction.Triggers.Enable))] = "the value set",
		[(typeof(AlterTypeAction.AddMethod), nameof(AlterTypeAction.AddMethod.Overriding))] = "OVERRIDING: the method replaces an inherited one",
		[(typeof(Argument), nameof(Argument.NamedAssignment))] = "named against positional; it is set exactly when Name is (the writer refuses the rest)",
		[(typeof(Argument), nameof(Argument.Variadic))] = "Function Calls. VARIADIC arr, an array spread over the variadic parameters.",
		[(typeof(Assignment), nameof(Assignment.Parenthesized))] = "(a) = (1) assigns from a row, a = (1) a value (the record's own doc)",
		[(typeof(AsymmetricKeySource.File), nameof(AsymmetricKeySource.File.Executable))] = "EXECUTABLE before FILE: the file is an executable, which holds the key's public part.",
		[(typeof(CertificateChange.ActiveForBeginDialog), nameof(CertificateChange.ActiveForBeginDialog.On))] = "the value set",
		[(typeof(CertificateSource.File), nameof(CertificateSource.File.Executable))] = "EXECUTABLE before FILE: the file is an executable, which holds the key's public part.",
		[(typeof(ColumnOption.Default), nameof(ColumnOption.Default.WithValues))] = "ALTER TABLE (Transact-SQL). DEFAULT 1 WITH VALUES: the rows already there take the value, said where a column is added.",
		[(typeof(CommonTableExpression), nameof(CommonTableExpression.Materialized))] = "WITH Queries. AS MATERIALIZED (true), AS NOT MATERIALIZED (false); null where neither was written.",
		[(typeof(ConnectionTarget), nameof(ConnectionTarget.Default))] = "CONNECT TO DEFAULT: the default connection, not a named one",
		[(typeof(ConstraintCharacteristics), nameof(ConstraintCharacteristics.Deferrable))] = "default: null and false: NOT DEFERRABLE is the default; true is meaning",
		[(typeof(ConstraintCharacteristics), nameof(ConstraintCharacteristics.Enforced))] = "default: null and true: ENFORCED is the default; false is meaning",
		[(typeof(Constraint.Check), nameof(Constraint.Check.NotForReplication))] = "table_constraint (Transact-SQL). CHECK NOT FOR REPLICATION (…).",
		[(typeof(Constraint.Connection), nameof(Constraint.Connection.OnDeleteCascade))] = "CREATE TABLE (SQL Graph). CONNECTION (a TO b, …) [ON DELETE CASCADE], which node tables an edge may join.",
		[(typeof(Constraint.Default), nameof(Constraint.Default.WithValues))] = "ALTER TABLE (Transact-SQL). DEFAULT 1 WITH VALUES: the rows already there take the value, said where a column is added.",
		[(typeof(Constraint), nameof(Constraint.NoInherit))] = "CREATE TABLE, ALTER TABLE. NO INHERIT: a CHECK or NOT NULL constraint the table's children do not take.",
		[(typeof(Constraint), nameof(Constraint.NotValid))] = "ALTER TABLE, CREATE TABLE. NOT VALID: the rows already there are not checked.",
		[(typeof(CorrespondingClause), nameof(CorrespondingClause.By))] = "CORRESPONDING BY (list) against all common columns",
		[(typeof(CursorProperties), nameof(CursorProperties.Binary))] = "DECLARE. BINARY: the rows in binary form.",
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
		[(typeof(Expression.Invocation), nameof(Expression.Invocation.GraphPath))] = "SHORTEST_PATH (Transact-SQL). WITHIN GROUP (GRAPH PATH): the aggregate is taken over the nodes of an arbitrary-length MATCH …",
		[(typeof(Expression.Invocation), nameof(Expression.Invocation.WithoutParentheses))] = "a row pattern measure m OVER w against a call m() OVER w: a measure is no function",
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
		[(typeof(Expression.OdbcEscape), nameof(Expression.OdbcEscape.Called))] = "unsure: {fn f()} / {fn f}: no reference page says the ODBC driver reads both as one call; not probed",
		[(typeof(Expression.Parse), nameof(Expression.Parse.Try))] = "TRY_ returns NULL where the other raises",
		[(typeof(Expression.Regex), nameof(Expression.Regex.AllOccurrences))] = "all against the ones named",
		[(typeof(Expression.SubmultisetOf), nameof(Expression.SubmultisetOf.Not))] = "negation",
		[(typeof(Expression.TableArgument), nameof(Expression.TableArgument.TableKeyword))] = "unsure: TABLE (t) / a call: whether the call form is the same argument is not shown by the BNF alone",
		[(typeof(FetchOrientation), nameof(FetchOrientation.All))] = "all against the ones named",
		[(typeof(FileGroup), nameof(FileGroup.Default))] = "CREATE DATABASE (Transact-SQL). DEFAULT: the filegroup new objects go to.",
		[(typeof(FullTextAlteration.AlterColumn), nameof(FullTextAlteration.AlterColumn.Add))] = "ALTER FULLTEXT INDEX (Transact-SQL). ALTER COLUMN c {ADD / DROP} STATISTICAL_SEMANTICS: the column by its name alone.",
		[(typeof(FullTextAlteration.SetSearchPropertyList), nameof(FullTextAlteration.SetSearchPropertyList.Off))] = "the value set",
		[(typeof(FullTextAlteration.SetStopList), nameof(FullTextAlteration.SetStopList.Off))] = "the value set",
		[(typeof(FullTextAlteration.SetStopList), nameof(FullTextAlteration.SetStopList.System))] = "ALTER FULLTEXT INDEX (Transact-SQL). SET STOPLIST [=] {OFF / SYSTEM / s}: one of the three.",
		[(typeof(FullTextCatalogAction.Rebuild), nameof(FullTextCatalogAction.Rebuild.AccentSensitivity))] = "ALTER FULLTEXT CATALOG (Transact-SQL). REBUILD [WITH ACCENT_SENSITIVITY = ON / OFF]; null where the sensitivity is unsaid.",
		[(typeof(FullTextIndexColumn), nameof(FullTextIndexColumn.StatisticalSemantics))] = "CREATE FULLTEXT INDEX (Transact-SQL). STATISTICAL_SEMANTICS.",
		[(typeof(GrantBody.Privileges), nameof(GrantBody.Privileges.AsPrincipal))] = "AS principal: the grantor",
		[(typeof(GrantBody.Privileges), nameof(GrantBody.Privileges.GrantOption))] = "GRANT (Transact-SQL). Object is nullable because T-SQL's ON is optional — a server permission is granted to a principal and names …",
		[(typeof(GrantBody.Privileges), nameof(GrantBody.Privileges.HierarchyOption))] = "GRANT (Transact-SQL). Object is nullable because T-SQL's ON is optional — a server permission is granted to a principal and names …",
		[(typeof(GrantBody.Roles), nameof(GrantBody.Roles.AdminOption))] = "WITH ADMIN OPTION: the grantee may grant the role on",
		[(typeof(GraphNode), nameof(GraphNode.LastNode))] = "MATCH (SQL Graph). A node: the alias or one-part name of a node table, or LAST_NODE (x).",
		[(typeof(GraphPattern.ShortestPath), nameof(GraphPattern.ShortestPath.AnchorLast))] = "unsure: anchor first / anchor last: the page describes two patterns, which may anchor different ends; not probed (needs graph tables)",
		[(typeof(GroupByClause), nameof(GroupByClause.AllKeyword))] = "T-SQL GROUP BY ALL keeps the groups the WHERE emptied (D GROUP BY)",
		[(typeof(GroupingElement.Ordinary), nameof(GroupingElement.Ordinary.DistributedAggregation))] = "GROUP BY (Transact-SQL), Azure Synapse's. GROUP BY c WITH (DISTRIBUTED_AGG): the grouping column's rows are moved to be aggregated …",
		[(typeof(GroupingElement.Ordinary), nameof(GroupingElement.Ordinary.Parenthesized))] = "(a, b) is one grouping set of two columns where a, b is two elements: the same in a plain GROUP BY, not inside ROLLUP or CUBE",
		[(typeof(HostParameterDeclaration.Parameter), nameof(HostParameterDeclaration.Parameter.Locator))] = "AS LOCATOR: passed as a locator, not a value",
		[(typeof(IndexAlteration.Rebuild), nameof(IndexAlteration.Rebuild.AllPartitions))] = "as Rebuild.All",
		[(typeof(IndexDefinition), nameof(IndexDefinition.Unique))] = "UNIQUE: duplicates are refused",
		[(typeof(JsonTableDefinition), nameof(JsonTableDefinition.Primitive))] = "JSON_TABLE_PRIMITIVE is another function",
		[(typeof(Limit), nameof(Limit.Percent))] = "FETCH FIRST n PERCENT ROWS ONLY.",
		[(typeof(Limit), nameof(Limit.WithTies))] = "WITH TIES rather than ONLY.",
		[(typeof(ListaggOverflow), nameof(ListaggOverflow.Truncate))] = "TRUNCATE against ERROR on overflow",
		[(typeof(ListaggOverflow), nameof(ListaggOverflow.WithCount))] = "WITH COUNT against WITHOUT COUNT: whether the count of dropped values is appended",
		[(typeof(LiteralValue.BitString), nameof(LiteralValue.BitString.Hexadecimal))] = "moved out of [Spelling] by the first census: the same body read as hexits or bits",
		[(typeof(LoginSource.Password), nameof(LoginSource.Password.Hashed))] = "HASHED, after the value: the value is a hash.",
		[(typeof(LoginSource.Password), nameof(LoginSource.Password.MustChange))] = "MUST_CHANGE, after the value or after HASHED.",
		[(typeof(MasterKeyChange.Regenerate), nameof(MasterKeyChange.Regenerate.Force))] = "FORCE before REGENERATE.",
		[(typeof(MergeInsertAction), nameof(MergeInsertAction.DefaultValues))] = "MERGE (Transact-SQL). INSERT DEFAULT VALUES: a row of defaults; the writer refuses it with columns or values.",
		[(typeof(MergeInsertAction), nameof(MergeInsertAction.DoNothing))] = "MERGE. WHEN NOT MATCHED THEN DO NOTHING: no insert at all, and nothing else of the record.",
		[(typeof(MessageValidation.Named), nameof(MessageValidation.Named.Word))] = "the option's word itself, not how it was written",
		[(typeof(MethodSpecification), nameof(MethodSpecification.Overriding))] = "OVERRIDING: the method replaces an inherited one",
		[(typeof(MethodSpecification), nameof(MethodSpecification.SelfAsLocator))] = "SELF AS LOCATOR: the subject passed as a locator",
		[(typeof(MethodSpecification), nameof(MethodSpecification.SelfAsResult))] = "SELF AS RESULT: the method returns its subject",
		[(typeof(ObjectReference.OnTable), nameof(ObjectReference.OnTable.DomainWord))] = "COMMENT ON CONSTRAINT c ON DOMAIN d names a domain's constraint, ON t a table's",
		[(typeof(OptimizeForVariable), nameof(OptimizeForVariable.Unknown))] = "Query Hints (Transact-SQL). One variable of OPTIMIZE FOR (…): the variable, keeping its @, and the value it is optimised for, or …",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Locator))] = "AS LOCATOR: passed as a locator, not a value",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Nullable))] = "NULL / NOT NULL on a parameter: whether NULL may be passed",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.ReadOnly))] = "READONLY: a table-valued parameter that cannot be changed",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Result))] = "RESULT: the parameter is the function's result",
		[(typeof(ParameterDefinition), nameof(ParameterDefinition.Varying))] = "VARYING: a cursor parameter whose result set varies",
		[(typeof(QuantifiedOperator.Like), nameof(QuantifiedOperator.Like.Not))] = "negation",
		[(typeof(QueueChange.Reorganize), nameof(QueueChange.Reorganize.LobCompaction))] = "default: null and ON: LOB_COMPACTION defaults to ON (D ALTER QUEUE … REORGANIZE); OFF is meaning",
		[(typeof(QueueOption.PoisonMessageHandling), nameof(QueueOption.PoisonMessageHandling.On))] = "the value set",
		[(typeof(QueueOption.Retention), nameof(QueueOption.Retention.On))] = "the value set",
		[(typeof(QueueOption.Status), nameof(QueueOption.Status.On))] = "the value set",
		[(typeof(ReferencesSpecification), nameof(ReferencesSpecification.NotForReplication))] = "column_constraint (Transact-SQL), table_constraint (Transact-SQL). NOT FOR REPLICATION.",
		[(typeof(ReturnsDefinition), nameof(ReturnsDefinition.CastFromLocator))] = "CAST FROM … AS LOCATOR: the result is cast from a locator",
		[(typeof(ReturnsDefinition), nameof(ReturnsDefinition.Locator))] = "AS LOCATOR: the result is a locator",
		[(typeof(ReturnsDefinition), nameof(ReturnsDefinition.OnlyPassThrough))] = "ONLY PASS THROUGH: the function returns only the columns passed through",
		[(typeof(ReturnsDefinition), nameof(ReturnsDefinition.TableKeyword))] = "RETURNS TABLE: a table function, not a scalar one",
		[(typeof(RevokeBody.Privileges), nameof(RevokeBody.Privileges.AsPrincipal))] = "AS principal: the grantor",
		[(typeof(RevokeBody.Roles), nameof(RevokeBody.Roles.AdminOptionFor))] = "ADMIN OPTION FOR: revokes the right to grant, not the role",
		[(typeof(RoutineCharacteristic.Deterministic), nameof(RoutineCharacteristic.Deterministic.Value))] = "the value set",
		[(typeof(RoutineDefinition), nameof(RoutineDefinition.ForReplication))] = "CREATE PROCEDURE (Transact-SQL). FOR REPLICATION.",
		[(typeof(RoutineDefinition), nameof(RoutineDefinition.SpecificMethod))] = "SPECIFIC METHOD: the method named by its specific name",
		[(typeof(RoutineDefinition), nameof(RoutineDefinition.StaticDispatch))] = "STATIC DISPATCH: the method chosen by the declared type",
		[(typeof(RoutineDesignator), nameof(RoutineDesignator.SpecificKeyword))] = "SPECIFIC f names a routine by its specific name, not its name",
		[(typeof(RowOrder), nameof(RowOrder.Unique))] = "BULK INSERT (Transact-SQL), OPENROWSET BULK (Transact-SQL). ORDER (c1 ASC, …) [UNIQUE]: the data is already sorted so.",
		[(typeof(RowPatternQuantifier), nameof(RowPatternQuantifier.Reluctant))] = "a reluctant quantifier matches as few rows as it can",
		[(typeof(RowsetColumn), nameof(RowsetColumn.AsJson))] = "OPENJSON, OPENXML, OPENROWSET BULK (Transact-SQL). A column of a rowset function's WITH (…) schema.",
		[(typeof(ScopedConfigurationAction.Set), nameof(ScopedConfigurationAction.Set.Secondary))] = "ALTER DATABASE SCOPED CONFIGURATION. FOR SECONDARY: set for the secondary replicas.",
		[(typeof(SecurityPolicyChange.State), nameof(SecurityPolicyChange.State.On))] = "the value set",
		[(typeof(SelectIntoTable), nameof(SelectIntoTable.Unlogged))] = "SELECT INTO. UNLOGGED.",
		[(typeof(SequenceOption.Cycle), nameof(SequenceOption.Cycle.Value))] = "the value set",
		[(typeof(SequenceOption.Logged), nameof(SequenceOption.Logged.Value))] = "the value set",
		[(typeof(SequenceOption.Max), nameof(SequenceOption.Max.No))] = "the value set",
		[(typeof(SequenceOption.Min), nameof(SequenceOption.Min.No))] = "the value set",
		[(typeof(ServiceMasterKeyChange.Regenerate), nameof(ServiceMasterKeyChange.Regenerate.Force))] = "FORCE before REGENERATE.",
		[(typeof(SetOption.IdentityInsert), nameof(SetOption.IdentityInsert.On))] = "the value set",
		[(typeof(SetOption.Offsets), nameof(SetOption.Offsets.Keyword))] = "which key word SET OFFSETS reports",
		[(typeof(SetOption.Offsets), nameof(SetOption.Offsets.On))] = "the value set",
		[(typeof(SetOption.Statistics), nameof(SetOption.Statistics.On))] = "the value set",
		[(typeof(SetOption.Switch), nameof(SetOption.Switch.On))] = "the value set",
		[(typeof(Statement.AddSignature), nameof(Statement.AddSignature.Counter))] = "ADD SIGNATURE (Transact-SQL). ADD [COUNTER] SIGNATURE TO [class ::] module BY signer, ….",
		[(typeof(Statement.AlterAssembly), nameof(Statement.AlterAssembly.DropAllFiles))] = "all against the ones named",
		[(typeof(Statement.AlterAssembly), nameof(Statement.AlterAssembly.UncheckedData))] = "ALTER ASSEMBLY (Transact-SQL). WITH UNCHECKED DATA.",
		[(typeof(Statement.AlterAssembly), nameof(Statement.AlterAssembly.Visibility))] = "ALTER ASSEMBLY (Transact-SQL). WITH VISIBILITY = ON / OFF.",
		[(typeof(Statement.AlterDatabase), nameof(Statement.AlterDatabase.Current))] = "ALTER DATABASE (Transact-SQL). CURRENT for the name: the database in use.",
		[(typeof(Statement.AlterIndex), nameof(Statement.AlterIndex.All))] = "all against the ones named",
		[(typeof(Statement.AlterResourceGovernor), nameof(Statement.AlterResourceGovernor.ReconfigureAfter))] = "a second statement, RECONFIGURE, that applies the change",
		[(typeof(Statement.BeginTransaction), nameof(Statement.BeginTransaction.Distributed))] = "BEGIN TRANSACTION, BEGIN DISTRIBUTED TRANSACTION (Transact-SQL). BEGIN [DISTRIBUTED] { TRAN / TRANSACTION } [ name [WITH MARK …",
		[(typeof(Statement.Commit), nameof(Statement.Commit.DelayedDurability))] = "default: null and false: D Control Transaction Durability — a COMMIT without the option is fully durable unless the database forces delayed durability, …",
		[(typeof(Statement.Copy), nameof(Statement.Copy.Program))] = "PROGRAM: the file is a command to run, not a path",
		[(typeof(Statement.CreateCast), nameof(Statement.CreateCast.AsAssignment))] = "AS ASSIGNMENT: the cast is applied in assignments without being asked",
		[(typeof(Statement.CreateCertificate), nameof(Statement.CreateCertificate.ActiveForBeginDialog))] = "default: null and ON: ACTIVE FOR BEGIN_DIALOG defaults to ON (D CREATE CERTIFICATE); OFF is meaning",
		[(typeof(Statement.CreateEventNotification), nameof(Statement.CreateEventNotification.FanIn))] = "CREATE EVENT NOTIFICATION (Transact-SQL). WITH FAN_IN.",
		[(typeof(Statement.CreateFullTextCatalog), nameof(Statement.CreateFullTextCatalog.AccentSensitivity))] = "CREATE FULLTEXT CATALOG (Transact-SQL). WITH ACCENT_SENSITIVITY = ON / OFF; null where unsaid.",
		[(typeof(Statement.CreateFullTextCatalog), nameof(Statement.CreateFullTextCatalog.Default))] = "CREATE FULLTEXT CATALOG (Transact-SQL). AS DEFAULT.",
		[(typeof(Statement.CreatePartitionScheme), nameof(Statement.CreatePartitionScheme.All))] = "all against the ones named",
		[(typeof(Statement.CreateSecurityPolicy), nameof(Statement.CreateSecurityPolicy.NotForReplication))] = "CREATE SECURITY POLICY (Transact-SQL). NOT FOR REPLICATION.",
		[(typeof(Statement.CreateTable), nameof(Statement.CreateTable.IfNotExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.CreateTable), nameof(Statement.CreateTable.SystemVersioning))] = "The standard's WITH SYSTEM VERSIONING was written.",
		[(typeof(Statement.CreateTable), nameof(Statement.CreateTable.Unlogged))] = "CREATE TABLE. UNLOGGED: a table whose rows are not written to the write-ahead log.",
		[(typeof(Statement.CreateTrigger), nameof(Statement.CreateTrigger.Append))] = "CREATE TRIGGER (Transact-SQL). WITH APPEND.",
		[(typeof(Statement.CreateTrigger), nameof(Statement.CreateTrigger.NotForReplication))] = "CREATE TRIGGER (Transact-SQL). NOT FOR REPLICATION.",
		[(typeof(Statement.CreateView), nameof(Statement.CreateView.Recursive))] = "RECURSIVE: the view may name itself",
		[(typeof(Statement.CreateXmlIndex), nameof(Statement.CreateXmlIndex.Primary))] = "CREATE XML INDEX (Transact-SQL). PRIMARY.",
		[(typeof(Statement.Deny), nameof(Statement.Deny.AsPrincipal))] = "AS principal: the grantor",
		[(typeof(Statement.Deny), nameof(Statement.Deny.Cascade))] = "DENY (Transact-SQL). DENY permission … [ON [class ::] securable] TO principal … [CASCADE] [AS principal]. The third of the three …",
		[(typeof(Statement.DisableTrigger), nameof(Statement.DisableTrigger.All))] = "all against the ones named",
		[(typeof(Statement.DropAggregate), nameof(Statement.DropAggregate.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropAssembly), nameof(Statement.DropAssembly.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropAssembly), nameof(Statement.DropAssembly.NoDependents))] = "DROP ASSEMBLY (Transact-SQL). DROP ASSEMBLY [IF EXISTS] a [,…n] [WITH NO DEPENDENTS].",
		[(typeof(Statement.DropAsymmetricKey), nameof(Statement.DropAsymmetricKey.RemoveProviderKey))] = "DROP ASYMMETRIC KEY (Transact-SQL). REMOVE PROVIDER KEY: the provider's key goes with it.",
		[(typeof(Statement.DropCast), nameof(Statement.DropCast.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropCollation), nameof(Statement.DropCollation.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropDatabase), nameof(Statement.DropDatabase.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropDefault), nameof(Statement.DropDefault.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropDomain), nameof(Statement.DropDomain.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropIndex), nameof(Statement.DropIndex.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropObject), nameof(Statement.DropObject.Concurrently))] = "DROP. DROP kind [CONCURRENTLY] [IF EXISTS] object, … [CASCADE / RESTRICT] for the kinds no record of the standard's or …",
		[(typeof(Statement.DropObject), nameof(Statement.DropObject.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropRole), nameof(Statement.DropRole.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropRoutine), nameof(Statement.DropRoutine.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropRule), nameof(Statement.DropRule.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropSchema), nameof(Statement.DropSchema.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropSecurityPolicy), nameof(Statement.DropSecurityPolicy.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropSequence), nameof(Statement.DropSequence.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropSignature), nameof(Statement.DropSignature.Counter))] = "DROP SIGNATURE (Transact-SQL). DROP [COUNTER] SIGNATURE FROM m BY ….",
		[(typeof(Statement.DropSymmetricKey), nameof(Statement.DropSymmetricKey.RemoveProviderKey))] = "DROP SYMMETRIC KEY (Transact-SQL). REMOVE PROVIDER KEY: the provider's key goes with it.",
		[(typeof(Statement.DropSynonym), nameof(Statement.DropSynonym.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropTable), nameof(Statement.DropTable.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropTrigger), nameof(Statement.DropTrigger.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropType), nameof(Statement.DropType.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropUser), nameof(Statement.DropUser.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropView), nameof(Statement.DropView.IfExists))] = "error against no error when the object is missing or there",
		[(typeof(Statement.DropView), nameof(Statement.DropView.Materialized))] = "DROP MATERIALIZED VIEW. The views are materialized ones.",
		[(typeof(Statement.EnableTrigger), nameof(Statement.EnableTrigger.All))] = "all against the ones named",
		[(typeof(Statement.EndConversation), nameof(Statement.EndConversation.Cleanup))] = "END CONVERSATION (Transact-SQL). WITH CLEANUP: ended without telling the other side.",
		[(typeof(Statement.ExecuteAs), nameof(Statement.ExecuteAs.NoRevert))] = "EXECUTE AS (Transact-SQL). WITH NO REVERT.",
		[(typeof(Statement.KillQueryNotificationSubscription), nameof(Statement.KillQueryNotificationSubscription.All))] = "all against the ones named",
		[(typeof(Statement.LockTable), nameof(Statement.LockTable.NoWait))] = "NOWAIT: fails at once rather than waiting for the lock",
		[(typeof(Statement.ReadText), nameof(Statement.ReadText.HoldLock))] = "READTEXT (Transact-SQL). READTEXT t.c @ptr 0 10 [HOLDLOCK]: part of a text, ntext or image value read through its pointer, from an …",
		[(typeof(Statement.Reconfigure), nameof(Statement.Reconfigure.Override))] = "RECONFIGURE (Transact-SQL). RECONFIGURE [WITH OVERRIDE].",
		[(typeof(StatementReference), nameof(StatementReference.Global))] = "GLOBAL: the prepared statement of the session",
		[(typeof(StatementReference), nameof(StatementReference.Local))] = "LOCAL: the prepared statement of the module",
		[(typeof(Statement.RestoreMasterKey), nameof(Statement.RestoreMasterKey.Force))] = "RESTORE MASTER KEY (Transact-SQL). FORCE.",
		[(typeof(Statement.RestoreServiceMasterKey), nameof(Statement.RestoreServiceMasterKey.Force))] = "RESTORE SERVICE MASTER KEY (Transact-SQL). FORCE.",
		[(typeof(Statement.RestoreSymmetricKey), nameof(Statement.RestoreSymmetricKey.Force))] = "RESTORE SYMMETRIC KEY (Transact-SQL). FORCE.",
		[(typeof(Statement.Return), nameof(Statement.Return.NullKeyword))] = "RETURN NULL returns a value, RETURN alone none (standard <return value>; T-SQL bare RETURN)",
		[(typeof(Statement.SetCollation), nameof(Statement.SetCollation.NoCollation))] = "SET NO COLLATION: drops the collation",
		[(typeof(Statement.SetParameter), nameof(Statement.SetParameter.FromCurrent))] = "SET name FROM CURRENT: the value the session has now, for the transaction; the values are then empty.",
		[(typeof(Statement.SetRole), nameof(Statement.SetRole.None))] = "SET ROLE NONE: no role",
		[(typeof(Statement.SetTimeZone), nameof(Statement.SetTimeZone.Local))] = "SET TIME ZONE LOCAL: the default time zone, not a value",
		[(typeof(Statement.SetTransaction), nameof(Statement.SetTransaction.Local))] = "SET TRANSACTION ISOLATION LEVEL (Transact-SQL). Tran is the word written where the page publishes TRAN for TRANSACTION.",
		[(typeof(Statement.SetUser), nameof(Statement.SetUser.NoReset))] = "SETUSER (Transact-SQL). WITH NORESET.",
		[(typeof(Statement.Shutdown), nameof(Statement.Shutdown.NoWait))] = "SHUTDOWN (Transact-SQL). SHUTDOWN [WITH NOWAIT].",
		[(typeof(Statement.UpdateText), nameof(Statement.UpdateText.Bulk))] = "UPDATETEXT (Transact-SQL). UPDATETEXT [BULK] t.c @ptr [TIMESTAMP = 0x…] offset length [WITH LOG] [data / t2.c2 @ptr2]: part of the …",
		[(typeof(Statement.UpdateText), nameof(Statement.UpdateText.Log))] = "UPDATETEXT (Transact-SQL). UPDATETEXT [BULK] t.c @ptr [TIMESTAMP = 0x…] offset length [WITH LOG] [data / t2.c2 @ptr2]: part of the …",
		[(typeof(Statement.WriteText), nameof(Statement.WriteText.Bulk))] = "WRITETEXT (Transact-SQL). WRITETEXT [BULK] t.c @ptr [TIMESTAMP = 0x…] [WITH LOG] [data]: the value replaced through its pointer. …",
		[(typeof(Statement.WriteText), nameof(Statement.WriteText.Log))] = "WRITETEXT (Transact-SQL). WRITETEXT [BULK] t.c @ptr [TIMESTAMP = 0x…] [WITH LOG] [data]: the value replaced through its pointer. …",
		[(typeof(StopListAction.Add), nameof(StopListAction.Add.Word))] = "the option's word itself, not how it was written",
		[(typeof(StopListAction.Drop), nameof(StopListAction.Drop.Word))] = "the option's word itself, not how it was written",
		[(typeof(TableSource.ChangeTableChanges), nameof(TableSource.ChangeTableChanges.ForceSeek))] = "CHANGETABLE (Transact-SQL) (no syntax block in syntax.md). CHANGETABLE (CHANGES t, @v [, FORCESEEK]): the rows of the table …",
		[(typeof(TableSource.ChangeTableVersion), nameof(TableSource.ChangeTableVersion.ForceSeek))] = "CHANGETABLE (Transact-SQL) (no syntax block in syntax.md). CHANGETABLE (VERSION t, (a, b), (1, 2) [, FORCESEEK]): the latest …",
		[(typeof(TableSource.Function), nameof(TableSource.Function.WithOrdinality))] = "SELECT (FROM Clause). WITH ORDINALITY after the function: a column numbering its rows.",
		[(typeof(TableSource.Join), nameof(TableSource.Join.Natural))] = "NATURAL was written.",
		[(typeof(TableSource.Named), nameof(TableSource.Named.ForPath))] = "MATCH (SQL Graph). FOR PATH, after the table's version and before its alias: the table is read as the nodes or edges of an …",
		[(typeof(TableSource.Named), nameof(TableSource.Named.Only))] = "The standard's ONLY (t): the table without its subtables.",
		[(typeof(TableSource.RowsFrom), nameof(TableSource.RowsFrom.WithOrdinality))] = "SELECT (FROM Clause). ROWS FROM (f(x), g(y) AS (a int)): several functions side by side, each row made of one row from each, …",
		[(typeof(TableSource.Subquery), nameof(TableSource.Subquery.ForPath))] = "MATCH (SQL Graph). FOR PATH after the bracketed query, before its alias.",
		[(typeof(TableSource.Subquery), nameof(TableSource.Subquery.Lateral))] = "LATERAL lets the subquery name the FROM items before it (PG docs SELECT)",
		[(typeof(TableSource.Unnest), nameof(TableSource.Unnest.WithOrdinality))] = "WITH ORDINALITY: a column numbering the rows",
		[(typeof(TopClause), nameof(TopClause.Percent))] = "TOP (Transact-SQL). A TOP before a select list or a data change statement's target; With is what its WITH says, null where none …",
		[(typeof(TransactionMode.Deferrable), nameof(TransactionMode.Deferrable.Not))] = "negation",
		[(typeof(TransformAlterAction), nameof(TransformAlterAction.Add))] = "ADD against DROP",
		[(typeof(TransformGroupCharacteristic), nameof(TransformGroupCharacteristic.DefaultGroup))] = "DEFAULT TRANSFORM GROUP against a type's group",
		[(typeof(TriggerAction), nameof(TriggerAction.AtomicBlock))] = "BEGIN ATOMIC … END is a block of statements run as one",
		[(typeof(TypeTest), nameof(TypeTest.Only))] = "ONLY: the exact type, not a subtype",
		[(typeof(UpdatabilityClause), nameof(UpdatabilityClause.ReadOnly))] = "DECLARE CURSOR (Transact-SQL). Underscored is READ_ONLY, which the ISO form of that page publishes where the standard and T-SQL's …",
		[(typeof(UserTypeOption.Final), nameof(UserTypeOption.Final.Value))] = "the value set",
		[(typeof(UserTypeOption.Instantiable), nameof(UserTypeOption.Instantiable.Value))] = "the value set",
		[(typeof(WithClause), nameof(WithClause.Recursive))] = "WITH RECURSIVE: the queries may name themselves",
		[(typeof(WorkloadPool), nameof(WorkloadPool.External))] = "CREATE WORKLOAD GROUP (Transact-SQL), ALTER WORKLOAD GROUP (Transact-SQL). One pool a workload group is used in: a resource pool …",
	};
}
