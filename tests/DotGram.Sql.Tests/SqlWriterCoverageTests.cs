using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

using DotGram.Sql.Ast;
using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

namespace DotGram.Sql.Tests;

// Inside this namespace an unqualified name is the OLD tree's, since `DotGram.Sql` encloses
// `DotGram.Sql.Tests`. Both trees have an `Expression`, a `DataType` and a `Statement`, so the names
// are bound here as Both.cs binds them. This is the hazard SKILL.md names as "two trees with the
// same names", met from inside the repository rather than by a consumer.
using DataType = DotGram.Sql.Ast.DataType;
using Expression = DotGram.Sql.Ast.Expression;
using Identifier = DotGram.Sql.Ast.Identifier;
using LiteralValue = DotGram.Sql.Ast.LiteralValue;
using QualifiedName = DotGram.Sql.Ast.QualifiedName;
using Query = DotGram.Sql.Ast.Query;
using Statement = DotGram.Sql.Ast.Statement;

/// <summary>
/// That the writer has text for every value of every enum it prints, and that every flag it is given
/// changes what it prints.
/// </summary>
/// <remarks>
/// <para>
/// Written because it was not there. <c>SqlWriter</c> ends seventeen switches in a catch-all that
/// returns a literal and throws nowhere, so a value added to one of those enums printed as the last
/// arm: <c>ComparisonOperator.NotLess</c> and <c>NotGreater</c>, added on 2026-09-26, both wrote as
/// <c>&gt;=</c>. Valid SQL with another meaning, which a round trip accepts as readily as the right
/// text, and nothing failed because nothing built those values yet.
/// </para>
/// <para>
/// So: every value of a covered enum writes something, and no two values of one enum write the same
/// text unless this file says which two and why. A flag is the same defect wearing different clothes
/// — an arm nothing reaches and a flag nothing reads are both a fact the tree holds and the text
/// loses — so each one is asserted to change the output.
/// </para>
/// </remarks>
public sealed class SqlWriterCoverageTests
{
	static readonly Expression A = new Expression.Reference(new QualifiedName([new Identifier("a")]));
	static readonly Expression B = new Expression.Reference(new QualifiedName([new Identifier("b")]));

	static readonly RoutineDesignator Routine =
		new(RoutineKind.Procedure, new QualifiedName([new Identifier("p")]));

	static readonly TransactionName Saved = new(new Identifier("s"));

	static readonly QualifiedName T = new([new Identifier("t")]);
	static readonly QualifiedName U = new([new Identifier("u")]);

	/// <summary><c>@p</c>, which every value of a text statement may be.</summary>
	static readonly Expression P = new Expression.Variable(new Identifier("@p"));

	/// <summary><c>SELECT a FROM</c> the source given.</summary>
	static Query.Select Joined(TableSource source)
	{
		return Selected with { From = new FromClause([source]) };
	}

	/// <summary><c>SELECT a FROM t TABLESAMPLE …</c>, with SYSTEM written or left out, and the unit given.</summary>
	static Query.Select Sampled(bool omitted, SampleUnit? unit = null)
	{
		return Joined(new TableSource.Named(T)
		{
			Sample = new SampleClause(SampleMethod.System, A) { MethodOmitted = omitted, Unit = unit },
		});
	}

	/// <summary><c>SELECT a WHERE MATCH (…)</c> over the patterns given.</summary>
	static Query.Select Matched(params GraphPattern[] patterns)
	{
		return Selected with { Where = new Expression.GraphMatch([.. patterns]) };
	}

	static GraphNode Node(string alias, bool last = false)
	{
		return new GraphNode(new Identifier(alias), last);
	}

	/// <summary><c>SHORTEST_PATH (a(-(e)->b)+)</c>, or with the anchor last, and the quantifier and step node given.</summary>
	static GraphPattern.ShortestPath Shortest(GraphQuantifier quantifier, bool anchorLast = false, GraphNode? step = null)
	{
		return new GraphPattern.ShortestPath(Node("a"), [new GraphStep(new GraphEdge(new Identifier("e"), GraphDirection.Right), step ?? Node("b"))], quantifier, anchorLast);
	}

	/// <summary><c>a = 1</c>, an assignment of SET.</summary>
	static Assignment Assigned()
	{
		return new Assignment([new AssignmentTarget(new QualifiedName([new Identifier("a")]))], B);
	}

	/// <summary><c>CREATE TABLE t (…)</c> of the kind and with the elements given, or of one column <c>c INT</c>.</summary>
	static Statement.CreateTable Tabled(TableKind? kind, params TableElement[] elements)
	{
		return new Statement.CreateTable
		{
			Name     = T,
			Contents = new TableContents.Elements(elements.Length > 0 ? [.. elements] : [IntColumn()]),
			Kind     = kind,
		};
	}

	/// <summary><c>c INT</c>, with the T-SQL options given.</summary>
	static TableElement.Column IntColumn(params ColumnOption[] options)
	{
		return new TableElement.Column(new ColumnDefinition(new Identifier("c"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null, [], null) { Options = [.. options] });
	}

	static TableElement.Column Optioned(ColumnOption option)
	{
		return IntColumn(option);
	}

	static TableElement.Index Indexed(IndexDefinition index)
	{
		return new TableElement.Index(index with { Columns = index.Columns.Count > 0 ? index.Columns : [new IndexElement(A)] });
	}

	/// <summary><c>PRIMARY KEY (a) WITH (FILLFACTOR = 80)</c>, the brackets left out or not.</summary>
	static TableElement.TableConstraint Keyed(bool unbracketed)
	{
		return new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, [])
		{
			Keys               = [new SortItem(A)],
			Options            = [new Option(new Identifier("FILLFACTOR"), new LiteralValue.Numeric("80", NumericLiteralKind.DecimalInteger), [])],
			OptionsUnbracketed = unbracketed,
		});
	}

	static readonly Identifier I = new("i");
	static readonly LiteralValue One = new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger);

	/// <summary><c>CREATE TABLE t (a INT GENERATED ALWAYS AS IDENTITY (option))</c>, for a sequence option's spelling.</summary>
	static Statement.CreateTable Identified(SequenceOption option)
	{
		return new Statement.CreateTable
		{
			Name     = T,
			Contents = new TableContents.Elements([new TableElement.Column(new ColumnDefinition(new Identifier("a"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, new ColumnGeneration.Identity(IdentityGeneration.Always, [option]), [], null))]),
		};
	}
	static readonly Identifier C = new("c");

	/// <summary><c>CREATE INDEX i ON t (a)</c>, the index given its key if it has none.</summary>
	static Statement.CreateIndex Created(IndexDefinition index)
	{
		return new Statement.CreateIndex(T, index.Storage is null && index.Columns.Count == 0 ? index with { Columns = [new IndexElement(A)] } : index);
	}

	static Statement.CreateStatistics StatsWith(params Option[] options)
	{
		return new Statement.CreateStatistics(T, new Identifier("s"), [C]) { Options = [.. options] };
	}

	static Statement.UpdateStatistics UpdateWith(params Option[] options)
	{
		return new Statement.UpdateStatistics(T) { Options = [.. options] };
	}

	static Statement.CreateFullTextIndex TextWith(params Option[] options)
	{
		return new Statement.CreateFullTextIndex(T, [], I) { Options = [.. options] };
	}

	static Statement.CreateSpatialIndex SpatialWith(params Option[] options)
	{
		return new Statement.CreateSpatialIndex(T, I, C) { Options = [.. options] };
	}

	static Statement.CreateXmlIndex XmlWith(params Option[] options)
	{
		return new Statement.CreateXmlIndex(T, I, C) { Options = [.. options] };
	}

	static Statement.CreateTable IdentityColumn(params SequenceOption[] options)
	{
		return Tabled(null, new TableElement.Column(new ColumnDefinition(new Identifier("c"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, new ColumnGeneration.Identity(IdentityGeneration.Always, [.. options]), [], null)));
	}

	static Statement.CreateSequence SequenceWith(params SequenceOption[] options)
	{
		return new Statement.CreateSequence { Name = T, Options = [.. options] };
	}

	/// <summary><c>ALTER FULLTEXT INDEX ON t</c> and the action given.</summary>
	static Statement.AlterFullTextIndex FullText(FullTextAlteration action)
	{
		return new Statement.AlterFullTextIndex(T, action);
	}

	/// <summary><c>CREATE VIEW v AS SELECT a</c>.</summary>
	static Statement.CreateView Viewed()
	{
		return new Statement.CreateView { Name = new QualifiedName([new Identifier("v")]), Query = Selected };
	}

	/// <summary><c>c</c>, set to <c>v</c>: an option whose value is a word.</summary>
	static Option Set(string name, string value)
	{
		return new Option(new Identifier(name), new Expression.Reference(new QualifiedName([new Identifier(value)])), []);
	}

	static ReferencesSpecification Referenced()
	{
		return new ReferencesSpecification(U, [], null, null, null, null);
	}

	/// <summary><c>ALTER TABLE t</c> and the action given.</summary>
	/// <summary><c>CREATE TABLE t (a INT) WITH (option)</c>.</summary>
	static Statement.CreateTable Created(Option option)
	{
		return new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Options = [option] };
	}

	/// <summary><c>HASH (column)</c>, a table's distribution.</summary>
	static Expression.Invocation Hashed(Expression column)
	{
		return new Expression.Invocation(new QualifiedName([new Identifier("HASH")]), [new Argument(column)]);
	}

	static Statement.AlterTable Altered(AlterTableAction action)
	{
		return new Statement.AlterTable { Name = T, Actions = [action] };
	}

	/// <summary>An altered column's <c>INT</c>, written alone.</summary>
	static AlterColumnAction.SetDataType Typed()
	{
		return new AlterColumnAction.SetDataType(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }) { SetDataTypeOmitted = true };
	}

	/// <summary><c>MERGE INTO t USING u ON a WHEN MATCHED THEN DELETE</c>.</summary>
	static Statement.Merge Merged()
	{
		return new Statement.Merge
		{
			Target      = new TableSource.Named(T),
			SourceTable = new TableSource.Named(U),
			On          = A,
			Clauses     = [new MergeClause.Matched(new MergeMatchedAction.Delete())],
		};
	}

	/// <summary><c>c</c>, a full-text rowset's column.</summary>
	static Expression.Reference Searched(string name = "c")
	{
		return new Expression.Reference(new QualifiedName([new Identifier(name)]));
	}

	/// <summary><c>SELECT a</c>, the smallest query there is, for a clause to be put on.</summary>
	static readonly Query.Select Selected = new() { Columns = [new SelectColumn.ExpressionItem(A)] };

	/// <summary><c>SELECT a op SELECT b</c>.</summary>
	static Query.Select Combined(SetOperator op, bool distinct = false)
	{
		return Selected with
		{
			SetOperations = [new SetOperation(op, new Query.Select { Columns = [new SelectColumn.ExpressionItem(B)] }) { Distinct = distinct }],
		};
	}

	/// <summary>A revoked SELECT on one table, written with the page's FROM or its TO.</summary>
	static RevokeBody Revoked(bool to)
	{
		return new RevokeBody.Privileges(
			null,
			[new Privilege(PrivilegeKind.Select, [], [])],
			new PrivilegeObject.Named(PrivilegeObjectKind.Table, new QualifiedName([new Identifier("t")])),
			[new Grantee.Public()],
			null,
			null,
			To: to);
	}

	/// <summary>
	/// A GRANT of the privileges given, on the securable given or on none, to PUBLIC.
	/// </summary>
	static Statement.Grant Granted(PrivilegeObject? on, params Privilege[] privileges)
	{
		return new Statement.Grant
		{
			Body = new GrantBody.Privileges([.. privileges], on, [new Grantee.Public()], false, false, null),
		};
	}

	/// <summary>
	/// A securable of one name, written with T-SQL's class or without one.
	/// </summary>
	static PrivilegeObject Securable(SecurableClass? of)
	{
		var name = new QualifiedName([new Identifier("s")]);

		return of is { } written
			? new PrivilegeObject.Classed(written, name)
			: new PrivilegeObject.Named(PrivilegeObjectKind.Table, name);
	}

	/// <summary>T-SQL's <c>CREATE PROCEDURE p (@a INT) AS RETURN</c> with the parameter given.</summary>
	static Statement.CreateRoutine Procedure(ParameterDefinition parameter)
	{
		return new Statement.CreateRoutine
		{
			Definition = new RoutineDefinition(RoutineKind.Procedure, T, [parameter], null, [], new RoutineBody.Statements([new Statement.Return()])),
		};
	}

	/// <summary>T-SQL's <c>CREATE FUNCTION t () RETURNS INT AS RETURN 1</c>, or with no AS before its body.</summary>
	static Statement.CreateRoutine Scalar(bool asOmitted)
	{
		return new Statement.CreateRoutine
		{
			Definition = new RoutineDefinition(RoutineKind.Function, T, [], new ReturnsDefinition(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null), [],
				new RoutineBody.Statements([new Statement.Return { Value = new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger) }])) { AsOmitted = asOmitted },
		};
	}

	/// <summary>T-SQL's <c>CREATE TRIGGER g ON t AFTER INSERT AS RETURN</c>, or FOR INSERT.</summary>
	static Statement.CreateTrigger Triggered(bool @for)
	{
		return new Statement.CreateTrigger
		{
			Name   = T,
			Time   = TriggerTime.After,
			Event  = null,
			Table  = T,
			Action = null,
			Events = [new TriggerEvent(TriggerEventKind.Insert, [])],
			For    = @for,
			Body   = new RoutineBody.Statements([new Statement.Return()]),
		};
	}

	static ParameterDefinition Parameter()
	{
		return new ParameterDefinition(null, new Identifier("@a"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, false, null);
	}

	/// <summary>A cursor's properties with NO SCROLL, written as that or as T-SQL's FORWARD_ONLY.</summary>
	static CursorProperties Scrolling(bool forwardOnly)
	{
		return new CursorProperties(null, CursorScrollability.NoScroll, null, null) { ForwardOnly = forwardOnly };
	}

	/// <summary>A cursor declared over the smallest query there is, for a flag to be read out of.</summary>
	static Statement.DeclareCursor Declared(
		CursorProperties properties, bool updatabilityFirst = false, bool underscored = false)
	{
		return new Statement.DeclareCursor
		{
			Cursor      = new CursorReference(new QualifiedName([new Identifier("c")])),
			Properties  = properties,
			SourceValue = new CursorSource.Query(
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.ExpressionItem(A)] } },
				new UpdatabilityClause(true, [], underscored),
				updatabilityFirst),
		};
	}

	/// <summary>The enums this file covers, each with the smallest node that puts a value in the text.</summary>
	static readonly Dictionary<Type, Func<object, ISqlNode>> Covered = new()
	{
		[typeof(ComparisonOperator)] = v => new Expression.Comparison(A, (ComparisonOperator)v, B),
		[typeof(BinaryOperator)]     = v => new Expression.Binary(A, (BinaryOperator)v, B),
		[typeof(UnaryOperator)]      = v => new Expression.Unary((UnaryOperator)v, A),
		[typeof(RoleWord)]           = v => new Statement.DropRole { Names = [new Identifier("r")], Word = (RoleWord)v },
		[typeof(ParameterMode)]      = v => new Statement.DropRoutine { Routines = [new RoutineDesignator(RoutineKind.Function, new QualifiedName(new Identifier("f")), [new ParameterDefinition((ParameterMode)v, null, new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, false, null)])] },
		[typeof(LikeKind)]           = v => new Expression.Like(A, false, (LikeKind)v, B),
		[typeof(CastSpelling)]       = v => new Expression.Cast(new LiteralValue.String("1"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }) { Spelling = (CastSpelling)v },
		[typeof(TriggerScope)]       = v => new Statement.DropTrigger { Names = [T], On = (TriggerScope)v },
		[typeof(NumericLiteralKind)] = v => new LiteralValue.Numeric("1", (NumericLiteralKind)v),
		[typeof(DateTimeLiteralKind)] = v => new LiteralValue.DateTime((DateTimeLiteralKind)v, "2026-09-26"),
		[typeof(NumericTypeKind)]    = v => new DataType.Numeric((NumericTypeKind)v),
		[typeof(DateTimeTypeKind)]   = v => new DataType.DateTime((DateTimeTypeKind)v),
		[typeof(CharacterTypeKind)]  = v => new DataType.Character((CharacterTypeKind)v),
		[typeof(BinaryTypeKind)]     = v => new DataType.Binary((BinaryTypeKind)v),
		[typeof(BitStringTypeKind)]  = v => new DataType.BitString((BitStringTypeKind)v),
		[typeof(IdentifierStyle)]    = v => new Identifier("x", (IdentifierStyle)v),
		[typeof(TopWith)]            = v => Selected with { Top = new TopClause(A, true, false, (TopWith)v) },
		[typeof(TransactionKeyword)] = v => new Statement.Commit { Keyword = (TransactionKeyword)v },
		[typeof(SetOperator)]        = v => Combined((SetOperator)v),
		[typeof(LockingMode)]        = v => Selected with { Locking = [new LockingClause((LockingMode)v, [])] },
		[typeof(RowWord)]            = v => Selected with { Limit = new Limit { Offset = A, OffsetRowWord = (RowWord)v, Count = B, FetchRowWord = (RowWord)v } },
		[typeof(LockWait)]           = v => Selected with { Locking = [new LockingClause(LockingMode.Update, []) { Wait = (LockWait)v }] },
		[typeof(SetScope)]           = v => new Statement.SetParameter(T, [A]) { Scope = (SetScope)v },
		[typeof(ParameterSpelling)]  = v => (ParameterSpelling)v == ParameterSpelling.XmlOption
			? new Statement.SetParameter(new QualifiedName([new Identifier("xmloption")]), [new Expression.Reference(new QualifiedName([new Identifier("document")]))]) { Spelling = ParameterSpelling.XmlOption }
			: new Statement.ShowParameter(new QualifiedName([new Identifier((ParameterSpelling)v switch { ParameterSpelling.TimeZone => "timezone", ParameterSpelling.TransactionIsolationLevel => "transaction_isolation", _ => "session_authorization" })])) { Spelling = (ParameterSpelling)v },
		[typeof(LockMode)]           = v => new Statement.LockTable([new TableSource.Named(T)]) { Mode = (LockMode)v },
		[typeof(DiscardTarget)]      = v => new Statement.Discard((DiscardTarget)v),
		[typeof(CopyDirection)]      = v => new Statement.Copy { Table = new TableSource.Named(T), Direction = (CopyDirection)v, Stream = StandardStream.Stdin },
		[typeof(StandardStream)]     = v => new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = (StandardStream)v },
		[typeof(FetchPosition)]      = v => Selected with { Limit = new Limit { Count = A, FetchRowWord = RowWord.Rows, Position = (FetchPosition)v } },
		// A hundred and seventy permissions and twenty-eight classes, generated from the catalogue (D148):
		// this is what says each one has words of its own, where PermissionCatalogueTests says which.
		[typeof(PrivilegeKind)]      = v => Granted(null, new Privilege((PrivilegeKind)v, [], [])),
		[typeof(SecurableClass)]     = v => Granted(Securable((SecurableClass)v), new Privilege(PrivilegeKind.Control, [], [])),
		[typeof(XmlTypeModifier)]    = v => new DataType.Xml((XmlTypeModifier)v, T),
		[typeof(DatePartKind)]       = v => new Expression.DatePart((DatePartKind)v),
		// Year is the kind with all three words, so it is the one every spelling is asked of.
		[typeof(DatePartSpelling)]   = v => new Expression.DatePart(DatePartKind.Year, (DatePartSpelling)v),
		// A kind's spelling is asked of a kind it is a word for; the default, of the kind the others share.
		[typeof(CharacterTypeSpelling)] = v => new DataType.Character(CharacterKindSpelled((CharacterTypeSpelling)v), 5) { KindSpelling = (CharacterTypeSpelling)v },
		[typeof(BinaryTypeSpelling)] = v => new DataType.Binary((BinaryTypeSpelling)v == BinaryTypeSpelling.Blob ? BinaryTypeKind.BinaryLargeObject : BinaryTypeKind.BinaryVarying) { KindSpelling = (BinaryTypeSpelling)v },
		[typeof(NumericTypeSpelling)] = v => new DataType.Numeric(NumericKindSpelled((NumericTypeSpelling)v)) { KindSpelling = (NumericTypeSpelling)v },
		[typeof(QuantifierSpelling)] = v => new Expression.QuantifiedComparison(A, ComparisonOperator.Equal, Quantifier.Any, Selected) { QuantifierSpelling = (QuantifierSpelling)v },
		[typeof(LengthFunctionSpelling)] = v => new Expression.Length(LengthFunction.CharacterLength, A, null) { FunctionSpelling = (LengthFunctionSpelling)v },
		[typeof(JsonKeyUniquenessSpelling)] = v => new Expression.JsonParse(A, null, JsonKeyUniqueness.WithUniqueKeys) { UniquenessSpelling = (JsonKeyUniquenessSpelling)v },
		[typeof(JsonWrapperBehaviorSpelling)] = v => new Expression.JsonQuery(new JsonApiCommon(A, new LiteralValue.String("$"), null, []), null, JsonWrapperBehavior.WithArray, null, null, null) { WrapperSpelling = (JsonWrapperBehaviorSpelling)v },
		[typeof(JsonPathComparisonOperatorSpelling)] = v => new Expression.JsonAccessor(A, new JsonPathAccessor.Filter(new JsonPathPredicate.Comparison(new JsonPathExpression.Variable(JsonPathVariableKind.Context), JsonPathComparisonOperator.NotEqual, new JsonPathExpression.Variable(JsonPathVariableKind.Last)) { OperatorSpelling = (JsonPathComparisonOperatorSpelling)v })),
		[typeof(FetchOrientationSpelling)] = v => new Statement.FetchCursor { Cursor = new CursorReference(T), Orientation = new FetchOrientation(FetchOrientationKind.Next) { KindSpelling = (FetchOrientationSpelling)v } },
		[typeof(JoinKind)]           = v => Joined(new TableSource.Join { Left = new TableSource.Named(T), Right = new TableSource.Named(U), Kind = (JoinKind)v }),
		[typeof(JoinHint)]           = v => Joined(new TableSource.Join { Left = new TableSource.Named(T), Right = new TableSource.Named(U), Kind = JoinKind.Inner, Hint = (JoinHint)v }),
		[typeof(GroupByWith)]        = v => Selected with { GroupBy = new GroupByClause(null, [new GroupingElement.Ordinary([A])]) { With = (GroupByWith)v } },
		[typeof(SampleUnit)]         = v => Sampled(false, (SampleUnit)v),
		[typeof(GraphDirection)]     = v => Matched(new GraphPattern.Chain(Node("a"), [new GraphStep(new GraphEdge(new Identifier("e"), (GraphDirection)v), Node("b"))])),
		[typeof(AssignmentOperator)] = v => new Query.Select { Columns = [new SelectColumn.VariableAssignment(new Identifier("@v"), (AssignmentOperator)v, A)] },
		[typeof(IntoKeyword)]        = v => new Statement.Insert { Target = new TableSource.Named(T), Into = (IntoKeyword)v },
		[typeof(HintArgumentForm)]   = v => Joined(new TableSource.Named(T) { Hints = [new TableHint.Named(new Identifier("INDEX"), [A]) { Form = (HintArgumentForm)v }] }),
		[typeof(QueryHintPhrase)]    = v => new Statement.Select { Query = Selected, Hints = [new QueryHint.Phrase((QueryHintPhrase)v)] },
		[typeof(XmlMode)]            = v => Selected with { For = new ForClause.Xml((XmlMode)v, null, []) },
		[typeof(JsonMode)]           = v => Selected with { For = new ForClause.Json((JsonMode)v, []) },
		[typeof(TableKind)]          = v => Tabled((TableKind)v),
		[typeof(ConstraintCheck)]    = v => Altered(new AlterTableAction.CheckConstraints((ConstraintCheck)v, true, [])),
		[typeof(GeneratedAlwaysKind)] = v => Tabled(null, Optioned(new ColumnOption.GeneratedAlways((GeneratedAlwaysKind)v))),
		[typeof(IndexClustering)]    = v => Tabled(null, Indexed(new IndexDefinition(new Identifier("i")) { Clustering = (IndexClustering)v })),
		[typeof(IndexStorage)]       = v => Tabled(null, Indexed(new IndexDefinition(new Identifier("i")) { Storage = (IndexStorage)v })),
		[typeof(PlacementKind)]      = v => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Placements = [new Placement((PlacementKind)v, new Identifier("fg"), null)] },
		[typeof(ColumnNullability)]  = v => Altered(new AlterTableAction.AlterColumn(new Identifier("c"), Typed() with { Nullability = (ColumnNullability)v }, true)),
		[typeof(ColumnPropertyKind)] = v => Altered(new AlterTableAction.AlterColumn(new Identifier("c"), new AlterColumnAction.Property(false, (ColumnPropertyKind)v, null, []), true)),
		[typeof(XmlIndexFor)]        = v => new Statement.CreateXmlIndex(T, I, C) { Using = new Identifier("p"), For = (XmlIndexFor)v },
		[typeof(SpatialTessellation)] = v => new Statement.CreateSpatialIndex(T, I, C) { Using = (SpatialTessellation)v },
		[typeof(PopulationAction)]   = v => FullText(new FullTextAlteration.Population((PopulationAction)v, (PopulationAction)v == PopulationAction.Start ? PopulationKind.Full : null)),
		[typeof(PopulationKind)]     = v => FullText(new FullTextAlteration.Population(PopulationAction.Start, (PopulationKind)v)),
		[typeof(ViewAttribute)]      = v => Viewed() with { Attributes = [(ViewAttribute)v] },
		[typeof(ForDirectiveKind)]   = v => Selected with
		{
			For = (ForDirectiveKind)v is ForDirectiveKind.IncludeNullValues or ForDirectiveKind.WithoutArrayWrapper
				? new ForClause.Json(JsonMode.Auto, [new ForDirective((ForDirectiveKind)v)])
				: new ForClause.Xml(XmlMode.Auto, null, [new ForDirective((ForDirectiveKind)v)]),
		},
		// Drop: the DROP family (SqlAst.TransactSql.Drop.cs).
		[typeof(EventScope)]         = v => new Statement.DropEventSession(new Identifier("s"), (EventScope)v),
		// Routines: EXECUTE's word, and the word that passes a variable back.
		[typeof(ExecuteKeyword)]     = v => new Statement.ExecuteModule(new ModuleReference.Named(T), []) { Keyword = (ExecuteKeyword)v },
		// JSON: a member written KEY k VALUE v, k VALUE v or k : v.
		[typeof(JsonMemberSyntax)]   = v => Spellings.With(SqlStandardParser.ParseStatement("SELECT JSON_OBJECT('a' VALUE 1) FROM t"), typeof(JsonMember).GetProperty(nameof(JsonMember.Syntax))!, v, out _),
		[typeof(OutputKeyword)]      = v => new Statement.ExecuteModule(new ModuleReference.Named(T), [new ExecuteArgument(new Expression.Variable(new Identifier("@a"))) { Output = (OutputKeyword)v }]) { Keyword = ExecuteKeyword.Exec },
		// Database: the database family (SqlAst.TransactSql.Database.cs).
		[typeof(FileGroupContents)]  = v => new Statement.AlterDatabase(new Identifier("d"), new AlterDatabaseAction.AddFileGroup(new Identifier("g"), (FileGroupContents)v)),
		[typeof(FileGroupUpdatability)] = v => new Statement.AlterDatabase(new Identifier("d"), new AlterDatabaseAction.ModifyFileGroup(new Identifier("g"), new FileGroupChange.Updatability((FileGroupUpdatability)v, false))),
		[typeof(FileGroupAutoGrow)]  = v => new Statement.AlterDatabase(new Identifier("d"), new AlterDatabaseAction.ModifyFileGroup(new Identifier("g"), new FileGroupChange.AutoGrow((FileGroupAutoGrow)v))),
		[typeof(DatabaseContainment)] = v => new Statement.CreateDatabase(new Identifier("d")) { Containment = (DatabaseContainment)v },
		[typeof(AttachKind)]         = v => new Statement.CreateDatabase(new Identifier("d")) { Files = [new DatabaseFile([new Option(new Identifier("FILENAME"), new LiteralValue.String("f"), [])])], Source = new DatabaseSource.ForAttach((AttachKind)v) },
		[typeof(DeviceKind)]         = v => new Statement.BackupServer([new BackupDevice.Physical((DeviceKind)v, new LiteralValue.String("f"))]),
		[typeof(KeyPlaceKind)]       = v => new Statement.BackupMasterKey(new KeyPlace((KeyPlaceKind)v, new LiteralValue.String("f")), new LiteralValue.String("p")),
		[typeof(RangeSide)]          = v => new Statement.CreatePartitionFunction(new Identifier("f"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, []) { Range = (RangeSide)v },
		// Security: the database encryption key's algorithm, and the change a block predicate blocks.
		[typeof(DatabaseKeyAlgorithm)] = v => new Statement.AlterDatabaseEncryptionKey(new DatabaseEncryptionKeyChange.Regenerate((DatabaseKeyAlgorithm)v)),
		[typeof(BlockOperation)]     = v => new Statement.AlterSecurityPolicy(T, new SecurityPolicyChange.Predicates([new PolicyPredicate.DropBlock(T, (BlockOperation)v)])),
		// External: the platform an external language gives up.
		[typeof(ExternalPlatform)]   = v => new Statement.AlterExternalLanguage(new Identifier("l"), new ExternalLanguageChange.RemovePlatform((ExternalPlatform)v)),
		// Broker: who sends a contract's message, and whether a service's contract is added or dropped.
		[typeof(ContractSender)]     = v => new Statement.CreateContract(new Identifier("c"), [new ContractMessage(new Identifier("m"), (ContractSender)v)]),
		[typeof(AddOrDrop)]          = v => new Statement.AlterService(new Identifier("s")) { Changes = [new ServiceChange((AddOrDrop)v, new Identifier("c"))] },
		// Monitoring: how an event's predicate terms are joined, and the state an event session is put in.
		[typeof(EventJoin)]          = v => new Statement.CreateEventSession(new Identifier("s"), EventScope.Server, [new EventSessionPiece.AddEvent(new QualifiedName([new Identifier("e")])) { Where = new EventPredicate.Join(EventEqual(), (EventJoin)v, EventEqual()) }]),
		[typeof(EventSessionState)]  = v => new Statement.AlterEventSession(new Identifier("s"), EventScope.Server) { State = (EventSessionState)v },
		// Server: what a KILL does to the work it ends.
		[typeof(KillOption)]         = v => new Statement.Kill(new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger)) { With = (KillOption)v },
		// Server: what an availability group is permitted, and what is done to a SOAP endpoint's web method.
		[typeof(AvailabilityPermission)] = v => new Statement.AlterAvailabilityGroup(new Identifier("g"), new AvailabilityAction.CreateAnyDatabase((AvailabilityPermission)v)),
		[typeof(WebMethodAction)]    = v => new Statement.AlterEndpoint(new Identifier("e")) { Payload = new EndpointPayload.Soap([new SoapItem.WebMethod(new LiteralValue.String("m")) { Action = (WebMethodAction)v, Options = (WebMethodAction)v == WebMethodAction.Drop ? [] : [new Option(new Identifier("NAME"), new LiteralValue.String("n"), [])] }]) },
	};

	static EventPredicate EventEqual()
	{
		return new EventPredicate.Compare(new QualifiedName([new Identifier("a")]), ComparisonOperator.Equal, new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger));
	}

	/// <summary>
	/// Enums whose values do not decide the text, and why. Distinctness is not asked of them.
	/// </summary>
	/// <remarks>
	/// A kind that the record's own text already says is not a fact the writer has to print: a
	/// <c>LiteralValue.Numeric</c> carries <c>"0xFF"</c> and the writer prints that, so
	/// <c>HexInteger</c> and <c>Decimal</c> write the same thing for the same text and should. Which
	/// also says something useful about the amendments: <c>NumericLiteralKind.Money</c> needs no arm in
	/// the writer at all, where <c>BinaryOperator.Modulo</c> needed one.
	/// </remarks>
	static readonly Dictionary<string, string> TextDecidesInstead = new(StringComparer.Ordinal)
	{
		["NumericLiteralKind"] = "LiteralValue.Numeric carries the literal's text and the kind is derivable from it",
		["IdentifierStyle"] = "the grammar captures a delimited name WITH its delimiters -- `DelimitedIdentifier = '\"' & ... & '\"'` -- so Identifier.Text holds them and the style is derivable from the first character, which is why PutIdentifier prints the text raw and is right to",
	};

	[Fact]
	public void Every_value_of_a_covered_enum_writes_text()
	{
		var silent = new List<string>();

		foreach (var (type, build) in Covered)
			foreach (var value in Enum.GetValues(type))
				if (string.IsNullOrWhiteSpace(Write(build, value)))
					silent.Add(type.Name + "." + value);

		Assert.Empty(silent);
	}

	[Fact]
	public void No_two_values_of_one_enum_write_the_same_text()
	{
		var shared = new List<string>();

		foreach (var (type, build) in Covered)
		{
			if (TextDecidesInstead.ContainsKey(type.Name))
				continue;

			var seen = new Dictionary<string, string>(StringComparer.Ordinal);

			foreach (var value in Enum.GetValues(type))
			{
				var text = Write(build, value) ?? "";
				var name = type.Name + "." + value;

				if (seen.TryGetValue(text, out var first))
					shared.Add(name + " writes what " + first + " writes: " + text);
				else
					seen[text] = name;
			}
		}

		Assert.Empty(shared);
	}

	/// <summary>A supplement, not the gate: that no switch in the writer ends in a catch-all.</summary>
	/// <remarks>
	/// <b>This is not the check that protects the writer.</b> It reads the source for <c>_ =&gt; "..."</c>,
	/// and it passes on <c>Word(op == UnaryOperator.Minus ? "-" : "+")</c>, which wrote T-SQL's <c>~</c>
	/// as <c>+</c> — the same defect with no catch-all in it. The gate is
	/// <see cref="No_two_values_of_one_enum_write_the_same_text"/>, which walks values through the writer
	/// and reads what comes out. This one only keeps a catch-all from being reintroduced, which the
	/// output check cannot see until an enum gains a value.
	/// </remarks>
	[Fact]
	public void No_switch_in_the_writer_ends_in_a_catch_all()
	{
		// EVERY file of the writer, not the one named after it. `SqlWriter` is three partial files,
		// and reading only the first said "no catch-alls left" while 25 stood in the other two.
		var written = Directory.GetFiles(
			Path.Combine(Repository(), "src", "DotGram.Sql"), "SqlWriter*.cs");

		Assert.True(written.Length >= 3, "the writer is in " + written.Length + " files; this check expects all of them");

		var lines = written
			.SelectMany(one => File.ReadAllText(one)
				.Replace("\r\n", "\n", StringComparison.Ordinal)
				.Split('\n')
				.Select((text, at) => Path.GetFileName(one) + "(" + (at + 1) + "): " + text))
			.ToList();

		var loose = new List<string>();

		// Padded to align with the arms above it, so the spelling is matched loosely: a detector that
		// only knew `_ => "` counted 17 of these where there were 31.
		foreach (var line in lines)
			if (System.Text.RegularExpressions.Regex.IsMatch(line, "_ +=> +\"|_ => \""))
				loose.Add(line.Trim());

		Assert.Empty(loose);
	}

	static string Repository([System.Runtime.CompilerServices.CallerFilePath] string here = "")
	{
		return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
	}

	/// <summary>The option values the grammar reads are not refused along with the ones it does not.</summary>
	[Fact]
	public void Option_values_the_grammar_reads_are_written()
	{
		Assert.Contains("MAXDOP = 1e3", SqlWriter.Write(XmlWith(new Option(new Identifier("MAXDOP"), Number("1e3", NumericLiteralKind.Approximate), []), Set("IGNORE_DUP_KEY", "OFF"), Set("ONLINE", "off"), Set("PAD_INDEX", "ON"))), StringComparison.Ordinal);
		Assert.Contains("MAXDOP =", SqlWriter.Write(SpatialWith(new Option(new Identifier("MAXDOP"), Number("-0"), []), Set("ONLINE", "OFF"), Set("FILLFACTOR", "A") with { Value = Number("100") })), StringComparison.Ordinal);
		Assert.Contains("COMPRESSION_DELAY = 2 MINUTE", SqlWriter.Write(Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Options = [new Option(new Identifier("COMPRESSION_DELAY"), new Expression.Measured(Two, new Identifier("MINUTE")), []), Set("ONLINE", "ON")] })), StringComparison.Ordinal);
		Assert.Contains("CACHE", SqlWriter.Write(SequenceWith(new SequenceOption.Cache(Two))), StringComparison.Ordinal);
	}

	/// <summary>That each named exception is true of the writer, and not merely asserted by this file.</summary>
	/// <remarks>
	/// An exception says the enum does not decide the text because the record carries it. That claim is
	/// testable: change the text and the output must change. Without this the list could excuse a real
	/// defect by describing one, which is how a skip with a reason becomes a skip.
	/// </remarks>
	[Fact]
	public void Where_the_text_decides_it_decides()
	{
		var claims = new Dictionary<string, (ISqlNode One, ISqlNode Two)>(StringComparer.Ordinal)
		{
			["NumericLiteralKind"] = (
				new LiteralValue.Numeric("1", NumericLiteralKind.Decimal),
				new LiteralValue.Numeric("0xFF", NumericLiteralKind.Decimal)),
			["IdentifierStyle"] = (
				new Identifier("a", IdentifierStyle.Delimited),
				new Identifier("\"my column\"", IdentifierStyle.Delimited)),
		};

		// Every exception is asserted and nothing else is: a new one cannot be added without its claim.
		Assert.Equal(
			TextDecidesInstead.Keys.OrderBy(one => one, StringComparer.Ordinal),
			claims.Keys.OrderBy(one => one, StringComparer.Ordinal));

		foreach (var (name, pair) in claims)
			Assert.NotEqual(SqlWriter.Write(pair.One), SqlWriter.Write(pair.Two));

		// And the delimiters the style is derived from are in the text, which is why they are written.
		Assert.Contains("\"", SqlWriter.Write(claims["IdentifierStyle"].Two), StringComparison.Ordinal);
	}

	/// <summary>
	/// That every spelling the tree keeps reaches the text, and that a flag joins this check by being a
	/// flag rather than by anyone remembering to add a row.
	/// </summary>
	/// <remarks>
	/// The pairs are found by reflection over the properties marked <c>[Spelling]</c>, and the test
	/// refuses to pass while a marked property has no pair here — so adding a flag and forgetting it is a
	/// failure, not a gap. What is asserted of each is total: either the writer does not take the node at
	/// all yet, and both spellings raise its <c>NotSupportedException</c>, or it takes it and the two must
	/// differ. The one case that fails is the one that matters — written, and the spelling lost.
	/// </remarks>
	[Fact]
	public void Every_spelling_flag_reaches_the_text()
	{
		var pairs = new Dictionary<string, (ISqlNode Off, ISqlNode On)>(StringComparer.Ordinal)
		{
			// The spellings the second census found: keywords a dialect makes optional, brackets, and orders of two clauses.
			["StartTransaction.Work"] = Spelled(PostgreSqlParser.ParseStatement("BEGIN WORK"), typeof(Statement.StartTransaction), nameof(Statement.StartTransaction.Work)),
			["MoveCursor.FromKeyword"] = Spelled(PostgreSqlParser.ParseStatement("MOVE FROM c"), typeof(Statement.MoveCursor), nameof(Statement.MoveCursor.FromKeyword)),
			["FetchCursor.FromKeyword"] = Spelled(PostgreSqlParser.ParseStatement("FETCH NEXT FROM c"), typeof(Statement.FetchCursor), nameof(Statement.FetchCursor.FromKeyword)),
			["ExclusionElement.OperatorKeyword"] = Spelled(PostgreSqlParser.ParseStatement("CREATE TABLE t (a int, EXCLUDE USING gist (a WITH OPERATOR(=)))"), typeof(ExclusionElement), nameof(ExclusionElement.OperatorKeyword)),
			["Named.OperatorKeyword"] = Spelled(PostgreSqlParser.ParseStatement("SELECT 1 WHERE a OPERATOR(@@) ANY (b)"), typeof(QuantifiedOperator.Named), nameof(QuantifiedOperator.Named.OperatorKeyword)),
			["OperatorCall.OperatorKeyword"] = Spelled(PostgreSqlParser.ParseStatement("SELECT a OPERATOR(@@) b"), typeof(Expression.OperatorCall), nameof(Expression.OperatorCall.OperatorKeyword)),
			["Function.Lateral"] = Spelled(PostgreSqlParser.ParseStatement("SELECT * FROM t, LATERAL f(t.a)"), typeof(TableSource.Function), nameof(TableSource.Function.Lateral)),
			["Unnest.Lateral"] = Spelled(PostgreSqlParser.ParseStatement("SELECT * FROM t, LATERAL unnest(t.a)"), typeof(TableSource.Unnest), nameof(TableSource.Unnest.Lateral)),
			["RowsFrom.Lateral"] = Spelled(PostgreSqlParser.ParseStatement("SELECT * FROM t, LATERAL ROWS FROM (f(t.a))"), typeof(TableSource.RowsFrom), nameof(TableSource.RowsFrom.Lateral)),
			["Trim.FromKeyword"] = Spelled(PostgreSqlParser.ParseStatement("SELECT trim(FROM a)"), typeof(Expression.Trim), nameof(Expression.Trim.FromKeyword)),
			["ReferencesSpecification.DeleteRuleFirst"] = Spelled(PostgreSqlParser.ParseStatement("CREATE TABLE t (a int REFERENCES u ON DELETE CASCADE ON UPDATE SET NULL)"), typeof(ReferencesSpecification), nameof(ReferencesSpecification.DeleteRuleFirst)),
			["ConstraintCharacteristics.DeferrableFirst"] = Spelled(PostgreSqlParser.ParseStatement("CREATE TABLE t (a int UNIQUE DEFERRABLE INITIALLY DEFERRED)"), typeof(ConstraintCharacteristics), nameof(ConstraintCharacteristics.DeferrableFirst)),
			["AddColumn.ColumnKeyword"] = Spelled(SqlStandardParser.ParseStatement("ALTER TABLE t ADD COLUMN b INT"), typeof(AlterTableAction.AddColumn), nameof(AlterTableAction.AddColumn.ColumnKeyword)),
			["AlterColumn.ColumnKeyword"] = Spelled(SqlStandardParser.ParseStatement("ALTER TABLE t ALTER COLUMN b DROP DEFAULT"), typeof(AlterTableAction.AlterColumn), nameof(AlterTableAction.AlterColumn.ColumnKeyword)),
			["DropColumn.ColumnKeyword"] = Spelled(SqlStandardParser.ParseStatement("ALTER TABLE t DROP COLUMN b RESTRICT"), typeof(AlterTableAction.DropColumn), nameof(AlterTableAction.DropColumn.ColumnKeyword)),
			["TransitionReference.AsKeyword"] = Spelled(SqlStandardParser.ParseStatement("CREATE TRIGGER s.g BEFORE UPDATE OF a ON t REFERENCING OLD ROW AS o FOR EACH ROW BEGIN ATOMIC SET SCHEMA 's'; END"), typeof(TransitionReference), nameof(TransitionReference.AsKeyword)),
			["CreateDomain.AsKeyword"] = Spelled(SqlStandardParser.ParseStatement("CREATE DOMAIN d AS INT"), typeof(Statement.CreateDomain), nameof(Statement.CreateDomain.AsKeyword)),
			// Implied defaults: the parser sets the default its dialect's reference names, with the flag; the flag off writes the word.
			["SortItem.DirectionOmitted"] = Spelled(SqlStandardParser.ParseStatement("SELECT a FROM t ORDER BY a"), typeof(SortItem), nameof(SortItem.DirectionOmitted)),
			["IndexElement.DirectionOmitted"] = Spelled(TransactSqlParser.ParseStatement("CREATE INDEX i ON t (a)"), typeof(IndexElement), nameof(IndexElement.DirectionOmitted)),
			["Select.QuantifierOmitted"] = Spelled(SqlStandardParser.ParseStatement("SELECT a FROM t"), typeof(Query.Select), nameof(Query.Select.QuantifierOmitted)),
			["WindowFrame.ExclusionOmitted"] = Spelled(PostgreSqlParser.ParseStatement("SELECT sum(a) OVER (ROWS UNBOUNDED PRECEDING) FROM t"), typeof(WindowFrame), nameof(WindowFrame.ExclusionOmitted)),
			["ReferencesSpecification.MatchOmitted"] = Spelled(PostgreSqlParser.ParseStatement("CREATE TABLE t (a int REFERENCES u)"), typeof(ReferencesSpecification), nameof(ReferencesSpecification.MatchOmitted)),
			["ReferencesSpecification.OnUpdateOmitted"] = Spelled(SqlStandardParser.ParseStatement("CREATE TABLE t (a INT REFERENCES u)"), typeof(ReferencesSpecification), nameof(ReferencesSpecification.OnUpdateOmitted)),
			["ReferencesSpecification.OnDeleteOmitted"] = Spelled(SqlStandardParser.ParseStatement("CREATE TABLE t (a INT REFERENCES u)"), typeof(ReferencesSpecification), nameof(ReferencesSpecification.OnDeleteOmitted)),
			["ConstraintCharacteristics.EnforcedOmitted"] = Spelled(PostgreSqlParser.ParseStatement("CREATE TABLE t (a int REFERENCES u DEFERRABLE)"), typeof(ConstraintCharacteristics), nameof(ConstraintCharacteristics.EnforcedOmitted)),
			["Trim.SpecificationOmitted"] = Spelled(SqlStandardParser.ParseStatement("SELECT TRIM(FROM a) FROM t"), typeof(Expression.Trim), nameof(Expression.Trim.SpecificationOmitted)),
			["JsonObject.NullsOmitted"] = Spelled(TransactSqlParser.ParseStatement("SELECT JSON_OBJECT('a': 1)"), typeof(Expression.JsonObject), nameof(Expression.JsonObject.NullsOmitted)),
			["JsonArray.NullsOmitted"] = Spelled(TransactSqlParser.ParseStatement("SELECT JSON_ARRAY(1)"), typeof(Expression.JsonArray), nameof(Expression.JsonArray.NullsOmitted)),
			["JsonObjectAggregate.NullsOmitted"] = Spelled(TransactSqlParser.ParseStatement("SELECT JSON_OBJECTAGG('a': b) FROM t"), typeof(Expression.JsonObjectAggregate), nameof(Expression.JsonObjectAggregate.NullsOmitted)),
			["JsonArrayAggregate.NullsOmitted"] = Spelled(TransactSqlParser.ParseStatement("SELECT JSON_ARRAYAGG(b) FROM t"), typeof(Expression.JsonArrayAggregate), nameof(Expression.JsonArrayAggregate.NullsOmitted)),
			["Limit.CountOmitted"] = Spelled(PostgreSqlParser.ParseStatement("SELECT a FROM t FETCH FIRST ROW ONLY"), typeof(Limit), nameof(Limit.CountOmitted)),
			["DateTime.TimeZoneOmitted"] = Spelled(PostgreSqlParser.ParseStatement("SELECT CAST(a AS timestamp)"), typeof(DataType.DateTime), nameof(DataType.DateTime.TimeZoneOmitted)),
			["CreateView.CheckOptionOmitted"] = Spelled(SqlStandardParser.ParseStatement("CREATE VIEW v AS SELECT a FROM t WITH CHECK OPTION"), typeof(Statement.CreateView), nameof(Statement.CreateView.CheckOptionOmitted)),
			["DeclareLocalTemporaryTable.OnCommitOmitted"] = Spelled(SqlStandardParser.ParseStatement("DECLARE LOCAL TEMPORARY TABLE t (a INT)"), typeof(Statement.DeclareLocalTemporaryTable), nameof(Statement.DeclareLocalTemporaryTable.OnCommitOmitted)),
			["CreateCertificate.ActiveForBeginDialogOmitted"] = Spelled(TransactSqlParser.ParseStatement("CREATE CERTIFICATE c FROM FILE = 'x'"), typeof(Statement.CreateCertificate), nameof(Statement.CreateCertificate.ActiveForBeginDialogOmitted)),
			["Commit.ChainOmitted"] = Spelled(PostgreSqlParser.ParseStatement("COMMIT"), typeof(Statement.Commit), nameof(Statement.Commit.ChainOmitted)),
			["Rollback.ChainOmitted"] = Spelled(PostgreSqlParser.ParseStatement("ROLLBACK"), typeof(Statement.Rollback), nameof(Statement.Rollback.ChainOmitted)),
			["CursorProperties.HoldabilityOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DECLARE c CURSOR FOR SELECT 1"), typeof(CursorProperties), nameof(CursorProperties.HoldabilityOmitted)),
			["ParameterDefinition.ModeOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP FUNCTION f(int)"), typeof(ParameterDefinition), nameof(ParameterDefinition.ModeOmitted)),
			["AsQuery.DataOmitted"] = Spelled(PostgreSqlParser.ParseStatement("CREATE TABLE t AS SELECT 1"), typeof(TableContents.AsQuery), nameof(TableContents.AsQuery.DataOmitted)),
			["TruncateTable.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("TRUNCATE t"), typeof(Statement.TruncateTable), nameof(Statement.TruncateTable.BehaviorOmitted)),
			["TruncateTable.IdentityOmitted"] = Spelled(PostgreSqlParser.ParseStatement("TRUNCATE t"), typeof(Statement.TruncateTable), nameof(Statement.TruncateTable.IdentityOmitted)),
			["SetParameter.ScopeOmitted"] = Spelled(PostgreSqlParser.ParseStatement("SET a TO 1"), typeof(Statement.SetParameter), nameof(Statement.SetParameter.ScopeOmitted)),
			["SetTimeZone.ScopeOmitted"] = Spelled(PostgreSqlParser.ParseStatement("SET TIME ZONE 'UTC'"), typeof(Statement.SetTimeZone), nameof(Statement.SetTimeZone.ScopeOmitted)),
			["SetRole.ScopeOmitted"] = Spelled(PostgreSqlParser.ParseStatement("SET ROLE r"), typeof(Statement.SetRole), nameof(Statement.SetRole.ScopeOmitted)),
			["SetSessionAuthorization.ScopeOmitted"] = Spelled(PostgreSqlParser.ParseStatement("SET SESSION AUTHORIZATION u"), typeof(Statement.SetSessionAuthorization), nameof(Statement.SetSessionAuthorization.ScopeOmitted)),
			["DropTable.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP TABLE t"), typeof(Statement.DropTable), nameof(Statement.DropTable.BehaviorOmitted)),
			["DropView.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP VIEW v"), typeof(Statement.DropView), nameof(Statement.DropView.BehaviorOmitted)),
			["DropSchema.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP SCHEMA s"), typeof(Statement.DropSchema), nameof(Statement.DropSchema.BehaviorOmitted)),
			["DropSequence.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP SEQUENCE s"), typeof(Statement.DropSequence), nameof(Statement.DropSequence.BehaviorOmitted)),
			["DropType.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP TYPE t"), typeof(Statement.DropType), nameof(Statement.DropType.BehaviorOmitted)),
			["DropRoutine.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP FUNCTION f"), typeof(Statement.DropRoutine), nameof(Statement.DropRoutine.BehaviorOmitted)),
			["DropTrigger.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP TRIGGER g ON t"), typeof(Statement.DropTrigger), nameof(Statement.DropTrigger.BehaviorOmitted)),
			["DropCollation.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP COLLATION c"), typeof(Statement.DropCollation), nameof(Statement.DropCollation.BehaviorOmitted)),
			["DropDomain.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP DOMAIN d"), typeof(Statement.DropDomain), nameof(Statement.DropDomain.BehaviorOmitted)),
			["DropObject.BehaviorOmitted"] = Spelled(PostgreSqlParser.ParseStatement("DROP INDEX i"), typeof(Statement.DropObject), nameof(Statement.DropObject.BehaviorOmitted)),
			// LIMIT ALL limits nothing: the same as no LIMIT, LimitKeyword being the other half of that spelling.
			["Limit.LimitAll"] = (Selected with { Limit = new Limit { Offset = A } }, Selected with { Limit = new Limit { Offset = A, LimitAll = true, LimitKeyword = true } }),
			["Row.RowKeyword"] = Spelled(PostgreSqlParser.ParseStatement("SELECT ROW(1, 2)"), typeof(Expression.Row), nameof(Expression.Row.RowKeyword)),
			["Nested.PathKeyword"] = Spelled(SqlStandardParser.ParseStatement("SELECT a FROM JSON_TABLE (j, '$' COLUMNS (NESTED PATH '$.c' COLUMNS (d INT))) t"), typeof(JsonTableColumn.Nested), nameof(JsonTableColumn.Nested.PathKeyword)),
			["JsonQuotes.OnScalarString"] = Spelled(SqlStandardParser.ParseStatement("SELECT JSON_QUERY(a, '$' KEEP QUOTES ON SCALAR STRING) FROM t"), typeof(JsonQuotes), nameof(JsonQuotes.OnScalarString)),
			["Default.UnionCrossFirst"] = Spelled(SqlStandardParser.ParseStatement("SELECT a FROM JSON_TABLE (j, '$' COLUMNS (NESTED '$.c' COLUMNS (d INT)) PLAN DEFAULT (CROSS, INNER)) t"), typeof(JsonTablePlan.Default), nameof(JsonTablePlan.Default.UnionCrossFirst)),
			["Member.Quoted"] = (new JsonPathAccessor.Member("b", false), new JsonPathAccessor.Member("b", true)),
			["ExpressionItem.AsKeyword"] = Spelled(SqlStandardParser.ParseStatement("SELECT a AS x FROM t"), typeof(SelectColumn.ExpressionItem), nameof(SelectColumn.ExpressionItem.AsKeyword)),
			["Alias.AsKeyword"] = Spelled(SqlStandardParser.ParseStatement("SELECT x.a FROM t AS x"), typeof(Alias), nameof(Alias.AsKeyword)),
			["Join.OuterKeyword"] = Spelled(SqlStandardParser.ParseStatement("SELECT a FROM t LEFT OUTER JOIN u ON a = b"), typeof(TableSource.Join), nameof(TableSource.Join.OuterKeyword)),
			["Expression.Array.Trigraphs"] = Spelled(SqlStandardParser.ParseStatement("SELECT ARRAY??(1, 2??) FROM t"), typeof(Expression.Array), nameof(Expression.Array.Trigraphs)),
			["DataType.Array.Trigraphs"] = Spelled(SqlStandardParser.ParseStatement("SELECT CAST(a AS INT ARRAY??(10??)) FROM t"), typeof(DataType.Array), nameof(DataType.Array.Trigraphs)),
			["Multiset.Trigraphs"] = Spelled(SqlStandardParser.ParseStatement("SELECT MULTISET??(1, 2??) FROM t"), typeof(Expression.Multiset), nameof(Expression.Multiset.Trigraphs)),
			["Element.Trigraphs"] = Spelled(SqlStandardParser.ParseStatement("SELECT a??(1??) FROM t"), typeof(Expression.Element), nameof(Expression.Element.Trigraphs)),
			["AssignmentTarget.Trigraphs"] = Spelled(SqlStandardParser.ParseStatement("UPDATE t SET a??(1??) = 2"), typeof(AssignmentTarget), nameof(AssignmentTarget.Trigraphs)),
			["MemberOf.OfKeyword"] = Spelled(SqlStandardParser.ParseStatement("SELECT a FROM t WHERE m MEMBER OF n"), typeof(Expression.MemberOf), nameof(Expression.MemberOf.OfKeyword)),
			["SubmultisetOf.OfKeyword"] = Spelled(SqlStandardParser.ParseStatement("SELECT a FROM t WHERE m SUBMULTISET OF n"), typeof(Expression.SubmultisetOf), nameof(Expression.SubmultisetOf.OfKeyword)),
			["RowValue.RowKeyword"] = Spelled(SqlStandardParser.ParseStatement("INSERT INTO t VALUES ROW (DEFAULT, 1)"), typeof(RowValue), nameof(RowValue.RowKeyword)),
			["TransitionReference.RowKeyword"] = Spelled(SqlStandardParser.ParseStatement("CREATE TRIGGER s.g BEFORE UPDATE OF a ON t REFERENCING OLD ROW AS o FOR EACH ROW BEGIN ATOMIC SET SCHEMA 's'; END"), typeof(TransitionReference), nameof(TransitionReference.RowKeyword)),
			["PolymorphicTableFunctionBody.PrivateDataKeyword"] = Spelled(SqlStandardParser.ParseStatement("CREATE FUNCTION f (t TABLE NO PASS THROUGH) RETURNS ONLY PASS THROUGH PRIVATE DATA (a INT) DESCRIBE WITH SPECIFIC PROCEDURE d FULFILL WITH PROCEDURE g"), typeof(PolymorphicTableFunctionBody), nameof(PolymorphicTableFunctionBody.PrivateDataKeyword)),
			["Input.SqlKeyword"] = Spelled(SqlStandardParser.ParseStatement("DESCRIBE INPUT s USING SQL DESCRIPTOR 'd'"), typeof(DescribeBody.Input), nameof(DescribeBody.Input.SqlKeyword)),
			["Output.SqlKeyword"] = Spelled(SqlStandardParser.ParseStatement("DESCRIBE OUTPUT s USING SQL DESCRIPTOR 'd'"), typeof(DescribeBody.Output), nameof(DescribeBody.Output.SqlKeyword)),
			["Output.OutputKeyword"] = Spelled(SqlStandardParser.ParseStatement("DESCRIBE OUTPUT s USING SQL DESCRIPTOR 'd'"), typeof(DescribeBody.Output), nameof(DescribeBody.Output.OutputKeyword)),
			["Descriptor.SqlKeyword"] = Spelled(SqlStandardParser.ParseStatement("EXECUTE s INTO SQL DESCRIPTOR GLOBAL 'd' USING :b"), typeof(DynamicArguments.Descriptor), nameof(DynamicArguments.Descriptor.SqlKeyword)),
			["CreateSchema.PathFirst"] = Spelled(SqlStandardParser.ParseStatement("CREATE SCHEMA s AUTHORIZATION u PATH s, t DEFAULT CHARACTER SET c"), typeof(Statement.CreateSchema), nameof(Statement.CreateSchema.PathFirst)),
			["CreateCharacterSet.AsKeyword"] = Spelled(SqlStandardParser.ParseStatement("CREATE CHARACTER SET c AS GET latin1"), typeof(Statement.CreateCharacterSet), nameof(Statement.CreateCharacterSet.AsKeyword)),
			["CreateTransform.PluralKeyword"] = Spelled(SqlStandardParser.ParseStatement("CREATE TRANSFORMS FOR t g (TO SQL WITH FUNCTION f)"), typeof(Statement.CreateTransform), nameof(Statement.CreateTransform.PluralKeyword)),
			["AlterTransform.PluralKeyword"] = Spelled(SqlStandardParser.ParseStatement("ALTER TRANSFORMS FOR t g (ADD (TO SQL WITH FUNCTION f))"), typeof(Statement.AlterTransform), nameof(Statement.AlterTransform.PluralKeyword)),
			["DropTransform.PluralKeyword"] = Spelled(SqlStandardParser.ParseStatement("DROP TRANSFORMS ALL FOR t RESTRICT"), typeof(Statement.DropTransform), nameof(Statement.DropTransform.PluralKeyword)),
			["AllocateCursor.CursorKeyword"] = Spelled(SqlStandardParser.ParseStatement("ALLOCATE c CURSOR FOR PROCEDURE p"), typeof(Statement.AllocateCursor), nameof(Statement.AllocateCursor.CursorKeyword)),
			["AllocateDescriptor.SqlKeyword"] = Spelled(SqlStandardParser.ParseStatement("ALLOCATE SQL DESCRIPTOR 'd' WITH MAX 10"), typeof(Statement.AllocateDescriptor), nameof(Statement.AllocateDescriptor.SqlKeyword)),
			["DeallocateDescriptor.SqlKeyword"] = Spelled(SqlStandardParser.ParseStatement("DEALLOCATE SQL DESCRIPTOR 'd'"), typeof(Statement.DeallocateDescriptor), nameof(Statement.DeallocateDescriptor.SqlKeyword)),
			["GetDescriptor.SqlKeyword"] = Spelled(SqlStandardParser.ParseStatement("GET SQL DESCRIPTOR 'd' :n = COUNT"), typeof(Statement.GetDescriptor), nameof(Statement.GetDescriptor.SqlKeyword)),
			["SetDescriptor.SqlKeyword"] = Spelled(SqlStandardParser.ParseStatement("SET SQL DESCRIPTOR 'd' COUNT = 2"), typeof(Statement.SetDescriptor), nameof(Statement.SetDescriptor.SqlKeyword)),
			["Parameter.IndicatorKeyword"] = Spelled(SqlStandardParser.ParseStatement("SELECT :a INDICATOR :b FROM t"), typeof(Expression.Parameter), nameof(Expression.Parameter.IndicatorKeyword)),
			["TableArgument.PartitionParenthesized"] = (
				new Expression.TableArgument(A, true) { PartitionBy = [A] },
				new Expression.TableArgument(A, true) { PartitionBy = [A], PartitionParenthesized = true }),
			["TableArgument.OrderByParenthesized"] = (
				new Expression.TableArgument(A, true) { OrderBy = [new SortItem(A)] },
				new Expression.TableArgument(A, true) { OrderBy = [new SortItem(A)], OrderByParenthesized = true }),
			["Named.TableKeyword"] = Spelled(SqlStandardParser.ParseStatement("GRANT SELECT ON TABLE t TO u"), typeof(PrivilegeObject.Named), nameof(PrivilegeObject.Named.TableKeyword)),
			["TopClause.Parentheses"] = Spelled(TransactSqlParser.ParseStatement("SELECT TOP (1) a FROM t"), typeof(TopClause), nameof(TopClause.Parentheses)),
			["Commit.Work"] = Spelled(TransactSqlParser.ParseStatement("COMMIT WORK"), typeof(Statement.Commit), nameof(Statement.Commit.Work)),
			["Rollback.Work"] = Spelled(TransactSqlParser.ParseStatement("ROLLBACK WORK"), typeof(Statement.Rollback), nameof(Statement.Rollback.Work)),
			["GoTo.TwoWordKeyword"] = (
				new Statement.Whenever { Condition = new SqlCondition.Major(SqlConditionMajor.Exception), Action = new ConditionAction.GoTo("l", false) },
				new Statement.Whenever { Condition = new SqlCondition.Major(SqlConditionMajor.Exception), Action = new ConditionAction.GoTo("l", true) }),
			["Comparison.Exclamation"] = (
				new Expression.Comparison(A, ComparisonOperator.NotEqual, B),
				new Expression.Comparison(A, ComparisonOperator.NotEqual, B, Exclamation: true)),
			["Updatability.Underscored"] = (
				new FileGroupChange.Updatability(FileGroupUpdatability.ReadOnly, false),
				new FileGroupChange.Updatability(FileGroupUpdatability.ReadOnly, true)),
			["DropRoutine.Proc"] = (
				new Statement.DropRoutine { Routines = [Routine] },
				new Statement.DropRoutine { Routines = [Routine], Proc = true }),
			["SetTransaction.Tran"] = (
				new Statement.SetTransaction(),
				new Statement.SetTransaction { Tran = true }),
			["BeginTransaction.Tran"] = (
				new Statement.BeginTransaction(),
				new Statement.BeginTransaction(Tran: true)),
			["SaveTransaction.Tran"] = (
				new Statement.SaveTransaction(Saved),
				new Statement.SaveTransaction(Saved, Tran: true)),
			// The three cursor flags are asserted on the statement that writes them and not on the node
			// that holds them: a spelling only reaches the text through DECLARE CURSOR, so a pair of bare
			// CursorProperties would be two nodes the writer does not take, which this test passes and
			// which proves nothing about the flag.
			["Privileges.To"] = (
				new Statement.Revoke { Body = Revoked(false) },
				new Statement.Revoke { Body = Revoked(true) }),
			["Privilege.Abbreviated"] = (
				Granted(null, new Privilege(PrivilegeKind.AllPrivileges, [], [])),
				Granted(null, new Privilege(PrivilegeKind.AllPrivileges, [], [], Abbreviated: true))),
			["DeclareCursor.Extended"] = (
				Declared(Scrolling(false)),
				Declared(Scrolling(false)) with { Extended = true }),
			["CursorProperties.ForwardOnly"] = (
				Declared(Scrolling(false)),
				Declared(Scrolling(true))),
			["Query.UpdatabilityBeforeOptions"] = (
				Declared(new CursorProperties(null, null, null, null), false),
				Declared(new CursorProperties(null, null, null, null), true)),
			["Select.Table"] = (
				new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([new TableSource.Named(T)]) },
				new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([new TableSource.Named(T)]), Table = true }),
			["SetOperation.Distinct"] = (
				Combined(SetOperator.Union),
				Combined(SetOperator.Union, distinct: true)),
			// PostgreSQL's spellings beside the standard's: a one-word null test, a colon slice, a count before a start, bracketed array types, one-word time zone types, `bool`.
			["IsNull.Postfix"] = (
				new Expression.IsNull(A, false),
				new Expression.IsNull(A, false) { Postfix = true }),
			["Element.Colon"] = (
				new Expression.Element(A, Number("1"), Number("2")),
				new Expression.Element(A, Number("1"), Number("2")) { Colon = true }),
			["Substring.ForFirst"] = (
				new Expression.Substring(A, Number("1"), Number("2"), null),
				new Expression.Substring(A, Number("1"), Number("2"), null) { ForFirst = true }),
			["Array.Brackets"] = (
				new DataType.Array(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, 3),
				new DataType.Array(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, 3) { Brackets = true }),
			["DateTime.Abbreviated"] = (
				new DataType.DateTime(DateTimeTypeKind.Timestamp, null, TimeZoneMode.With),
				new DataType.DateTime(DateTimeTypeKind.Timestamp, null, TimeZoneMode.With) { Abbreviated = true }),
			["Argument.ColonEquals"] = (
				new Expression.Invocation(new QualifiedName(new Identifier("f")), [new Argument(A, new Identifier("p"), true)]),
				new Expression.Invocation(new QualifiedName(new Identifier("f")), [new Argument(A, new Identifier("p"), true) { ColonEquals = true }])),
			["Named.Star"] = (
				new TableSource.Named(T),
				new TableSource.Named(T) { Star = true }),
			["Boolean.Abbreviated"] = (
				new DataType.Boolean(),
				new DataType.Boolean { Abbreviated = true }),
			// PostgreSQL's LIMIT n for FETCH FIRST n ROWS ONLY, and its OFFSET after the count.
			["Limit.LimitKeyword"] = (
				Selected with { Limit = new Limit { Count = B, FetchRowWord = RowWord.Rows } },
				Selected with { Limit = new Limit { Count = B, LimitKeyword = true } }),
			// PostgreSQL's spellings of the transaction statements: BEGIN, END, ABORT, the word SAVEPOINT left out.
			["StartTransaction.Begin"] = (
				new Statement.StartTransaction(),
				new Statement.StartTransaction { Begin = true }),
			["Commit.End"] = (
				new Statement.Commit(),
				new Statement.Commit { End = true }),
			["Rollback.Abort"] = (
				new Statement.Rollback(),
				new Statement.Rollback { Abort = true }),
			["Rollback.SavepointKeywordOmitted"] = (
				new Statement.Rollback { ToSavepoint = new Identifier("s") },
				new Statement.Rollback { ToSavepoint = new Identifier("s"), SavepointKeywordOmitted = true }),
			["ReleaseSavepoint.SavepointKeywordOmitted"] = (
				new Statement.ReleaseSavepoint { Name = new Identifier("s") },
				new Statement.ReleaseSavepoint { Name = new Identifier("s"), SavepointKeywordOmitted = true }),
			["SetTransaction.Session"] = (
				new Statement.SetTransaction { Modes = [new TransactionMode.Access(TransactionAccess.ReadOnly)] },
				new Statement.SetTransaction { Modes = [new TransactionMode.Access(TransactionAccess.ReadOnly)], Session = true }),
			["DeallocatePrepare.PrepareOmitted"] = (
				new Statement.DeallocatePrepare { Statement = new StatementReference(new Identifier("p")) },
				new Statement.DeallocatePrepare { Statement = new StatementReference(new Identifier("p")), PrepareOmitted = true }),
			// PostgreSQL's own statements, each spelling against its plain form; the standard's writer refuses both.
			["SetParameter.EqualsSign"] = (
				new Statement.SetParameter(T, [A]),
				new Statement.SetParameter(T, [A]) { EqualsSign = true }),
			["Explain.Bare"] = (
				new Statement.Explain([new Option(new Identifier("verbose"), null, [])], new Statement.Select { Query = Selected }),
				new Statement.Explain([new Option(new Identifier("verbose"), null, [])], new Statement.Select { Query = Selected }) { Bare = true }),
			["Do.LanguageFirst"] = (
				new Statement.Do(new LiteralValue.String("x"), A),
				new Statement.Do(new LiteralValue.String("x"), A) { LanguageFirst = true }),
			["DeallocateAll.PrepareKeyword"] = (
				new Statement.DeallocateAll(),
				new Statement.DeallocateAll { PrepareKeyword = true }),
			["LockTable.TableOmitted"] = (
				new Statement.LockTable([new TableSource.Named(T)]),
				new Statement.LockTable([new TableSource.Named(T)]) { TableOmitted = true }),
			["Discard.Temporary"] = (
				new Statement.Discard(DiscardTarget.Temp),
				new Statement.Discard(DiscardTarget.Temp) { Temporary = true }),
			["FetchCursor.InKeyword"] = (
				new Statement.FetchCursor { Cursor = new CursorReference(T), FromKeyword = true },
				new Statement.FetchCursor { Cursor = new CursorReference(T), InKeyword = true }),
			["MoveCursor.InKeyword"] = (
				new Statement.MoveCursor { Cursor = new CursorReference(T), FromKeyword = true },
				new Statement.MoveCursor { Cursor = new CursorReference(T), InKeyword = true }),
			["FetchOrientation.KindOmitted"] = (
				new Statement.MoveCursor { Cursor = new CursorReference(T), Orientation = new FetchOrientation(FetchOrientationKind.Forward) { All = true } },
				new Statement.MoveCursor { Cursor = new CursorReference(T), Orientation = new FetchOrientation(FetchOrientationKind.Forward) { All = true, KindOmitted = true } }),
			["Vacuum.Bare"] = (
				new Statement.Vacuum([new Option(new Identifier("full"), null, [])], []),
				new Statement.Vacuum([new Option(new Identifier("full"), null, [])], []) { Bare = true }),
			["Analyze.Bare"] = (
				new Statement.Analyze([new Option(new Identifier("verbose"), null, [])], []),
				new Statement.Analyze([new Option(new Identifier("verbose"), null, [])], []) { Bare = true }),
			["Analyze.British"] = (
				new Statement.Analyze([], []),
				new Statement.Analyze([], []) { British = true }),
			["Copy.WithKeyword"] = (
				new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = StandardStream.Stdin },
				new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = StandardStream.Stdin, WithKeyword = true }),
			["Copy.BinaryBeforeTable"] = (
				new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = StandardStream.Stdin, Options = [new Option(new Identifier("format"), new Expression.Reference(new QualifiedName([new Identifier("binary")])), [])] },
				new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = StandardStream.Stdin, Options = [new Option(new Identifier("format"), new Expression.Reference(new QualifiedName([new Identifier("binary")])), [])], BinaryBeforeTable = true }),
			["Copy.DelimitersClause"] = (
				new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = StandardStream.Stdin, Options = [new Option(new Identifier("delimiter"), new LiteralValue.String(","), [])] },
				new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = StandardStream.Stdin, Options = [new Option(new Identifier("delimiter"), new LiteralValue.String(","), [])], DelimitersClause = true }),
			["Copy.Bare"] = (
				new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = StandardStream.Stdin, Options = [new Option(new Identifier("freeze"), new LiteralValue.Boolean(BooleanLiteral.True), [])] },
				new Statement.Copy { Table = new TableSource.Named(T), Direction = CopyDirection.From, Stream = StandardStream.Stdin, Options = [new Option(new Identifier("freeze"), new LiteralValue.Boolean(BooleanLiteral.True), [])], Bare = true }),
			// PostgreSQL's TRUNCATE without the word TABLE.
			["TruncateTable.TableOmitted"] = (
				new Statement.TruncateTable { Target = new TableSource.Named(T) },
				new Statement.TruncateTable { Target = new TableSource.Named(T), TableOmitted = true }),
			["Limit.OffsetAfter"] = (
				Selected with { Limit = new Limit { Offset = A, Count = B, FetchRowWord = RowWord.Rows } },
				Selected with { Limit = new Limit { Offset = A, Count = B, FetchRowWord = RowWord.Rows, OffsetAfter = true } }),
			// How a constant written as quoted text was written: continued parts, small letters, PostgreSQL's forms.
			["String.Spelling"] = (
				new LiteralValue.String("ab"),
				new LiteralValue.String("ab") { Spelling = new LiteralSpelling("'a' 'b'") }),
			["Binary.Spelling"] = (
				new LiteralValue.Binary("0A"),
				new LiteralValue.Binary("0A") { Spelling = new LiteralSpelling("x'0a'") }),
			["BitString.Spelling"] = (
				new LiteralValue.BitString("01"),
				new LiteralValue.BitString("01") { Spelling = new LiteralSpelling("b'01'") }),
			["DateTime.Spelling"] = (
				new LiteralValue.DateTime(DateTimeLiteralKind.Date, "2020-01-01"),
				new LiteralValue.DateTime(DateTimeLiteralKind.Date, "2020-01-01") { Spelling = new LiteralSpelling("E'2020-01-01'") }),
			["Interval.Spelling"] = (
				new LiteralValue.Interval("1", new IntervalQualifier(DateTimeField.Day)),
				new LiteralValue.Interval("1", new IntervalQualifier(DateTimeField.Day)) { Spelling = new LiteralSpelling("$$1$$") }),
			["Typed.Spelling"] = (
				new LiteralValue.Typed(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, "1"),
				new LiteralValue.Typed(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, "1") { Spelling = new LiteralSpelling("U&'\\0031'") }),
			// T-SQL's type named as an identifier, the same type as its key word.
			["DataType.WrittenName"] = (
				new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int },
				new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int, WrittenName = new QualifiedName([new Identifier("[int]", IdentifierStyle.Bracketed)]) }),
			// T-SQL's escape in ODBC's braces.
			["Like.BracedEscape"] = (
				new Expression.Like(A, false, LikeKind.Like, B, A),
				new Expression.Like(A, false, LikeKind.Like, B, A) { BracedEscape = true }),
			// T-SQL's TABLESAMPLE may leave its only method out.
			["SampleClause.MethodOmitted"] = (
				Sampled(false),
				Sampled(true)),
			// T-SQL's full-text rowsets read one column in brackets or without them.
			["ContainsTable.ColumnsBracketed"] = (
				Joined(new TableSource.ContainsTable(T, [Searched()], A, null, null)),
				Joined(new TableSource.ContainsTable(T, [Searched()], A, null, null) { ColumnsBracketed = true })),
			["FreetextTable.ColumnsBracketed"] = (
				Joined(new TableSource.FreetextTable(T, [new Expression.Asterisk()], A, null, null)),
				Joined(new TableSource.FreetextTable(T, [new Expression.Asterisk()], A, null, null) { ColumnsBracketed = true })),
			// T-SQL's DELETE may leave its FROM out, and MERGE its INTO.
			["Delete.FromOmitted"] = (
				new Statement.Delete { Target = new TableSource.Named(T) },
				new Statement.Delete { Target = new TableSource.Named(T), FromOmitted = true }),
			["NotMatched.ByTarget"] = (
				Merged() with { Clauses = [new MergeClause.NotMatched(new MergeInsertAction([], null, [A]))] },
				Merged() with { Clauses = [new MergeClause.NotMatched(new MergeInsertAction([], null, [A])) { ByTarget = true }] }),
			["Merge.IntoOmitted"] = (
				Merged(),
				Merged() with { IntoOmitted = true }),
			// T-SQL's + after SHORTEST_PATH's steps is {1,} written short.
			["GraphQuantifier.Plus"] = (
				Matched(Shortest(new GraphQuantifier(1, null, false))),
				Matched(Shortest(new GraphQuantifier(1, null, true)))),
			// T-SQL's `x = a`, the alias first.
			["ExpressionItem.AliasFirst"] = (
				Selected with { Columns = [new SelectColumn.ExpressionItem(A, new Identifier("x"))] },
				Selected with { Columns = [new SelectColumn.ExpressionItem(A, new Identifier("x")) { AliasFirst = true }] }),
			// T-SQL's ELEMENTS ABSENT, which means what ELEMENTS alone means.
			["ForDirective.Absent"] = (
				Selected with { For = new ForClause.Xml(XmlMode.Auto, null, [new ForDirective(ForDirectiveKind.Elements)]) },
				Selected with { For = new ForClause.Xml(XmlMode.Auto, null, [new ForDirective(ForDirectiveKind.Elements, Absent: true)]) }),
			// T-SQL's ALTER TABLE: a constraint dropped without its word, and an altered column's type written alone.
			["DropConstraint.ConstraintKeywordOmitted"] = (
				Altered(new AlterTableAction.DropConstraint(T, null)),
				Altered(new AlterTableAction.DropConstraint(T, null) { ConstraintKeywordOmitted = true })),
			["SetDataType.SetDataTypeOmitted"] = (
				Altered(new AlterTableAction.AlterColumn(new Identifier("c"), new AlterColumnAction.SetDataType(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }), true)),
				Altered(new AlterTableAction.AlterColumn(new Identifier("c"), Typed(), true))),
			// T-SQL's key with its old options outside brackets, and a column's FOREIGN KEY with no columns.
			["Unique.OptionsUnbracketed"] = (
				Tabled(null, Keyed(false)),
				Tabled(null, Keyed(true))),
			["ForeignKey.ForeignKeyWords"] = (
				Tabled(null, Optioned(new ColumnOption.Constraint(new Constraint.ForeignKey([], null, Referenced())))),
				Tabled(null, Optioned(new ColumnOption.Constraint(new Constraint.ForeignKey([], null, Referenced()) { ForeignKeyWords = true })))),
			["UpdatabilityClause.Underscored"] = (
				Declared(new CursorProperties(null, null, null, null), false, false),
				Declared(new CursorProperties(null, null, null, null), false, true)),
			// T-SQL's full-text index: its options without their brackets, and a setting's = left out.
			["CreateFullTextIndex.OptionsUnbracketed"] = (
				new Statement.CreateFullTextIndex(T, [], I) { Options = [Set("CHANGE_TRACKING", "AUTO")] },
				new Statement.CreateFullTextIndex(T, [], I) { Options = [Set("CHANGE_TRACKING", "AUTO")], OptionsUnbracketed = true }),
			["SetChangeTracking.EqualsOmitted"] = (
				FullText(new FullTextAlteration.SetChangeTracking(new Identifier("AUTO"))),
				FullText(new FullTextAlteration.SetChangeTracking(new Identifier("AUTO")) { EqualsOmitted = true })),
			["SetStopList.EqualsOmitted"] = (
				FullText(new FullTextAlteration.SetStopList(null, true, false)),
				FullText(new FullTextAlteration.SetStopList(null, true, false) { EqualsOmitted = true })),
			["SetSearchPropertyList.EqualsOmitted"] = (
				FullText(new FullTextAlteration.SetSearchPropertyList(null, true)),
				FullText(new FullTextAlteration.SetSearchPropertyList(null, true) { EqualsOmitted = true })),
			// T-SQL's options: a value after the name with no =. No place writes it yet, so the writer refuses the flag where it stands.
			["Option.EqualsOmitted"] = (
				XmlWith(Set("PAD_INDEX", "ON")),
				XmlWith(Set("PAD_INDEX", "ON") with { EqualsOmitted = true })),
			// T-SQL's UPDATE STATISTICS t s, one name without its brackets.
			["UpdateStatistics.NameUnbracketed"] = (
				new Statement.UpdateStatistics(T) { Names = [new Identifier("s")] },
				new Statement.UpdateStatistics(T) { Names = [new Identifier("s")], NameUnbracketed = true }),
			// Procedural: a natively compiled block's isolation level, written TRAN or TRANSACTION.
			["Isolation.Tran"] = (
				new Statement.Compound([new Statement.Break()]) { Atomic = [new AtomicOption.Isolation(IsolationLevel.Snapshot), new AtomicOption.Setting(new Option(new Identifier("LANGUAGE"), new Expression.Reference(new QualifiedName([new Identifier("us_english")])), []))] },
				new Statement.Compound([new Statement.Break()]) { Atomic = [new AtomicOption.Isolation(IsolationLevel.Snapshot) { Tran = true }, new AtomicOption.Setting(new Option(new Identifier("LANGUAGE"), new Expression.Reference(new QualifiedName([new Identifier("us_english")])), []))] }),
			// Procedural: AS written between a variable and its type, or its TABLE.
			["Typed.AsKeyword"] = (
				new Statement.DeclareVariables([new VariableDeclaration.Typed(new Identifier("@a"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null)]),
				new Statement.DeclareVariables([new VariableDeclaration.Typed(new Identifier("@a"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null) { AsKeyword = true }])),
			["Table.AsKeyword"] = (
				new Statement.DeclareVariables([new VariableDeclaration.Table(new Identifier("@t"), [new TableElement.Column(new ColumnDefinition(new Identifier("c"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null, [], null))])]),
				new Statement.DeclareVariables([new VariableDeclaration.Table(new Identifier("@t"), [new TableElement.Column(new ColumnDefinition(new Identifier("c"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null, [], null))]) { AsKeyword = true }])),
			// Routines: EXEC written for EXECUTE before a string run.
			["ExecuteString.Exec"] = (
				new Statement.ExecuteString(new LiteralValue.String("SELECT 1"), []),
				new Statement.ExecuteString(new LiteralValue.String("SELECT 1"), []) { Exec = true }),
			// Routines: PROC for PROCEDURE, and a parameter's OUT for OUTPUT and AS before its type.
			["RoutineDefinition.Proc"] = (
				Procedure(Parameter()),
				Procedure(Parameter()) with { Definition = Procedure(Parameter()).Definition with { Proc = true } }),
			["ParameterDefinition.ShortOutput"] = (
				Procedure(Parameter() with { Mode = ParameterMode.Out }),
				Procedure(Parameter() with { Mode = ParameterMode.Out, ShortOutput = true })),
			["ParameterDefinition.AsKeyword"] = (
				Procedure(Parameter()),
				Procedure(Parameter() with { AsKeyword = true })),
			// Routines: a T-SQL trigger's FOR written for AFTER.
			["CreateTrigger.For"] = (
				Triggered(false),
				Triggered(true)),
			// Database: SECONDS written after the number of a ROLLBACK AFTER.
			["RollbackAfter.Seconds"] = (
				new Statement.AlterDatabase(new Identifier("d"), new AlterDatabaseAction.Set([new Option(new Identifier("SINGLE_USER"), null, [])])) { Termination = new Termination.RollbackAfter(new LiteralValue.Numeric("5", NumericLiteralKind.DecimalInteger)) },
				new Statement.AlterDatabase(new Identifier("d"), new AlterDatabaseAction.Set([new Option(new Identifier("SINGLE_USER"), null, [])])) { Termination = new Termination.RollbackAfter(new LiteralValue.Numeric("5", NumericLiteralKind.DecimalInteger)) { Seconds = true } }),
			// Database: PRIMARY written after ON.
			["CreateDatabase.Primary"] = (
				new Statement.CreateDatabase(new Identifier("d")) { Files = [new DatabaseFile([new Option(new Identifier("NAME"), new Expression.Reference(new QualifiedName([new Identifier("f")])), [])])] },
				new Statement.CreateDatabase(new Identifier("d")) { Files = [new DatabaseFile([new Option(new Identifier("NAME"), new Expression.Reference(new QualifiedName([new Identifier("f")])), [])])], Primary = true }),
			// Writer round: EXEC AS, a procedure's parameters without brackets, a function's body with no AS.
			["ExecuteAs.Exec"] = (
				new Statement.ExecuteAs(new DotGram.Sql.Ast.ExecutionContext(ExecutionContextKind.Caller, null)),
				new Statement.ExecuteAs(new DotGram.Sql.Ast.ExecutionContext(ExecutionContextKind.Caller, null)) { Exec = true }),
			["RoutineDefinition.Unbracketed"] = (
				Procedure(Parameter()),
				Procedure(Parameter()) with { Definition = Procedure(Parameter()).Definition with { Unbracketed = true } }),
			["RoutineDefinition.AsOmitted"] = (
				Scalar(false),
				Scalar(true)),
			// Security: FROM written for FOR in a user's source, and a login's password words in the other order.
			["Login.From"] = (
				new Statement.CreateUser(new Identifier("u")) { Source = new UserSource.Login(new Identifier("l")) },
				new Statement.CreateUser(new Identifier("u")) { Source = new UserSource.Login(new Identifier("l")) { From = true } }),
			["Certificate.From"] = (
				new Statement.CreateUser(new Identifier("u")) { Source = new UserSource.Certificate(new Identifier("c")) },
				new Statement.CreateUser(new Identifier("u")) { Source = new UserSource.Certificate(new Identifier("c")) { From = true } }),
			["AsymmetricKey.From"] = (
				new Statement.CreateUser(new Identifier("u")) { Source = new UserSource.AsymmetricKey(new Identifier("k")) },
				new Statement.CreateUser(new Identifier("u")) { Source = new UserSource.AsymmetricKey(new Identifier("k")) { From = true } }),
			["ExternalProvider.From"] = (
				new Statement.CreateUser(new Identifier("u")) { Source = new UserSource.ExternalProvider() },
				new Statement.CreateUser(new Identifier("u")) { Source = new UserSource.ExternalProvider() { From = true } }),
			["Password.MustChangeFirst"] = (
				new Statement.CreateLogin(new Identifier("l"), new LoginSource.Password(new LiteralValue.String("p")) { Hashed = true, MustChange = true }),
				new Statement.CreateLogin(new Identifier("l"), new LoginSource.Password(new LiteralValue.String("p")) { Hashed = true, MustChange = true, MustChangeFirst = true })),
			// Broker: DIALOG CONVERSATION against DIALOG, and a lone handle in brackets or bare.
			["BeginDialog.Conversation"] = (
				new Statement.BeginDialog(new Identifier("@h"), new QualifiedName([new Identifier("s")]), new LiteralValue.String("t")),
				new Statement.BeginDialog(new Identifier("@h"), new QualifiedName([new Identifier("s")]), new LiteralValue.String("t")) { Conversation = true }),
			["Send.Bracketed"] = (
				new Statement.Send([new Expression.Variable(new Identifier("@h"))]),
				new Statement.Send([new Expression.Variable(new Identifier("@h"))]) { Bracketed = true }),
			// Monitoring: a comma after an audit action's bracket, and != against <>.
			["AuditAction.Comma"] = (
				new Statement.CreateServerAuditSpecification(new Identifier("s")) { Actions = [new AuditAction(AddOrDrop.Add, [new ActionWords([new Identifier("a")])])] },
				new Statement.CreateServerAuditSpecification(new Identifier("s")) { Actions = [new AuditAction(AddOrDrop.Add, [new ActionWords([new Identifier("a")])]) { Comma = true }] }),
			// Server: AS written after FOR, and DATA_MIRRORING for DATABASE_MIRRORING.
			["CreateEndpoint.TransportLast"] = (
				new Statement.CreateEndpoint(new Identifier("e")) { Payload = new EndpointPayload.Tsql([]), Transport = new EndpointTransport.Tcp([new Option(new Identifier("LISTENER_PORT"), new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger), [])]) },
				new Statement.CreateEndpoint(new Identifier("e")) { Payload = new EndpointPayload.Tsql([]), Transport = new EndpointTransport.Tcp([new Option(new Identifier("LISTENER_PORT"), new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger), [])]), TransportLast = true }),
			["AlterEndpoint.TransportLast"] = (
				new Statement.AlterEndpoint(new Identifier("e")) { Payload = new EndpointPayload.Tsql([]), Transport = new EndpointTransport.Tcp([new Option(new Identifier("LISTENER_PORT"), new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger), [])]) },
				new Statement.AlterEndpoint(new Identifier("e")) { Payload = new EndpointPayload.Tsql([]), Transport = new EndpointTransport.Tcp([new Option(new Identifier("LISTENER_PORT"), new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger), [])]), TransportLast = true }),
			["DatabaseMirroring.DataMirroring"] = (
				new Statement.CreateEndpoint(new Identifier("e")) { Payload = new EndpointPayload.DatabaseMirroring([]) },
				new Statement.CreateEndpoint(new Identifier("e")) { Payload = new EndpointPayload.DatabaseMirroring([]) { DataMirroring = true } }),
			["Compare.Exclamation"] = (
				new Statement.CreateEventSession(new Identifier("s"), EventScope.Server, [new EventSessionPiece.AddEvent(new QualifiedName([new Identifier("e")])) { Where = new EventPredicate.Compare(new QualifiedName([new Identifier("a")]), ComparisonOperator.NotEqual, new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger)) }]),
				new Statement.CreateEventSession(new Identifier("s"), EventScope.Server, [new EventSessionPiece.AddEvent(new QualifiedName([new Identifier("e")])) { Where = new EventPredicate.Compare(new QualifiedName([new Identifier("a")]), ComparisonOperator.NotEqual, new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger)) { Exclamation = true } }])),
			// PostgreSQL's IN OUT in a designator's parameters, against INOUT.
			["ParameterDefinition.InOutTwoWords"] = (
				new Statement.DropRoutine { Routines = [new RoutineDesignator(RoutineKind.Function, new QualifiedName(new Identifier("f")), [new ParameterDefinition(ParameterMode.InOut, null, new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, false, null)])] },
				new Statement.DropRoutine { Routines = [new RoutineDesignator(RoutineKind.Function, new QualifiedName(new Identifier("f")), [new ParameterDefinition(ParameterMode.InOut, null, new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, false, null) { InOutTwoWords = true }])] }),
			// PostgreSQL's CREATE TABLE: TEMP for TEMPORARY, WITHOUT OIDS, WITH OPTIONS left out, and WITH and BY left out of
			// a sequence's options.
			["CreateTable.TempWord"] = (
				new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([]), Scope = TableScope.Temporary },
				new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([]), Scope = TableScope.Temporary, TempWord = true }),
			["CreateTable.WithoutOids"] = (
				new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([]) },
				new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([]), WithoutOids = true }),
			["ColumnOptions.WithOptionsOmitted"] = (
				new Statement.CreateTable { Name = T, Contents = new TableContents.Typed(T, null, [new TableElement.ColumnOptions(new Identifier("a"), new ColumnOptionList(null, null, []))]) },
				new Statement.CreateTable { Name = T, Contents = new TableContents.Typed(T, null, [new TableElement.ColumnOptions(new Identifier("a"), new ColumnOptionList(null, null, [])) { WithOptionsOmitted = true }]) }),
			["SelectIntoTable.TempWord"] = (
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], IntoTable = new SelectIntoTable(T, null) { Scope = TableScope.Temporary } } },
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], IntoTable = new SelectIntoTable(T, null) { Scope = TableScope.Temporary, TempWord = true } } }),
			["SelectIntoTable.TableKeyword"] = (
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], IntoTable = new SelectIntoTable(T, null) } },
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], IntoTable = new SelectIntoTable(T, null) { TableKeyword = true } } }),
			["AsQuery.BracketsOmitted"] = (
				new Statement.CreateTable { Name = T, Contents = new TableContents.AsQuery([], new Query.Select { Columns = [new SelectColumn.All()] }, WithDataMode.WithData) },
				new Statement.CreateTable { Name = T, Contents = new TableContents.AsQuery([], new Query.Select { Columns = [new SelectColumn.All()] }, WithDataMode.WithData) { BracketsOmitted = true } }),
			["Start.WithOmitted"] = (
				Identified(new SequenceOption.Start(One)),
				Identified(new SequenceOption.Start(One) { WithOmitted = true })),
			["Increment.ByOmitted"] = (
				Identified(new SequenceOption.Increment(One)),
				Identified(new SequenceOption.Increment(One) { ByOmitted = true })),
			["Restart.WithOmitted"] = (
				Identified(new SequenceOption.Restart(One)),
				Identified(new SequenceOption.Restart(One) { WithOmitted = true })),
			// The remainder of the DDL statements.
			["IndexDefinition.OptionsUnbracketed"] = (
				new Statement.CreateIndex(T, new IndexDefinition(I) { Columns = [new IndexElement(A)], Options = [new Option(new Identifier("PAD_INDEX"), null, [])] }),
				new Statement.CreateIndex(T, new IndexDefinition(I) { Columns = [new IndexElement(A)], Options = [new Option(new Identifier("PAD_INDEX"), null, [])], OptionsUnbracketed = true })),
			["FullTextPredicate.ColumnsBracketed"] = (
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([new TableSource.Named(T)]), Where = new Expression.FullTextPredicate(FullTextPredicateKind.FreeText, [A], new LiteralValue.String("x")) } },
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([new TableSource.Named(T)]), Where = new Expression.FullTextPredicate(FullTextPredicateKind.FreeText, [A], new LiteralValue.String("x")) { ColumnsBracketed = true } } }),
			["Predict.DataFirst"] = (
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([new TableSource.Predict(new Expression.Variable(new Identifier("@m")), new TableSource.Named(T) { Alias = new Alias(new Identifier("d")) }, null, [new ColumnDefinition(new Identifier("s"), new DataType.Numeric(NumericTypeKind.Float), null, [], null)])]) } },
				new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([new TableSource.Predict(new Expression.Variable(new Identifier("@m")), new TableSource.Named(T) { Alias = new Alias(new Identifier("d")) }, null, [new ColumnDefinition(new Identifier("s"), new DataType.Numeric(NumericTypeKind.Float), null, [], null)]) { DataFirst = true }]) } }),
			["CreateSpatialIndex.UsingBracketed"] = (
				new Statement.CreateSpatialIndex(T, I, C) { Using = SpatialTessellation.GeographyGrid },
				new Statement.CreateSpatialIndex(T, I, C) { Using = SpatialTessellation.GeographyGrid, UsingBracketed = true }),
			["CreateFullTextIndex.FileGroupFirst"] = (
				new Statement.CreateFullTextIndex(T, [], I) { Catalog = new Identifier("c"), FileGroup = new Identifier("fg") },
				new Statement.CreateFullTextIndex(T, [], I) { Catalog = new Identifier("c"), FileGroup = new Identifier("fg"), FileGroupFirst = true }),
			["CreateFullTextIndex.CatalogBracketed"] = (
				new Statement.CreateFullTextIndex(T, [], I) { Catalog = new Identifier("c") },
				new Statement.CreateFullTextIndex(T, [], I) { Catalog = new Identifier("c"), CatalogBracketed = true }),
		};

		var marked = typeof(Statement).Assembly.GetTypes()
			.SelectMany(one => one.GetProperties())
			.Where(one => one.GetCustomAttributesData()
				.Any(attribute => attribute.AttributeType.Name == "SpellingAttribute"))
			.ToList();

		// A marked property is either a flag, which has two spellings and is asserted as a pair here,
		// or an enum, whose every value is a spelling -- so it belongs to the distinctness check over
		// Covered instead, and demanding a pair of it would ask the wrong question. What both roads
		// share is that a marked property nobody asserted fails: the enum has to be COVERED, not merely
		// mentioned.
		// A flag, or a spelling held as text — a type's name written as an identifier — is asserted as a pair.
		static bool Paired(System.Reflection.PropertyInfo one)
		{
			return one.PropertyType == typeof(bool) || !(Nullable.GetUnderlyingType(one.PropertyType) ?? one.PropertyType).IsEnum;
		}

		// A flag is named by its record and itself, and by the record's family too where two records of one name hold it.
		var held  = marked.Where(Paired).Select(static one => (Type: one.DeclaringType!, one.Name)).Distinct().ToList();
		var twice = held.GroupBy(static one => one.Type.Name + "." + one.Name).Where(static group => group.Count() > 1).Select(static group => group.Key).ToHashSet(StringComparer.Ordinal);
		var flags = held
			.Select(one => (twice.Contains(one.Type.Name + "." + one.Name) ? one.Type.DeclaringType!.Name + "." : "") + one.Type.Name + "." + one.Name)
			.OrderBy(one => one, StringComparer.Ordinal)
			.ToList();

		Assert.Equal(flags, pairs.Keys.OrderBy(one => one, StringComparer.Ordinal));

		foreach (var one in marked.Where(one => !Paired(one)))
		{
			// An optional enum in this tree is nullable, so what is covered is the enum inside it.
			var named = Nullable.GetUnderlyingType(one.PropertyType) ?? one.PropertyType;

			Assert.True(
				named.IsEnum && Covered.ContainsKey(named),
				one.DeclaringType!.Name + "." + one.Name + " is marked [Spelling] and is a "
					+ named.Name + ", so add it to Covered, where every value of it is asked for its own text.");
		}

		// PostgreSQL's own statements: the standard's writer refuses the node with the flag or without, and
		// PostgreSQL's writer is asked instead.
		var own = new HashSet<string>(StringComparer.Ordinal)
		{
			"SetParameter.EqualsSign", "Explain.Bare", "Do.LanguageFirst", "DeallocateAll.PrepareKeyword", "LockTable.TableOmitted", "Discard.Temporary",
			"StartTransaction.Begin", "Commit.End", "Rollback.Abort", "Rollback.SavepointKeywordOmitted", "ReleaseSavepoint.SavepointKeywordOmitted", "SetTransaction.Session", "DeallocatePrepare.PrepareOmitted",
			"FetchCursor.InKeyword", "MoveCursor.InKeyword", "FetchOrientation.KindOmitted", "Vacuum.Bare", "Analyze.Bare", "Analyze.British", "Copy.WithKeyword", "Copy.Bare",
			"Copy.BinaryBeforeTable", "Copy.DelimitersClause", "ParameterDefinition.InOutTwoWords", "CreateTable.TempWord", "CreateTable.WithoutOids",
			"ColumnOptions.WithOptionsOmitted", "Start.WithOmitted", "Increment.ByOmitted", "Restart.WithOmitted", "SelectIntoTable.TempWord", "SelectIntoTable.TableKeyword", "AsQuery.BracketsOmitted",
			"StartTransaction.Work", "MoveCursor.FromKeyword", "FetchCursor.FromKeyword", "ExclusionElement.OperatorKeyword", "Named.OperatorKeyword", "OperatorCall.OperatorKeyword",
			"Function.Lateral", "Unnest.Lateral", "RowsFrom.Lateral", "Trim.FromKeyword", "ReferencesSpecification.DeleteRuleFirst", "ConstraintCharacteristics.DeferrableFirst",
			"Limit.LimitAll", "Row.RowKeyword", "DateTime.Spelling", "Interval.Spelling", "Typed.Spelling",
			"WindowFrame.ExclusionOmitted", "ReferencesSpecification.MatchOmitted", "ConstraintCharacteristics.EnforcedOmitted", "Limit.CountOmitted", "CursorProperties.HoldabilityOmitted", "ParameterDefinition.ModeOmitted", "AsQuery.DataOmitted", "TruncateTable.BehaviorOmitted", "TruncateTable.IdentityOmitted", "SetParameter.ScopeOmitted",
			"SetTimeZone.ScopeOmitted", "SetRole.ScopeOmitted", "SetSessionAuthorization.ScopeOmitted", "DropRoutine.BehaviorOmitted", "DropTrigger.BehaviorOmitted", "DropCollation.BehaviorOmitted", "DropDomain.BehaviorOmitted", "DropObject.BehaviorOmitted", "DateTime.TimeZoneOmitted",
		};

		foreach (var (name, pair) in pairs)
		{
			if (own.Contains(name))
			{
				Assert.NotEqual(PostgreSqlWriter.Write(pair.Off), PostgreSqlWriter.Write(pair.On));
				continue;
			}

			var off = Written(pair.Off);
			// Only a flag no place reads yet may be refused; every other one must be written.
			// A spelling only another dialect's writer prints is refused by the standard's, which is its text being lost on purpose.
			var on  = name is "Option.EqualsOmitted" or "Named.Star" or "IsNull.Postfix" or "Element.Colon" or "Substring.ForFirst"
				or "Array.Brackets" or "DateTime.Abbreviated" or "Boolean.Abbreviated" or "Argument.ColonEquals" or "Limit.LimitKeyword" or "Limit.OffsetAfter" or "TruncateTable.TableOmitted"
				or "StartTransaction.Begin" or "Commit.End" or "Rollback.Abort" or "Rollback.SavepointKeywordOmitted" or "ReleaseSavepoint.SavepointKeywordOmitted" or "SetTransaction.Session"
				or "DeallocatePrepare.PrepareOmitted" or "SetParameter.EqualsSign" or "Explain.Bare" or "Do.LanguageFirst" or "DeallocateAll.PrepareKeyword" or "LockTable.TableOmitted" or "Discard.Temporary"
				? WrittenOrRefused(pair.On)
				: Written(pair.On);

			Assert.True(
				(off is null && on is null) || off != on,
				name + ": the writer takes the node and writes the same text either way, so the spelling is lost");

			// Written apart, and unequal, but equal all the same under the comparison that leaves spellings out.
			if (MoreThanTheSpelling.Contains(name))
				continue;

			Assert.False(pair.Off.Equals(pair.On), name + ": two nodes that differ only in this spelling are equal");
			Assert.True(SqlComparer.Semantic.Equals(pair.Off, pair.On), name + ": two nodes that differ only in this spelling are unequal under SqlComparer.Semantic");
			Assert.Equal(SqlComparer.Semantic.GetHashCode(pair.Off), SqlComparer.Semantic.GetHashCode(pair.On));
		}
	}

	/// <summary>
	/// The pairs of <see cref="Every_spelling_flag_reaches_the_text"/> whose two nodes differ in more than the flag, as the
	/// text a spelling stands beside does: equality is asked of each flag alone in <c>SpellingEqualityTests</c>.
	/// </summary>
	static readonly HashSet<string> MoreThanTheSpelling = new(StringComparer.Ordinal);

	/// <summary>A tree read with a spelling, and the same tree with that spelling turned off wherever it is held.</summary>
	static (ISqlNode Off, ISqlNode On) Spelled(ISqlNode on, Type type, string property)
	{
		var off = Spellings.With(on, type.GetProperty(property)!, false, out var found);

		return found ? (off, on) : throw new InvalidOperationException($"{type.Name}.{property} is held nowhere in {on}");
	}

	/// <summary>What the writer makes of a node, or null where it does not take the node at all.</summary>
	static string? Written(ISqlNode node)
	{
		try
		{
			return SqlWriter.Write(node);
		}
		catch (NotSupportedException)
		{
			return null;
		}
	}

	/// <summary>
	/// What the writer makes of a node with a spelling flag set, or null where it does not take the node or refuses
	/// the flag where it stands (<see cref="ArgumentException"/>), as it does a flag no place of the grammar reads yet:
	/// a refusal loses no spelling, it only never writes one.
	/// </summary>
	static string? WrittenOrRefused(ISqlNode node)
	{
		try
		{
			return Written(node);
		}
		catch (ArgumentException)
		{
			return null;
		}
	}

	[Theory]
	[InlineData("Max on a character type")]
	[InlineData("Max on a binary type")]
	[InlineData("Exclamation on a comparison")]
	[InlineData("Try on a cast")]
	[InlineData("Try on a convert")]
	[InlineData("Try on a parse")]
	[InlineData("DefaultValues on a MERGE insert")]
	[InlineData("HoldLock on READTEXT")]
	[InlineData("Bulk on WRITETEXT")]
	[InlineData("Log on UPDATETEXT")]
	[InlineData("NotMatchedBySource against Matched")]
	[InlineData("ForceSeek on CHANGETABLE CHANGES")]
	[InlineData("ForceSeek on CHANGETABLE VERSION")]
	[InlineData("ForPath on a table")]
	[InlineData("ForPath on a subquery")]
	[InlineData("AnchorLast on a shortest path")]
	[InlineData("LastNode on a graph node")]
	[InlineData("Over on a next value")]
	[InlineData("GraphPath on a call")]
	[InlineData("NotForReplication on a check")]
	[InlineData("NotForReplication on a reference")]
	[InlineData("IfExists on a column dropped")]
	[InlineData("IfExists on a constraint dropped")]
	[InlineData("Unique on an index")]
	[InlineData("All on a rebuild")]
	[InlineData("All on CHECK CONSTRAINT")]
	[InlineData("All on ENABLE TRIGGER")]
	[InlineData("Enable on triggers")]
	[InlineData("Enable on change tracking")]
	[InlineData("Add on a column property")]
	[InlineData("OnDeleteCascade on a connection")]
	[InlineData("Unique on CREATE INDEX")]
	[InlineData("Primary on an XML index")]
	[InlineData("All on ALTER INDEX")]
	[InlineData("AllPartitions on an index rebuilt")]
	[InlineData("StatisticalSemantics on a full-text column")]
	[InlineData("Add on a full-text column altered")]
	[InlineData("Off against System on a stoplist")]
	[InlineData("Off on a search property list")]
	[InlineData("Verb on a view")]
	[InlineData("a sequence's cache against none")]
	public void A_flag_changes_what_is_written(string which)
	{
		var type = new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int };
		var s    = new QualifiedName([new Identifier("s")]);

		var (without, with) = which switch
		{
			"Try on a cast" => (
				SqlWriter.Write(new Expression.Cast(A, type)),
				SqlWriter.Write(new Expression.Cast(A, type) { Try = true })),
			"Try on a convert" => (
				SqlWriter.Write(new Expression.Convert(type, A)),
				SqlWriter.Write(new Expression.Convert(type, A, Try: true))),
			"Try on a parse" => (
				SqlWriter.Write(new Expression.Parse(A, type)),
				SqlWriter.Write(new Expression.Parse(A, type, Try: true))),
			"DefaultValues on a MERGE insert" => (
				SqlWriter.Write(Merged() with { Clauses = [new MergeClause.NotMatched(new MergeInsertAction([], null, []))] }),
				SqlWriter.Write(Merged() with { Clauses = [new MergeClause.NotMatched(new MergeInsertAction([], null, []) { DefaultValues = true })] })),
			"NotMatchedBySource against Matched" => (
				SqlWriter.Write(Merged()),
				SqlWriter.Write(Merged() with { Clauses = [new MergeClause.NotMatchedBySource(new MergeMatchedAction.Delete())] })),
			"HoldLock on READTEXT" => (
				SqlWriter.Write(new Statement.ReadText(T, P, P, P, false)),
				SqlWriter.Write(new Statement.ReadText(T, P, P, P, true))),
			"Bulk on WRITETEXT" => (
				SqlWriter.Write(new Statement.WriteText(T, P, null, false, false, null)),
				SqlWriter.Write(new Statement.WriteText(T, P, null, true, false, null))),
			"Log on UPDATETEXT" => (
				SqlWriter.Write(new Statement.UpdateText(T, P, P, P, null, null, null, false, false, null)),
				SqlWriter.Write(new Statement.UpdateText(T, P, P, P, null, null, null, false, true, null))),
			"ForceSeek on CHANGETABLE CHANGES" => (
				SqlWriter.Write(Joined(new TableSource.ChangeTableChanges(T, A, false))),
				SqlWriter.Write(Joined(new TableSource.ChangeTableChanges(T, A, true)))),
			"ForceSeek on CHANGETABLE VERSION" => (
				SqlWriter.Write(Joined(new TableSource.ChangeTableVersion(T, [new Identifier("k")], [A], false))),
				SqlWriter.Write(Joined(new TableSource.ChangeTableVersion(T, [new Identifier("k")], [A], true)))),
			"ForPath on a table" => (
				SqlWriter.Write(Joined(new TableSource.Named(T))),
				SqlWriter.Write(Joined(new TableSource.Named(T) { ForPath = true }))),
			"ForPath on a subquery" => (
				SqlWriter.Write(Joined(new TableSource.Subquery(Selected))),
				SqlWriter.Write(Joined(new TableSource.Subquery(Selected) { ForPath = true }))),
			"AnchorLast on a shortest path" => (
				SqlWriter.Write(Matched(Shortest(new GraphQuantifier(1, 3, false)))),
				SqlWriter.Write(Matched(Shortest(new GraphQuantifier(1, 3, false), anchorLast: true)))),
			"LastNode on a graph node" => (
				SqlWriter.Write(Matched(new GraphPattern.Chain(Node("a"), [new GraphStep(new GraphEdge(new Identifier("e"), GraphDirection.Right), Node("b"))]))),
				SqlWriter.Write(Matched(new GraphPattern.Chain(Node("a", true), [new GraphStep(new GraphEdge(new Identifier("e"), GraphDirection.Right), Node("b"))])))),
			"GraphPath on a call" => (
				SqlWriter.Write(new Expression.Invocation(s, [new Argument(A)])),
				SqlWriter.Write(new Expression.Invocation(s, [new Argument(A)]) { GraphPath = true })),
			"Over on a next value" => (
				SqlWriter.Write(new Expression.NextValue(s)),
				SqlWriter.Write(new Expression.NextValue(s) { Over = new WindowSpecification(null, [], new OrderByClause([new SortItem(A)]), null) })),
			"NotForReplication on a check" => (
				SqlWriter.Write(Tabled(null, new TableElement.TableConstraint(new Constraint.Check(A)))),
				SqlWriter.Write(Tabled(null, new TableElement.TableConstraint(new Constraint.Check(A) { NotForReplication = true })))),
			"NotForReplication on a reference" => (
				SqlWriter.Write(Tabled(null, Optioned(new ColumnOption.Constraint(new Constraint.ForeignKey([], null, Referenced()))))),
				SqlWriter.Write(Tabled(null, Optioned(new ColumnOption.Constraint(new Constraint.ForeignKey([], null, Referenced() with { NotForReplication = true })))))),
			"IfExists on a column dropped" => (
				SqlWriter.Write(Altered(new AlterTableAction.DropColumn(new Identifier("c"), null, true))),
				SqlWriter.Write(Altered(new AlterTableAction.DropColumn(new Identifier("c"), null, true) { IfExists = true }))),
			"IfExists on a constraint dropped" => (
				SqlWriter.Write(Altered(new AlterTableAction.DropConstraint(T, null))),
				SqlWriter.Write(Altered(new AlterTableAction.DropConstraint(T, null) { IfExists = true }))),
			"Unique on an index" => (
				SqlWriter.Write(Tabled(null, Indexed(new IndexDefinition(new Identifier("i"))))),
				SqlWriter.Write(Tabled(null, Indexed(new IndexDefinition(new Identifier("i")) { Unique = true })))),
			"All on a rebuild" => (
				SqlWriter.Write(Altered(new AlterTableAction.Rebuild(null, false, []))),
				SqlWriter.Write(Altered(new AlterTableAction.Rebuild(null, true, [])))),
			"All on CHECK CONSTRAINT" => (
				SqlWriter.Write(Altered(new AlterTableAction.CheckConstraints(ConstraintCheck.Check, false, [new Identifier("c")]))),
				SqlWriter.Write(Altered(new AlterTableAction.CheckConstraints(ConstraintCheck.Check, true, [])))),
			"All on ENABLE TRIGGER" => (
				SqlWriter.Write(Altered(new AlterTableAction.Triggers(true, false, [new Identifier("g")]))),
				SqlWriter.Write(Altered(new AlterTableAction.Triggers(true, true, [])))),
			"Enable on triggers" => (
				SqlWriter.Write(Altered(new AlterTableAction.Triggers(false, true, []))),
				SqlWriter.Write(Altered(new AlterTableAction.Triggers(true, true, [])))),
			"Enable on change tracking" => (
				SqlWriter.Write(Altered(new AlterTableAction.ChangeTracking(false, []))),
				SqlWriter.Write(Altered(new AlterTableAction.ChangeTracking(true, [])))),
			"Add on a column property" => (
				SqlWriter.Write(Altered(new AlterTableAction.AlterColumn(new Identifier("c"), new AlterColumnAction.Property(false, ColumnPropertyKind.Sparse, null, []), true))),
				SqlWriter.Write(Altered(new AlterTableAction.AlterColumn(new Identifier("c"), new AlterColumnAction.Property(true, ColumnPropertyKind.Sparse, null, []), true)))),
			"OnDeleteCascade on a connection" => (
				SqlWriter.Write(Tabled(TableKind.Edge, new TableElement.TableConstraint(new Constraint.Connection([new EdgeConnection(T, U)], false)))),
				SqlWriter.Write(Tabled(TableKind.Edge, new TableElement.TableConstraint(new Constraint.Connection([new EdgeConnection(T, U)], true))))),
			"Unique on CREATE INDEX" => (
				SqlWriter.Write(Created(new IndexDefinition(I))),
				SqlWriter.Write(Created(new IndexDefinition(I) { Unique = true }))),
			"Primary on an XML index" => (
				SqlWriter.Write(new Statement.CreateXmlIndex(T, I, C)),
				SqlWriter.Write(new Statement.CreateXmlIndex(T, I, C) { Primary = true })),
			"All on ALTER INDEX" => (
				SqlWriter.Write(new Statement.AlterIndex(T, new IndexAlteration.Disable()) { Name = I }),
				SqlWriter.Write(new Statement.AlterIndex(T, new IndexAlteration.Disable()) { All = true })),
			"AllPartitions on an index rebuilt" => (
				SqlWriter.Write(new Statement.AlterIndex(T, new IndexAlteration.Rebuild(null, false, [])) { Name = I }),
				SqlWriter.Write(new Statement.AlterIndex(T, new IndexAlteration.Rebuild(null, true, [])) { Name = I })),
			"StatisticalSemantics on a full-text column" => (
				SqlWriter.Write(FullText(new FullTextAlteration.AddColumns([new FullTextIndexColumn(C)]))),
				SqlWriter.Write(FullText(new FullTextAlteration.AddColumns([new FullTextIndexColumn(C) { StatisticalSemantics = true }])))),
			"Add on a full-text column altered" => (
				SqlWriter.Write(FullText(new FullTextAlteration.AlterColumn(new FullTextIndexColumn(C), false))),
				SqlWriter.Write(FullText(new FullTextAlteration.AlterColumn(new FullTextIndexColumn(C), true)))),
			"Off against System on a stoplist" => (
				SqlWriter.Write(FullText(new FullTextAlteration.SetStopList(null, false, true))),
				SqlWriter.Write(FullText(new FullTextAlteration.SetStopList(null, true, false)))),
			"Off on a search property list" => (
				SqlWriter.Write(FullText(new FullTextAlteration.SetSearchPropertyList(new Identifier("p"), false))),
				SqlWriter.Write(FullText(new FullTextAlteration.SetSearchPropertyList(null, true)))),
			"Verb on a view" => (
				SqlWriter.Write(Viewed() with { Verb = DefinitionVerb.Alter }),
				SqlWriter.Write(Viewed() with { Verb = DefinitionVerb.CreateOrAlter })),
			"a sequence's cache against none" => (
				SqlWriter.Write(new Statement.CreateSequence { Name = T, Options = [new SequenceOption.Cache(null)] }),
				SqlWriter.Write(new Statement.CreateSequence { Name = T, Options = [new SequenceOption.NoCache()] })),
			"Max on a character type" => (
				SqlWriter.Write(new DataType.Character(CharacterTypeKind.CharacterVarying) { KindSpelling = CharacterTypeSpelling.Varchar }),
				SqlWriter.Write(new DataType.Character(CharacterTypeKind.CharacterVarying, Max: true) { KindSpelling = CharacterTypeSpelling.Varchar })),
			"Max on a binary type" => (
				SqlWriter.Write(new DataType.Binary(BinaryTypeKind.BinaryVarying) { KindSpelling = BinaryTypeSpelling.Varbinary }),
				SqlWriter.Write(new DataType.Binary(BinaryTypeKind.BinaryVarying, Max: true) { KindSpelling = BinaryTypeSpelling.Varbinary })),
			_ => (
				SqlWriter.Write(new Expression.Comparison(A, ComparisonOperator.NotEqual, B)),
				SqlWriter.Write(new Expression.Comparison(A, ComparisonOperator.NotEqual, B, Exclamation: true))),
		};

		Assert.NotEqual(without, with);
	}

	/// <summary>
	/// That a node holding two constructs where at most one may be written is refused, and that each of
	/// the two on its own is written.
	/// </summary>
	/// <remarks>
	/// <c>Rollback</c> has T-SQL's <c>Name</c> — a transaction or a savepoint, which its page does not
	/// distinguish — and the standard's <c>ToSavepoint</c>, which prints <c>TO SAVEPOINT s</c>. Two
	/// nullable properties of which at most one is set is a shape worth objecting to, and it earns its
	/// place only because something checks it: whatever the writer printed for a node with both would
	/// lose one of them, so it prints nothing. What the grammars may set is the grammars' own assertion,
	/// and belongs with the commit that teaches them to build these nodes.
	/// </remarks>
	[Fact]
	public void A_rollback_naming_a_transaction_and_a_savepoint_is_refused()
	{
		var named = new Statement.Rollback { Keyword = TransactionKeyword.Transaction, Name = Saved };
		var saved = new Statement.Rollback { ToSavepoint = new Identifier("s") };

		Assert.Contains("ROLLBACK TRANSACTION s", SqlWriter.Write(named), StringComparison.Ordinal);
		Assert.Contains("TO SAVEPOINT s", SqlWriter.Write(saved), StringComparison.Ordinal);

		var both = named with { ToSavepoint = new Identifier("s") };

		Assert.Throws<ArgumentException>(() => SqlWriter.Write(both));
	}

	/// <summary>
	/// That the three parts T-SQL's permission statements added reach the text: DENY, which the standard
	/// has no word for, a securable left out, and the column list on the securable.
	/// </summary>
	/// <remarks>
	/// No grammar builds these yet — T-SQL still reads its permissions into the old tree — so without a
	/// test here the writer's DENY arm is code nothing reaches, which is the state the enum arms were in
	/// when <c>NotLess</c> printed as <c>&gt;=</c>.
	/// </remarks>
	[Fact]
	public void The_permission_statements_write_what_T_SQL_adds()
	{
		var select = new Privilege(PrivilegeKind.Select, [], []);
		var table  = new QualifiedName([new Identifier("t")]);

		Assert.Equal(
			"DENY SELECT ON t TO PUBLIC CASCADE AS keeper",
			SqlWriter.Write(new Statement.Deny(
				[select],
				[new Grantee.Public()],
				new PrivilegeObject.Named(PrivilegeObjectKind.Table, table),
				Cascade: true,
				AsPrincipal: new Identifier("keeper"))).TrimEnd(';', ' '));

		// A server permission names no securable, so there is no ON at all.
		Assert.Equal(
			"GRANT SELECT TO PUBLIC",
			SqlWriter.Write(new Statement.Grant
			{
				Body = new GrantBody.Privileges([select], null, [new Grantee.Public()], false, false, null),
			}).TrimEnd(';', ' '));

		// And the column list that follows the SECURABLE rather than the permission.
		Assert.Contains(
			"ON t (a, b)",
			SqlWriter.Write(new Statement.Grant
			{
				Body = new GrantBody.Privileges(
					[select],
					new PrivilegeObject.Named(PrivilegeObjectKind.Table, table, Columns: [new Identifier("a"), new Identifier("b")]),
					[new Grantee.Public()], false, false, null),
			}),
			StringComparison.Ordinal);

		// T-SQL's permissions, its two shorter spellings, a securable's class, and NULL among the grantees.
		Assert.Equal(
			"GRANT ALL, EXEC, EXECUTE, VIEW DEFINITION (c) ON SCHEMA::s TO u, NULL WITH GRANT OPTION",
			SqlWriter.Write(new Statement.Grant
			{
				Body = new GrantBody.Privileges(
					[
						new Privilege(PrivilegeKind.AllPrivileges, [], [], Abbreviated: true),
						new Privilege(PrivilegeKind.Execute, [], [], Abbreviated: true),
						new Privilege(PrivilegeKind.Execute, [], []),
						new Privilege(PrivilegeKind.ViewDefinition, [new Identifier("c")], []),
					],
					Securable(SecurableClass.Schema),
					[new Grantee.Identifier(new AuthorizationIdentifier(new Identifier("u"))), new Grantee.Null()],
					false,
					true,
					null),
			}).TrimEnd(';', ' '));

		Assert.Equal(
			"DENY ALTER ON DATABASE SCOPED CREDENTIAL::s TO NULL",
			SqlWriter.Write(new Statement.Deny(
				[new Privilege(PrivilegeKind.Alter, [], [])],
				[new Grantee.Null()],
				Securable(SecurableClass.DatabaseScopedCredential))).TrimEnd(';', ' '));
	}

	/// <summary>
	/// That T-SQL's shorter spelling is refused on a permission that has none, and that a securable is
	/// written with its class or without one.
	/// </summary>
	/// <remarks>
	/// <c>Abbreviated</c> is <c>ALL</c> and <c>EXEC</c>; on <c>SELECT</c> there is no text for it, and
	/// printing <c>SELECT</c> would lose the flag. A class beside the standard's kind word has no text
	/// either, and needs no refusal: <c>PrivilegeObject.Classed</c> has no kind to set.
	/// </remarks>
	[Fact]
	public void A_permission_part_with_no_text_is_refused()
	{
		var select = new Privilege(PrivilegeKind.Select, [], []);

		Assert.Throws<ArgumentOutOfRangeException>(() => SqlWriter.Write(Granted(null, select with { Abbreviated = true })));

		Assert.Contains("ON OBJECT::s", SqlWriter.Write(Granted(Securable(SecurableClass.Object), select)), StringComparison.Ordinal);
		Assert.Contains("ON s TO",      SqlWriter.Write(Granted(Securable(null), select)), StringComparison.Ordinal);
		Assert.Contains(
			"ON SCHEMA::s (c)",
			SqlWriter.Write(Granted(new PrivilegeObject.Classed(SecurableClass.Schema, new QualifiedName([new Identifier("s")]), [new Identifier("c")]), select)),
			StringComparison.Ordinal);
	}

	/// <summary>One binary string, written in each reading's own form: the standard's X and quotes, T-SQL's 0x.</summary>
	[Fact]
	public void A_binary_literal_writes_its_own_introducer()
	{
		Assert.Equal("X'0A'", SqlWriter.Write(new LiteralValue.Binary("0A")));
		Assert.Equal("0x0A", TransactSqlWriter.Write(new LiteralValue.Binary("0A")));
	}

	/// <summary>
	/// That a T-SQL value the writer has no text for is refused rather than written as something else.
	/// </summary>
	[Theory]
	[InlineData("Modifier on xml without a schema")]
	[InlineData("BracedEscape without an escape")]
	[InlineData("BracedEscape on SIMILAR TO")]
	[InlineData("a spelling a date part has no word for")]
	[InlineData("a variable that is not one")]
	[InlineData("TRY_CAST with a format")]
	[InlineData("an ODBC call without brackets that holds more than its name")]
	[InlineData("a 0x literal in quotes")]
	[InlineData("a written name that is not the key word")]
	[InlineData("a written name qualified by other than sys")]
	[InlineData("a written name on a type of several words")]
	[InlineData("a written name on a named type")]
	[InlineData("GraphPath with a WITHIN GROUP order")]
	[InlineData("an alias on an INSERT's target")]
	[InlineData("a sample on a DELETE's target")]
	[InlineData("a subquery as an UPDATE's target")]
	[InlineData("an alias on a table variable target")]
	[InlineData("an OUTPUT with no item")]
	[InlineData("an OUTPUT's columns without INTO")]
	[InlineData("a second OUTPUT without INTO")]
	[InlineData("an empty second FROM")]
	[InlineData("an INSERT word that is none")]
	[InlineData("DEFAULT VALUES with values in a MERGE")]
	[InlineData("INSERT BULK with no column")]
	[InlineData("a collation on an INSERT BULK column with no type")]
	[InlineData("UNIQUE on BULK INSERT's ORDER")]
	[InlineData("a bulk option with options")]
	[InlineData("UPDATETEXT's source without its pointer")]
	[InlineData("UPDATETEXT's source with data")]
	[InlineData("T-SQL's data change table on a statement with no OUTPUT")]
	[InlineData("T-SQL's data change table with no name")]
	[InlineData("an assignment of nothing that is not a call")]
	[InlineData("a variable with two targets")]
	[InlineData("a compound operator on bracketed targets")]
	[InlineData("a variable through a column in MERGE")]
	[InlineData("a method call with a compound operator")]
	[InlineData("JSON_VALUE with no path")]
	[InlineData("JSON_EXISTS with no path")]
	[InlineData("JSON_TABLE with no path")]
	[InlineData("JSON_QUERY with no path beside the standard's members")]
	[InlineData("JSON_QUERY with no path and a conditional wrapper")]
	[InlineData("JSON_QUERY with no path and no wrapper")]
	[InlineData("JSON_EXISTS with a path that is a variable")]
	[InlineData("JSON_VALUE with a variable path beside ON ERROR")]
	[InlineData("JSON_VALUE with a path named beside a variable path")]
	[InlineData("a written name on xml qualified by dbo")]
	[InlineData("a 0x literal that is not hex digits")]
	[InlineData("a table variable with hints in a FROM")]
	[InlineData("a table variable with a sample in a FROM")]
	[InlineData("a variable given a comparison")]
	[InlineData("a variable given a comparison through a column")]
	[InlineData("an INSERT into a call that reads as its columns")]
	[InlineData("a function after OUTPUT INTO")]
	[InlineData("a mutation path beside a compound operator")]
	[InlineData("an index beside a variable")]
	[InlineData("FOR PATH on a data change target")]
	[InlineData("FOR SYSTEM_TIME on a data change target")]
	[InlineData("T-SQL's data change table whose OUTPUT has INTO")]
	[InlineData("T-SQL's data change table with OPTION")]
	[InlineData("T-SQL's data change table with WITH")]
	[InlineData("T-SQL's data change table outside an INSERT")]
	[InlineData("T-SQL's data change table beside another table")]
	[InlineData("a bare * in OUTPUT")]
	[InlineData("a variable assigned in OUTPUT")]
	[InlineData("DEFAULT given to a variable")]
	[InlineData("DEFAULT after a compound operator")]
	[InlineData("DEFAULT after a compound operator through a column")]
	[InlineData("a BULK INSERT file that is a number")]
	[InlineData("a BULK INSERT file that is a variable")]
	[InlineData("a READTEXT pointer that is a column")]
	[InlineData("a READTEXT size that is NULL")]
	[InlineData("a READTEXT offset that is negative")]
	[InlineData("a WRITETEXT pointer that is the server's variable")]
	[InlineData("a WRITETEXT timestamp that is a variable")]
	[InlineData("WRITETEXT data that is a number")]
	[InlineData("an UPDATETEXT place that is a string")]
	[InlineData("an UPDATETEXT source pointer that is NULL")]
	[InlineData("KEEPNULLS on INSERT BULK")]
	[InlineData("a bulk option written twice")]
	[InlineData("a bulk option BULK INSERT does not read")]
	[InlineData("a bulk flag with a value")]
	[InlineData("a bulk count with an exponent")]
	[InlineData("a bulk whole count with a point")]
	[InlineData("a bulk string that is a number")]
	[InlineData("a data file type outside the list")]
	[InlineData("ORDER's rows under another name")]
	[InlineData("TRUNCATE with IDENTITY and partitions")]
	[InlineData("ONLY on an INSERT's target")]
	[InlineData("a T-SQL column with the standard's members")]
	[InlineData("a computed column with a type")]
	[InlineData("a computed column after another option")]
	[InlineData("a name on a column option other than DEFAULT or NULL")]
	[InlineData("an identity's increment without its seed")]
	[InlineData("a mask that is not a string")]
	[InlineData("an encryption with no option")]
	[InlineData("a table's default on a column")]
	[InlineData("a connection on a column")]
	[InlineData("a connection with no pair")]
	[InlineData("a key with both keys and columns")]
	[InlineData("a key with empty keys")]
	[InlineData("unbracketed options with none")]
	[InlineData("a key placed other than ON")]
	[InlineData("FOREIGN KEY words with columns")]
	[InlineData("a T-SQL table with the standard's scope")]
	[InlineData("a table made of a query with a kind")]
	[InlineData("a table made of a query with neither columns nor options")]
	[InlineData("a table of no element and no kind")]
	[InlineData("TEXTIMAGE_ON with columns")]
	[InlineData("a placement with empty columns")]
	[InlineData("a placement in a national string")]
	[InlineData("an option with a bulk order")]
	[InlineData("an option of several words in a table's options")]
	[InlineData("an option with its = left out in a table's options")]
	[InlineData("an option of several words in an XML index")]
	[InlineData("an option with its = left out in a statistics list")]
	[InlineData("a SAMPLE of several words in a statistics list")]
	[InlineData("an option of several words in a bulk insert")]
	[InlineData("ADD of one element")]
	[InlineData("DROP of one item")]
	[InlineData("a dropped column without its word after a constraint")]
	[InlineData("a dropped constraint without its word after a column")]
	[InlineData("a dropped column with options")]
	[InlineData("a dropped column's IF EXISTS without its word")]
	[InlineData("a lone dropped column without its word or a behavior")]
	[InlineData("a dropped constraint's IF EXISTS without its word")]
	[InlineData("an item of a DROP that is not dropped")]
	[InlineData("ALL with names in CHECK CONSTRAINT")]
	[InlineData("neither ALL nor names in ENABLE TRIGGER")]
	[InlineData("ALL with a partition in REBUILD")]
	[InlineData("options on DISABLE CHANGE_TRACKING")]
	[InlineData("SET with no option")]
	[InlineData("LOCK_ESCALATION set to a word it does not read")]
	[InlineData("LOCK_ESCALATION in a table's WITH")]
	[InlineData("DATA_COMPRESSION in SET")]
	[InlineData("DATA_COMPRESSION set to a name with a part left out")]
	[InlineData("DATA_COMPRESSION set to a word it does not read")]
	[InlineData("DISTRIBUTION = HASH over a name with a part left out")]
	[InlineData("DISTRIBUTION = HASH over a number")]
	[InlineData("WITH CHECK before a SWITCH")]
	[InlineData("a T-SQL action beside another")]
	[InlineData("a collation directly after a default")]
	[InlineData("a collation after a computed column's value")]
	[InlineData("NOT FOR REPLICATION not after an identity")]
	[InlineData("NOT FOR REPLICATION alone")]
	[InlineData("NOT FOR REPLICATION on a column with no type")]
	[InlineData("a T-SQL column whose type has a collation")]
	[InlineData("a name on a computed column")]
	[InlineData("SPARSE after an identity")]
	[InlineData("HIDDEN alone")]
	[InlineData("HIDDEN before GENERATED ALWAYS")]
	[InlineData("two collations")]
	[InlineData("PERSISTED on a typed column")]
	[InlineData("an encryption after FILESTREAM")]
	[InlineData("a plain ALL among CHECK CONSTRAINT's names")]
	[InlineData("a relational index with no column")]
	[InlineData("an ORDER on a relational index")]
	[InlineData("UNIQUE on a columnstore index")]
	[InlineData("INCLUDE on a columnstore index")]
	[InlineData("FILESTREAM_ON on a columnstore index")]
	[InlineData("a columnstore index told FILLFACTOR")]
	[InlineData("a columnstore index told PAD_INDEX")]
	[InlineData("a columnstore index told ONLINE with options of its own")]
	[InlineData("a columnstore index told MAXDOP set to a name")]
	[InlineData("a columnstore index told DATA_COMPRESSION PAGE")]
	[InlineData("a hash index made by CREATE INDEX")]
	[InlineData("FILESTREAM_ON before ON")]
	[InlineData("TEXTIMAGE_ON on an index")]
	[InlineData("a primary XML index built over another")]
	[InlineData("USING XML INDEX without FOR")]
	[InlineData("FOR without USING XML INDEX")]
	[InlineData("a spatial index on a partition scheme")]
	[InlineData("a spatial option with options of its own")]
	[InlineData("ALTER INDEX of ALL and a name")]
	[InlineData("ALTER INDEX of neither ALL nor a name")]
	[InlineData("ALTER INDEX of a plain ALL name")]
	[InlineData("a rebuild of all partitions and one")]
	[InlineData("a rebuilt partition that is a plain ALL")]
	[InlineData("an index SET with no option")]
	[InlineData("ALTER TABLE's ALTER INDEX other than a rebuild with options")]
	[InlineData("a full-text index's unbracketed options with none")]
	[InlineData("a full-text option with partitions")]
	[InlineData("options on a full-text action")]
	[InlineData("a change tracking other than MANUAL, AUTO or OFF")]
	[InlineData("full-text columns added with none")]
	[InlineData("a full-text column altered with a language")]
	[InlineData("full-text columns dropped with none")]
	[InlineData("a population started with no kind")]
	[InlineData("a population stopped with a kind")]
	[InlineData("a stoplist both OFF and SYSTEM")]
	[InlineData("a stoplist of none")]
	[InlineData("a stoplist named a plain SYSTEM")]
	[InlineData("a search property list named and OFF")]
	[InlineData("a search property list of none")]
	[InlineData("a search property list named a plain OFF")]
	[InlineData("statistics on no column")]
	[InlineData("a SAMPLE that is not measured")]
	[InlineData("a SAMPLE in a unit other than PERCENT or ROWS")]
	[InlineData("a measured statistics option other than SAMPLE")]
	[InlineData("a statistics option with options of its own")]
	[InlineData("an unbracketed statistics name that is two")]
	[InlineData("an unbracketed statistics name that is none")]
	[InlineData("a table type with no element")]
	[InlineData("a spatial option set to a negated number")]
	[InlineData("a spatial option set to the name NULL")]
	[InlineData("a table type key with IGNORE_DUP_KEY set to a number")]
	[InlineData("a table type key with BUCKET_COUNT set to a name")]
	[InlineData("a type named with no part")]
	[InlineData("partitions on an option other than a compression")]
	[InlineData("partitions on an option with no value")]
	[InlineData("partitions on a BULK INSERT option")]
	[InlineData("partitions on an INSERT BULK option")]
	[InlineData("partitions on an OPENROWSET BULK option")]
	[InlineData("partitions on SAMPLE")]
	[InlineData("partitions on a statistics option other than RESAMPLE")]
	[InlineData("RESAMPLE in CREATE STATISTICS")]
	[InlineData("ROWCOUNT in CREATE STATISTICS")]
	[InlineData("a statistics option outside the list")]
	[InlineData("a statistics option set to a name")]
	[InlineData("a statistics switch set to a number")]
	[InlineData("STATS_STREAM set to a number")]
	[InlineData("a SAMPLE of a name")]
	[InlineData("a SAMPLE of a signed number")]
	[InlineData("PERSIST_SAMPLE_PERCENT without a scan")]
	[InlineData("a table type with an option other than MEMORY_OPTIMIZED")]
	[InlineData("a table type with two options")]
	[InlineData("a table type option with partitions")]
	[InlineData("a table type with a SPARSE column")]
	[InlineData("a table type with a named constraint")]
	[InlineData("a table type with a foreign key")]
	[InlineData("a table type with a computed column alone")]
	[InlineData("a table type with a key told FILLFACTOR")]
	[InlineData("a table type named with an empty part")]
	[InlineData("an alias type named with an empty part")]
	[InlineData("a full-text option outside the list")]
	[InlineData("a full-text option with no value")]
	[InlineData("a full-text option written twice")]
	[InlineData("CHANGE_TRACKING set to ON")]
	[InlineData("a STOPLIST of two parts")]
	[InlineData("a STOPLIST set to a number")]
	[InlineData("a spatial option set to an expression")]
	[InlineData("a spatial option set to a variable")]
	[InlineData("a spatial option set to a name of two parts")]
	[InlineData("a spatial option with no value")]
	[InlineData("a spatial FILLFACTOR of zero")]
	[InlineData("a spatial FILLFACTOR above 100")]
	[InlineData("a spatial MAXDOP with a fraction")]
	[InlineData("a spatial MAXDOP above 32767")]
	[InlineData("a spatial MAXDOP set to a name")]
	[InlineData("a spatial ONLINE set to ON")]
	[InlineData("a spatial DATA_COMPRESSION set to a word it does not read")]
	[InlineData("a spatial XML_COMPRESSION")]
	[InlineData("a spatial STATISTICS_INCREMENTAL")]
	[InlineData("a spatial option set to ON that is no switch")]
	[InlineData("a cache set to a name")]
	[InlineData("a cache set to a signed number")]
	[InlineData("a cache set to a number with an exponent")]
	[InlineData("CACHE beside NO CACHE")]
	[InlineData("a cache on a new identity column")]
	[InlineData("NO CACHE on a new identity column")]
	[InlineData("a cache size on a new identity column")]
	[InlineData("an XML index built ONLINE")]
	[InlineData("an XML index ignoring a duplicate key")]
	[InlineData("an XML index option the statement does not read")]
	[InlineData("an XML index PAD_INDEX set to a name")]
	[InlineData("an XML index FILLFACTOR set to a name")]
	[InlineData("an XML index MAXDOP set to a signed number")]
	[InlineData("an XML index option with no value")]
	[InlineData("an XML index option with options of its own")]
	[InlineData("an XML index DATA_COMPRESSION")]
	[InlineData("MINVALUE twice")]
	[InlineData("an identity option of one group twice")]
	[InlineData("an index key that is a number")]
	[InlineData("an index key with a null ordering")]
	[InlineData("an index key of two parts")]
	[InlineData("an inline index key that is a number")]
	[InlineData("a view's Verb Create")]
	[InlineData("a view's Verb beside RECURSIVE")]
	[InlineData("a view's attributes beside a LOCAL check option")]
	[InlineData("a cache on an identity column")]
	[InlineData("an option with partitions and options")]
	[InlineData("an option with an empty list of partitions")]
	[InlineData("a constraint dropped without its word by a name of two parts")]
	[InlineData("NOT FOR REPLICATION dropped online")]
	[InlineData("a plain ALL among ENABLE TRIGGER's names")]
	[InlineData("a REBUILD partition that is a plain ALL")]
	[InlineData("a behavior on a constraint dropped without its word")]
	[InlineData("a behavior on a column in a DROP list")]
	[InlineData("a behavior on a constraint in a DROP list")]
	[InlineData("an unbracketed option other than FILLFACTOR or SORTED_DATA")]
	[InlineData("an unbracketed FILLFACTOR with no value")]
	[InlineData("an unbracketed option twice")]
	[InlineData("ON DEFAULT with columns")]
	[InlineData("a mask function on other than ADD MASKED")]
	[InlineData("ADD MASKED without its function")]
	[InlineData("a collation beside SET DATA TYPE")]
	[InlineData("a union join with a condition")]
	[InlineData("a natural union join")]
	[InlineData("an outer union join")]
	[InlineData("a partitioned union join")]
	[InlineData("a union join partitioned on its right")]
	[InlineData("a union join with a hint")]
	public void A_value_with_no_text_is_refused(string which)
	{
		var type = new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int };

		ISqlNode node = which switch
		{
			"Modifier on xml without a schema"      => new DataType.Xml(XmlTypeModifier.Content),
			"BracedEscape without an escape"        => new Expression.Like(A, false, LikeKind.Like, B) { BracedEscape = true },
			"BracedEscape on SIMILAR TO"            => new Expression.Like(A, false, LikeKind.Similar, B, A) { BracedEscape = true },
			"a spelling a date part has no word for" => new Expression.DatePart(DatePartKind.Millisecond, DatePartSpelling.SecondAbbreviation),
			"a variable that is not one"            => new Expression.Variable(new Identifier("x")),
			"TRY_CAST with a format"                => new Expression.Cast(A, type, "'YYYY'") { Try = true },
			"an ODBC call without brackets that holds more than its name" =>
				new Expression.OdbcEscape(new Identifier("fn"), new Expression.Invocation(T, []) { Quantifier = SetQuantifier.Distinct }, false),
			"a 0x literal in quotes"                => new LiteralValue.Binary("'0A'"),
			"a written name that is not the key word" => new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int, WrittenName = new QualifiedName([new Identifier("[integer]", IdentifierStyle.Bracketed)]) },
			"a written name qualified by other than sys" => new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int, WrittenName = new QualifiedName([new Identifier("dbo"), new Identifier("int")]) },
			"a written name on a type of several words" => new DataType.Numeric(NumericTypeKind.DoublePrecision) { WrittenName = new QualifiedName([new Identifier("[double precision]", IdentifierStyle.Bracketed)]) },
			"a written name on a named type"        => new DataType.Named(T, []) { WrittenName = T },
			"an alias on an INSERT's target"        => new Statement.Insert { Target = new TableSource.Named(T) { Alias = new Alias(new Identifier("x")) } },
			"a sample on a DELETE's target"         => new Statement.Delete { Target = new TableSource.Named(T) { Sample = new SampleClause(SampleMethod.System, A) } },
			"a subquery as an UPDATE's target"      => new Statement.Update { Target = new TableSource.Subquery(Selected), Assignments = [Assigned()] },
			"an alias on a table variable target"   => new Statement.Delete { Target = new TableSource.Variable(new Identifier("@t")) { Alias = new Alias(new Identifier("x")) } },
			"an OUTPUT with no item"                => new Statement.Delete { Target = new TableSource.Named(T), Returning = new ReturningClause.Output([], null, null, null) },
			"an OUTPUT's columns without INTO"      => new Statement.Delete { Target = new TableSource.Named(T), Returning = new ReturningClause.Output([new SelectColumn.ExpressionItem(A)], null, [new Identifier("a")], null) },
			"a second OUTPUT without INTO"          => new Statement.Delete
			{
				Target = new TableSource.Named(T),
				Returning = new ReturningClause.Output([new SelectColumn.ExpressionItem(A)], null, null, new ReturningClause.Output([new SelectColumn.ExpressionItem(A)], null, null, null)),
			},
			"an empty second FROM"                  => new Statement.Delete { Target = new TableSource.Named(T), From = new FromClause([]) },
			"INSERT BULK with no column"            => new Statement.InsertBulk(T, [], []),
			"a collation on an INSERT BULK column with no type" =>
				new Statement.InsertBulk(T, [new ColumnDefinition(new Identifier("a"), null, null, [], new CollationName(T))], []),
			"UNIQUE on BULK INSERT's ORDER"         => new Statement.BulkInsert(T, A, [new Option(new Identifier("ORDER"), null, []) { Order = new RowOrder([new SortItem(A)], true) }]),
			"a bulk option with options"            => new Statement.BulkInsert(T, A, [new Option(new Identifier("TABLOCK"), null, [new Option(new Identifier("X"), null, [])])]),
			"UPDATETEXT's source without its pointer" => new Statement.UpdateText(T, P, P, P, null, U, null, false, false, null),
			"UPDATETEXT's source with data"         => new Statement.UpdateText(T, P, P, P, P, U, P, false, false, null),
			"T-SQL's data change table on a statement with no OUTPUT" =>
				Joined(new TableSource.DataChange(null, new Statement.Delete { Target = new TableSource.Named(T) }, new Alias(new Identifier("c")))),
			"T-SQL's data change table with no name" =>
				Joined(new TableSource.DataChange(null, new Statement.Delete { Target = new TableSource.Named(T), Returning = new ReturningClause.Output([new SelectColumn.ExpressionItem(A)], null, null, null) })),
			"an assignment of nothing that is not a call" => new Statement.Update { Target = new TableSource.Named(T), Assignments = [new Assignment([], B)] },
			"a variable with two targets"           => new Statement.Update
			{
				Target      = new TableSource.Named(T),
				Assignments = [Assigned() with { Targets = [Assigned().Targets[0], Assigned().Targets[0]], Variable = new Expression.Variable(new Identifier("@v")) }],
			},
			"a compound operator on bracketed targets" => new Statement.Update
			{
				Target      = new TableSource.Named(T),
				Assignments = [Assigned() with { Parenthesized = true, Operator = AssignmentOperator.Add }],
			},
			"a variable through a column in MERGE"  => Merged() with
			{
				Clauses = [new MergeClause.Matched(new MergeMatchedAction.Update([Assigned() with { Variable = new Expression.Variable(new Identifier("@v")) }]))],
			},
			"a method call with a compound operator" => new Statement.Update
			{
				Target      = new TableSource.Named(T),
				Assignments = [new Assignment([], new Expression.Member(A, MemberAccessKind.Dot, new Identifier("WRITE"), [new Argument(B)])) { Operator = AssignmentOperator.Add }],
			},
			"DEFAULT VALUES with values in a MERGE" => Merged() with { Clauses = [new MergeClause.NotMatched(new MergeInsertAction([], null, [A]) { DefaultValues = true })] },
			"an INSERT word that is none"           => new Statement.Insert { Target = new TableSource.Named(T), Into = (IntoKeyword)9 },
			"JSON_VALUE with no path"               => new Expression.JsonValue(new JsonApiCommon(A, null, null, []), null, null, null),
			"JSON_EXISTS with no path"              => new Expression.JsonExists(new JsonApiCommon(A, null, null, []), null),
			"JSON_TABLE with no path"               => Joined(new TableSource.JsonTable(new JsonTableDefinition(new JsonApiCommon(A, null, null, []), [new JsonTableColumn.Ordinality(new Identifier("n"))], null, null))),
			"JSON_QUERY with no path and a conditional wrapper" =>
				new Expression.JsonQuery(new JsonApiCommon(A, null, null, []), null, JsonWrapperBehavior.WithConditionalArray, null, null, null),
			"JSON_QUERY with no path and no wrapper" =>
				new Expression.JsonQuery(new JsonApiCommon(A, null, null, []), null, JsonWrapperBehavior.WithoutArray, null, null, null) { WrapperSpelling = JsonWrapperBehaviorSpelling.ArrayOmitted },
			"JSON_EXISTS with a path that is a variable" =>
				new Expression.JsonExists(new JsonApiCommon(A, new Expression.Variable(new Identifier("@p")), null, []), null),
			"JSON_VALUE with a variable path beside ON ERROR" =>
				new Expression.JsonValue(new JsonApiCommon(A, new Expression.Variable(new Identifier("@p")), null, []), null, null, new JsonValueBehavior.Null()),
			"JSON_VALUE with a path named beside a variable path" =>
				new Expression.JsonValue(new JsonApiCommon(A, new Expression.Variable(new Identifier("@p")), new Identifier("n"), []), null, null, null),
			"JSON_QUERY with no path beside the standard's members" =>
				new Expression.JsonQuery(new JsonApiCommon(A, null, null, []), null, null, null, null, JsonQueryBehavior.Null),
			"a written name on xml qualified by dbo" => new DataType.Xml() { WrittenName = new QualifiedName([new Identifier("dbo"), new Identifier("xml")]) },
			"a 0x literal that is not hex digits"   => new LiteralValue.Binary("0x0A"),
			"GraphPath with a WITHIN GROUP order"   => new Expression.Invocation(T, [new Argument(A)]) { GraphPath = true, WithinGroup = new WithinGroupClause(new OrderByClause([new SortItem(A)])) },
			"a table variable with hints in a FROM" => Joined(new TableSource.Variable(new Identifier("@t")) { Hints = [new TableHint.Named(new Identifier("NOLOCK"), [])] }),
			"a table variable with a sample in a FROM" => Joined(new TableSource.Variable(new Identifier("@t")) { Sample = new SampleClause(SampleMethod.System, A) }),
			"a variable given a comparison"         => Updated(new Assignment([], new Expression.Comparison(A, ComparisonOperator.Equal, Two)) { Variable = V }),
			"a variable given a comparison through a column" => Updated(Assigned() with { Value = new Expression.Comparison(A, ComparisonOperator.Equal, Two), Variable = V }),
			"an INSERT into a call that reads as its columns" => new Statement.Insert
			{
				Target      = new TableSource.Function(new Expression.Invocation(T, [new Argument(A)])),
				SourceValue = new InsertSource.Values([new RowValue([Two])]),
			},
			"a function after OUTPUT INTO"          => new Statement.Delete
			{
				Target = new TableSource.Named(T),
				Returning = new ReturningClause.Output([new SelectColumn.ExpressionItem(A)], new TableSource.Function(new Expression.Invocation(U, [new Argument(A)])), null, null),
			},
			"a mutation path beside a compound operator" => Updated(new Assignment([new AssignmentTarget(T, MutationPath: [new Identifier("b")])], Two) { Operator = AssignmentOperator.Add }),
			"an index beside a variable"            => Updated(new Assignment([new AssignmentTarget(T, Index: Two)], Two) { Variable = V }),
			"FOR PATH on a data change target"      => new Statement.Delete { Target = new TableSource.Named(T) { ForPath = true } },
			"FOR SYSTEM_TIME on a data change target" => new Statement.Delete { Target = new TableSource.Named(T) { SystemTime = new SystemTimeSpecification.All() } },
			"T-SQL's data change table whose OUTPUT has INTO" => ReturnedInto(Returning() with { Returning = (ReturningClause.Output)Returning().Returning! with { Into = new TableSource.Named(U) } }),
			"T-SQL's data change table with OPTION" => ReturnedInto(Returning() with { Hints = [new QueryHint.OptimizeForUnknown()] }),
			"T-SQL's data change table with WITH"   => ReturnedInto(Returning() with { With = new WithClause(false, [new CommonTableExpression(new Identifier("q"), [], Selected)]) }),
			"T-SQL's data change table outside an INSERT" => Joined(new TableSource.DataChange(null, Returning(), new Alias(new Identifier("c")))),
			"T-SQL's data change table beside another table" => ReturnedInto(Returning(), new TableSource.Named(U)),
			"a bare * in OUTPUT"                    => new Statement.Delete { Target = new TableSource.Named(T), Returning = new ReturningClause.Output([new SelectColumn.All()], null, null, null) },
			"a variable assigned in OUTPUT"         => new Statement.Delete
			{
				Target = new TableSource.Named(T),
				Returning = new ReturningClause.Output([new SelectColumn.VariableAssignment(new Identifier("@v"), AssignmentOperator.Assign, A)], null, null, null),
			},
			"DEFAULT given to a variable"           => Updated(new Assignment([], new Expression.Default()) { Variable = V }),
			"DEFAULT after a compound operator through a column" => Updated(Assigned() with { Value = new Expression.Default(), Operator = AssignmentOperator.Add, Variable = V }),
			"DEFAULT after a compound operator"     => Updated(Assigned() with { Value = new Expression.Default(), Operator = AssignmentOperator.Add }),
			"a BULK INSERT file that is a number"   => new Statement.BulkInsert(T, Two, []),
			"a BULK INSERT file that is a variable" => new Statement.BulkInsert(T, P, []),
			"a READTEXT pointer that is a column"   => new Statement.ReadText(T, A, P, P, false),
			"a READTEXT size that is NULL"          => new Statement.ReadText(T, P, P, Null, false),
			"a READTEXT offset that is negative"    => new Statement.ReadText(T, P, Number("-1"), P, false),
			"a WRITETEXT pointer that is the server's variable" => new Statement.WriteText(T, new Expression.Variable(new Identifier("@@p")), null, false, false, null),
			"a WRITETEXT timestamp that is a variable" => new Statement.WriteText(T, P, null, false, false, P),
			"WRITETEXT data that is a number"       => new Statement.WriteText(T, P, Two, false, false, null),
			"an UPDATETEXT place that is a string"  => new Statement.UpdateText(T, P, Str, P, null, null, null, false, false, null),
			"an UPDATETEXT source pointer that is NULL" => new Statement.UpdateText(T, P, P, P, null, U, Null, false, false, null),
			"KEEPNULLS on INSERT BULK"              => new Statement.InsertBulk(T, [new ColumnDefinition(new Identifier("a"), null, null, [], null)], [Flag("KEEPNULLS")]),
			"a bulk option written twice"           => new Statement.BulkInsert(T, Str, [Flag("TABLOCK"), Flag("tablock")]),
			"a bulk option BULK INSERT does not read" => new Statement.BulkInsert(T, Str, [Flag("INCLUDE_HIDDEN")]),
			"a bulk flag with a value"              => new Statement.BulkInsert(T, Str, [new Option(new Identifier("TABLOCK"), Two, [])]),
			"a bulk count with an exponent"         => new Statement.BulkInsert(T, Str, [new Option(new Identifier("BATCHSIZE"), Number("1e3", NumericLiteralKind.Approximate), [])]),
			"a bulk whole count with a point"       => new Statement.BulkInsert(T, Str, [new Option(new Identifier("MAXERRORS"), Number("10.0", NumericLiteralKind.Decimal), [])]),
			"a bulk string that is a number"        => new Statement.BulkInsert(T, Str, [new Option(new Identifier("FIELDTERMINATOR"), Two, [])]),
			"a data file type outside the list"     => new Statement.BulkInsert(T, Str, [new Option(new Identifier("DATAFILETYPE"), Str, [])]),
			"ORDER's rows under another name"       => new Statement.BulkInsert(T, Str, [new Option(new Identifier("TABLOCK"), null, []) { Order = new RowOrder([new SortItem(A)], false) }]),
			"a T-SQL column with the standard's members" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([new TableElement.Column(new ColumnDefinition(new Identifier("c"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null, [new Constraint.NotNull()], null) { Options = [new ColumnOption.Sparse()] })]) },
			"a computed column with a type" => Tabled(null, IntColumn(new ColumnOption.Computed(A))),
			"a computed column after another option" => Tabled(null, new TableElement.Column(new ColumnDefinition(new Identifier("c"), null, null, [], null) { Options = [new ColumnOption.Sparse(), new ColumnOption.Computed(A)] })),
			"a name on a column option other than DEFAULT or NULL" => Tabled(null, IntColumn(new ColumnOption.Sparse { Name = new Identifier("n") })),
			"an identity's increment without its seed" => Tabled(null, IntColumn(new ColumnOption.Identity(null, A))),
			"a mask that is not a string" => Tabled(null, IntColumn(new ColumnOption.Masked(A))),
			"an encryption with no option" => Tabled(null, IntColumn(new ColumnOption.Encrypted([]))),
			"a table's default on a column" => Tabled(null, IntColumn(new ColumnOption.Constraint(new Constraint.Default(A, new Identifier("c"))))),
			"a connection on a column" => Tabled(null, IntColumn(new ColumnOption.Constraint(new Constraint.Connection([new EdgeConnection(T, U)], false)))),
			"a connection with no pair" => Tabled(TableKind.Edge, new TableElement.TableConstraint(new Constraint.Connection([], false))),
			"a key with both keys and columns" => Tabled(null, new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, [new Identifier("a")]) { Keys = [new SortItem(A)] })),
			"a key with empty keys" => Tabled(null, new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [], Clustering = IndexClustering.Clustered })),
			"unbracketed options with none" => Tabled(null, new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(A)], OptionsUnbracketed = true })),
			"a key placed other than ON" => Tabled(null, new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(A)], On = new Placement(PlacementKind.TextImageOn, new Identifier("fg"), null) })),
			"FOREIGN KEY words with columns" => Tabled(null, new TableElement.TableConstraint(new Constraint.ForeignKey([new Identifier("a")], null, Referenced()) { ForeignKeyWords = true })),
			"a T-SQL table with the standard's scope" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Kind = TableKind.Node, Scope = TableScope.LocalTemporary },
			"a table made of a query with a kind" => new Statement.CreateTable { Name = T, Contents = new TableContents.AsQuery([new Identifier("a")], Selected, null), Kind = TableKind.Node },
			"a table made of a query with neither columns nor options" => new Statement.CreateTable { Name = T, Contents = new TableContents.AsQuery([], Selected, null) },
			"a table of no element and no kind" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([]), Options = [new Option(new Identifier("MEMORY_OPTIMIZED"), A, [])] },
			"TEXTIMAGE_ON with columns" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Placements = [new Placement(PlacementKind.TextImageOn, new Identifier("fg"), [new Identifier("a")])] },
			"a placement with empty columns" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Placements = [new Placement(PlacementKind.On, new Identifier("ps"), [])] },
			"a placement in a national string" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Placements = [new Placement(PlacementKind.On, new Identifier("fg", IdentifierStyle.NationalString), null)] },
			"an option with a bulk order" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Options = [new Option(new Identifier("ORDER"), null, []) { Order = new RowOrder([new SortItem(A)], false) }] },
			// No place reads the further words of an option's name, or a value after the name with no =, yet: each refuses them where it stands.
			"an option of several words in a table's options" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Options = [new Option(new Identifier("MOVE"), null, []) { Words = [new Identifier("TO")] }] },
			"an option with its = left out in a table's options" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Options = [new Option(new Identifier("MEMORY_OPTIMIZED"), A, []) { EqualsOmitted = true }] },
			"an option of several words in an XML index" => XmlWith(new Option(new Identifier("PAD_INDEX"), A, []) { Words = [new Identifier("TO")] }),
			"an option with its = left out in a statistics list" => StatsWith(new Option(new Identifier("MAXDOP"), Two, []) { EqualsOmitted = true }),
			"a SAMPLE of several words in a statistics list" => StatsWith(new Option(new Identifier("SAMPLE"), Two, []) { Words = [new Identifier("ROWS")] }),
			"an option of several words in a bulk insert" => new Statement.BulkInsert(T, Str, [new Option(new Identifier("TABLOCK"), null, []) { Words = [new Identifier("TO")] }]),
			"ADD of one element" => Altered(new AlterTableAction.Add([IntColumn()])),
			"DROP of one item" => Altered(new AlterTableAction.Drop([new AlterTableAction.DropColumn(new Identifier("c"), null, true)])),
			"a dropped column without its word after a constraint" => Altered(new AlterTableAction.Drop([new AlterTableAction.DropConstraint(T, null), new AlterTableAction.DropColumn(new Identifier("c"), null, false)])),
			"a dropped constraint without its word after a column" => Altered(new AlterTableAction.Drop([new AlterTableAction.DropColumn(new Identifier("c"), null, true), new AlterTableAction.DropConstraint(T, null) { ConstraintKeywordOmitted = true }])),
			"a dropped column with options" => Altered(new AlterTableAction.DropColumn(new Identifier("c"), null, true) { Options = [new Option(new Identifier("ONLINE"), A, [])] }),
			"a dropped column's IF EXISTS without its word" => Altered(new AlterTableAction.Drop([new AlterTableAction.DropColumn(new Identifier("b"), null, true), new AlterTableAction.DropColumn(new Identifier("c"), null, false) { IfExists = true }])),
			"a lone dropped column without its word or a behavior" => Altered(new AlterTableAction.DropColumn(new Identifier("c"), null, false)),
			"a dropped constraint's IF EXISTS without its word" => Altered(new AlterTableAction.DropConstraint(T, null) { ConstraintKeywordOmitted = true, IfExists = true }),
			"an item of a DROP that is not dropped" => Altered(new AlterTableAction.Drop([new AlterTableAction.DropColumn(new Identifier("c"), null, true), new AlterTableAction.AddSystemVersioning()])),
			"ALL with names in CHECK CONSTRAINT" => Altered(new AlterTableAction.CheckConstraints(ConstraintCheck.Check, true, [new Identifier("c")])),
			"neither ALL nor names in ENABLE TRIGGER" => Altered(new AlterTableAction.Triggers(true, false, [])),
			"ALL with a partition in REBUILD" => Altered(new AlterTableAction.Rebuild(A, true, [])),
			"options on DISABLE CHANGE_TRACKING" => Altered(new AlterTableAction.ChangeTracking(false, [new Option(new Identifier("TRACK_COLUMNS_UPDATED"), A, [])])),
			"SET with no option" => Altered(new AlterTableAction.SetOptions([])),
			"LOCK_ESCALATION set to a word it does not read" => Altered(new AlterTableAction.SetOptions([Set("LOCK_ESCALATION", "FOO")])),
			"LOCK_ESCALATION in a table's WITH" => Created(Set("LOCK_ESCALATION", "AUTO")),
			"DATA_COMPRESSION in SET" => Altered(new AlterTableAction.SetOptions([Set("DATA_COMPRESSION", "PAGE")])),
			"DATA_COMPRESSION set to a name with a part left out" => Created(new Option(new Identifier("DATA_COMPRESSION"), new Expression.Reference(new QualifiedName([new Identifier(""), new Identifier("ROW")])), [])),
			"DATA_COMPRESSION set to a word it does not read" => Created(Set("DATA_COMPRESSION", "FOO")),
			"DISTRIBUTION = HASH over a name with a part left out" => Created(new Option(new Identifier("DISTRIBUTION"), Hashed(new Expression.Reference(new QualifiedName([new Identifier(""), new Identifier("c")]))), [])),
			"DISTRIBUTION = HASH over a number" => Created(new Option(new Identifier("DISTRIBUTION"), Hashed(Two), [])),
			"WITH CHECK before a SWITCH" => new Statement.AlterTable { Name = T, Actions = [new AlterTableAction.Switch(null, U, null, [])], Check = ConstraintCheck.Check },
			"a T-SQL action beside another" => new Statement.AlterTable { Name = T, Actions = [new AlterTableAction.SetOptions([new Option(new Identifier("LOCK_ESCALATION"), A, [])]), new AlterTableAction.AddSystemVersioning()] },
			"a mask function on other than ADD MASKED" => Altered(new AlterTableAction.AlterColumn(new Identifier("c"), new AlterColumnAction.Property(false, ColumnPropertyKind.Masked, Str, []), true)),
			"ADD MASKED without its function" => Altered(new AlterTableAction.AlterColumn(new Identifier("c"), new AlterColumnAction.Property(true, ColumnPropertyKind.Masked, null, []), true)),
			"a collation directly after a default" => Tabled(null, IntColumn(new ColumnOption.Default(A), new ColumnOption.Collation(new CollationName(T)))),
			"a collation after a computed column's value" => Tabled(null, IntColumn(), new TableElement.Column(new ColumnDefinition(new Identifier("d"), null, null, [], null) { Options = [new ColumnOption.Computed(A), new ColumnOption.Collation(new CollationName(T))] })),
			"NOT FOR REPLICATION not after an identity" => Tabled(null, IntColumn(new ColumnOption.Null(), new ColumnOption.NotForReplication())),
			"NOT FOR REPLICATION alone" => Tabled(null, IntColumn(new ColumnOption.NotForReplication())),
			"NOT FOR REPLICATION on a column with no type" => Tabled(null, new TableElement.Column(new ColumnDefinition(new Identifier("c"), null, null, [], null) { Options = [new ColumnOption.Identity(null, null), new ColumnOption.NotForReplication()] })),
			"a T-SQL column whose type has a collation" => Tabled(null, new TableElement.Column(new ColumnDefinition(new Identifier("c"), new DataType.Character(CharacterTypeKind.CharacterVarying, Collation: new CollationName(T)) { KindSpelling = CharacterTypeSpelling.Varchar }, null, [], null) { Options = [new ColumnOption.Null()] })),
			"a name on a computed column" => Tabled(null, IntColumn(), new TableElement.Column(new ColumnDefinition(new Identifier("d"), null, null, [], null) { Options = [new ColumnOption.Computed(A) { Name = new Identifier("n") }] })),
			"SPARSE after an identity" => Tabled(null, IntColumn(new ColumnOption.Identity(null, null), new ColumnOption.Sparse())),
			"HIDDEN alone" => Tabled(null, IntColumn(new ColumnOption.Hidden())),
			"HIDDEN before GENERATED ALWAYS" => Tabled(null, IntColumn(new ColumnOption.Hidden(), new ColumnOption.GeneratedAlways(GeneratedAlwaysKind.RowStart))),
			"two collations" => Tabled(null, IntColumn(new ColumnOption.Collation(new CollationName(T)), new ColumnOption.Collation(new CollationName(U)))),
			"PERSISTED on a typed column" => Tabled(null, IntColumn(new ColumnOption.Persisted())),
			"an encryption after FILESTREAM" => Tabled(null, IntColumn(new ColumnOption.Filestream(), new ColumnOption.Encrypted([new Option(new Identifier("ENCRYPTION_TYPE"), A, [])]))),
			"a plain ALL among CHECK CONSTRAINT's names" => Altered(new AlterTableAction.CheckConstraints(ConstraintCheck.Check, false, [new Identifier("ALL")])),
			"a plain ALL among ENABLE TRIGGER's names" => Altered(new AlterTableAction.Triggers(true, false, [new Identifier("b"), new Identifier("all")])),
			"a REBUILD partition that is a plain ALL" => Altered(new AlterTableAction.Rebuild(new Expression.Reference(new QualifiedName([new Identifier("ALL")])), false, [])),
			"a behavior on a constraint dropped without its word" => Altered(new AlterTableAction.DropConstraint(T, DropBehavior.Cascade) { ConstraintKeywordOmitted = true }),
			"a behavior on a column in a DROP list" => Altered(new AlterTableAction.Drop([new AlterTableAction.DropColumn(new Identifier("b"), DropBehavior.Cascade, true), new AlterTableAction.DropColumn(new Identifier("c"), null, false)])),
			"a behavior on a constraint in a DROP list" => Altered(new AlterTableAction.Drop([new AlterTableAction.DropColumn(new Identifier("b"), null, true), new AlterTableAction.DropConstraint(T, DropBehavior.Restrict)])),
			"an unbracketed option other than FILLFACTOR or SORTED_DATA" => Tabled(null, new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(A)], Options = [Flag("PAD_INDEX")], OptionsUnbracketed = true })),
			"an unbracketed FILLFACTOR with no value" => Tabled(null, new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(A)], Options = [Flag("FILLFACTOR")], OptionsUnbracketed = true })),
			"an unbracketed option twice" => Tabled(null, new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(A)], Options = [Flag("SORTED_DATA"), Flag("sorted_data")], OptionsUnbracketed = true })),
			"ON DEFAULT with columns" => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([IntColumn()]), Placements = [new Placement(PlacementKind.On, new Identifier("DEFAULT"), [new Identifier("a")])] },
			"a collation beside SET DATA TYPE" => Altered(new AlterTableAction.AlterColumn(new Identifier("c"), new AlterColumnAction.SetDataType(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }) { ColumnOptions = [new ColumnOption.Collation(new CollationName(T))] }, true)),
			"ONLY on an INSERT's target"            => new Statement.Insert { Target = new TableSource.Named(T) { Only = true } },
			"a relational index with no column" => new Statement.CreateIndex(T, new IndexDefinition(I)),
			"an ORDER on a relational index" => Created(new IndexDefinition(I) { Order = [C] }),
			"UNIQUE on a columnstore index" => Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Unique = true }),
			"INCLUDE on a columnstore index" => Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Include = [C] }),
			"FILESTREAM_ON on a columnstore index" => Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Placements = [new Placement(PlacementKind.FilestreamOn, new Identifier("fs"), null)] }),
			"a columnstore index told FILLFACTOR" => Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Options = [new Option(new Identifier("FILLFACTOR"), Two, [])] }),
			"a columnstore index told PAD_INDEX" => Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Options = [Set("PAD_INDEX", "ON")] }),
			"a columnstore index told ONLINE with options of its own" => Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Options = [Set("ONLINE", "ON") with { Options = [Flag("X")] }] }),
			"a columnstore index told MAXDOP set to a name" => Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Options = [Set("MAXDOP", "A")] }),
			"a columnstore index told DATA_COMPRESSION PAGE" => Created(new IndexDefinition(I) { Storage = IndexStorage.Columnstore, Options = [Set("DATA_COMPRESSION", "PAGE")] }),
			"a hash index made by CREATE INDEX" => Created(new IndexDefinition(I) { Storage = IndexStorage.Hash }),
			"FILESTREAM_ON before ON" => Created(new IndexDefinition(I) { Placements = [new Placement(PlacementKind.FilestreamOn, new Identifier("fs"), null), new Placement(PlacementKind.On, new Identifier("fg"), null)] }),
			"TEXTIMAGE_ON on an index" => Tabled(null, Indexed(new IndexDefinition(I) { Placements = [new Placement(PlacementKind.TextImageOn, new Identifier("fg"), null)] })),
			"a primary XML index built over another" => new Statement.CreateXmlIndex(T, I, C) { Primary = true, Using = new Identifier("p"), For = XmlIndexFor.Path },
			"USING XML INDEX without FOR" => new Statement.CreateXmlIndex(T, I, C) { Using = new Identifier("p") },
			"FOR without USING XML INDEX" => new Statement.CreateXmlIndex(T, I, C) { For = XmlIndexFor.Value },
			"a spatial index on a partition scheme" => new Statement.CreateSpatialIndex(T, I, C) { Placements = [new Placement(PlacementKind.On, new Identifier("ps"), [C])] },
			// SpatialSetting: a name and a SpatialItem, never a bracket of its own.
			"a spatial option with options of its own" => new Statement.CreateSpatialIndex(T, I, C) { Options = [new Option(new Identifier("BOUNDING_BOX"), null, [new Option(new Identifier("XMIN"), null, [new Option(new Identifier("A"), Two, [])])])] },
			"ALTER INDEX of ALL and a name" => new Statement.AlterIndex(T, new IndexAlteration.Disable()) { Name = I, All = true },
			"ALTER INDEX of neither ALL nor a name" => new Statement.AlterIndex(T, new IndexAlteration.Disable()),
			"ALTER INDEX of a plain ALL name" => new Statement.AlterIndex(T, new IndexAlteration.Disable()) { Name = new Identifier("all") },
			"a rebuild of all partitions and one" => new Statement.AlterIndex(T, new IndexAlteration.Rebuild(Two, true, [])) { Name = I },
			"a rebuilt partition that is a plain ALL" => new Statement.AlterIndex(T, new IndexAlteration.Rebuild(new Expression.Reference(new QualifiedName([new Identifier("ALL")])), false, [])) { Name = I },
			"an index SET with no option" => new Statement.AlterIndex(T, new IndexAlteration.SetOptions([])) { Name = I },
			"ALTER TABLE's ALTER INDEX other than a rebuild with options" => Altered(new AlterTableAction.AlterIndex(I, new IndexAlteration.Rebuild(null, false, []))),
			"a full-text index's unbracketed options with none" => new Statement.CreateFullTextIndex(T, [], I) { OptionsUnbracketed = true },
			"a full-text option with partitions" => new Statement.CreateFullTextIndex(T, [], I) { Options = [Set("CHANGE_TRACKING", "AUTO") with { Partitions = [new PartitionRange(Two, null)] }] },
			"options on a full-text action" => FullText(new FullTextAlteration.Enable { Options = [Flag("NO_POPULATION")] }),
			"a change tracking other than MANUAL, AUTO or OFF" => FullText(new FullTextAlteration.SetChangeTracking(new Identifier("ON"))),
			"full-text columns added with none" => FullText(new FullTextAlteration.AddColumns([])),
			"a full-text column altered with a language" => FullText(new FullTextAlteration.AlterColumn(new FullTextIndexColumn(C) { Language = Two }, true)),
			"full-text columns dropped with none" => FullText(new FullTextAlteration.DropColumns([])),
			"a population started with no kind" => FullText(new FullTextAlteration.Population(PopulationAction.Start, null)),
			"a population stopped with a kind" => FullText(new FullTextAlteration.Population(PopulationAction.Stop, PopulationKind.Full)),
			"a stoplist both OFF and SYSTEM" => FullText(new FullTextAlteration.SetStopList(null, true, true)),
			"a stoplist of none" => FullText(new FullTextAlteration.SetStopList(null, false, false)),
			"a stoplist named a plain SYSTEM" => FullText(new FullTextAlteration.SetStopList(new Identifier("system"), false, false)),
			"a search property list named and OFF" => FullText(new FullTextAlteration.SetSearchPropertyList(new Identifier("p"), true)),
			"a search property list of none" => FullText(new FullTextAlteration.SetSearchPropertyList(null, false)),
			"a search property list named a plain OFF" => FullText(new FullTextAlteration.SetSearchPropertyList(new Identifier("OFF"), false)),
			"statistics on no column" => new Statement.CreateStatistics(T, new Identifier("s"), []),
			"a SAMPLE that is not measured" => new Statement.CreateStatistics(T, new Identifier("s"), [C]) { Options = [new Option(new Identifier("SAMPLE"), Two, [])] },
			"a SAMPLE in a unit other than PERCENT or ROWS" => new Statement.CreateStatistics(T, new Identifier("s"), [C]) { Options = [new Option(new Identifier("SAMPLE"), new Expression.Measured(Two, new Identifier("MINUTES")), [])] },
			"a measured statistics option other than SAMPLE" => new Statement.UpdateStatistics(T) { Options = [new Option(new Identifier("MAXDOP"), new Expression.Measured(Two, new Identifier("PERCENT")), [])] },
			"a statistics option with options of its own" => new Statement.UpdateStatistics(T) { Options = [new Option(new Identifier("RESAMPLE"), null, [Flag("X")])] },
			"an unbracketed statistics name that is two" => new Statement.UpdateStatistics(T) { Names = [new Identifier("s"), new Identifier("r")], NameUnbracketed = true },
			"an unbracketed statistics name that is none" => new Statement.UpdateStatistics(T) { NameUnbracketed = true },
			"a table type with no element" => new Statement.CreateTableType(T, []),
			"a spatial option set to a negated number" => SpatialWith(new Option(new Identifier("CELLS_PER_OBJECT"), new Expression.Unary(UnaryOperator.Minus, Two), [])),
			"a spatial option set to the name NULL" => SpatialWith(new Option(new Identifier("CELLS_PER_OBJECT"), new Expression.Reference(new QualifiedName([new Identifier("NULL")])), [])),
			"a table type key with IGNORE_DUP_KEY set to a number" => new Statement.CreateTableType(T, [IntColumn(), new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(A)], Options = [new Option(new Identifier("IGNORE_DUP_KEY"), Two, [])] })]),
			"a table type key with BUCKET_COUNT set to a name" => new Statement.CreateTableType(T, [IntColumn(), new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(A)], Options = [new Option(new Identifier("BUCKET_COUNT"), A, [])] })]),
			"a type named with no part" => new Statement.CreateAliasType(default, new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }),
			"partitions on an option other than a compression" => Altered(new AlterTableAction.Rebuild(null, false, [Set("PAD_INDEX", "ON") with { Partitions = [new PartitionRange(Two, null)] }])),
			"partitions on an option with no value" => Altered(new AlterTableAction.Rebuild(null, false, [Flag("DATA_COMPRESSION") with { Partitions = [new PartitionRange(Two, null)] }])),
			"partitions on a BULK INSERT option" => new Statement.BulkInsert(T, Str, [Flag("TABLOCK") with { Partitions = [new PartitionRange(Two, null)] }]),
			"partitions on an INSERT BULK option" => new Statement.InsertBulk(T, [new ColumnDefinition(new Identifier("a"), null, null, [], null)], [Flag("TABLOCK") with { Partitions = [new PartitionRange(Two, null)] }]),
			"partitions on an OPENROWSET BULK option" => Joined(new TableSource.OpenRowsetBulk(Str, [Flag("SINGLE_BLOB") with { Partitions = [new PartitionRange(Two, null)] }], null)),
			"partitions on SAMPLE" => UpdateWith(new Option(new Identifier("SAMPLE"), new Expression.Measured(Two, new Identifier("PERCENT")), []) { Partitions = [new PartitionRange(Two, null)] }),
			"partitions on a statistics option other than RESAMPLE" => UpdateWith(Set("INCREMENTAL", "ON") with { Partitions = [new PartitionRange(Two, null)] }),
			"RESAMPLE in CREATE STATISTICS" => StatsWith(Flag("RESAMPLE")),
			"ROWCOUNT in CREATE STATISTICS" => StatsWith(new Option(new Identifier("ROWCOUNT"), Two, [])),
			"a statistics option outside the list" => UpdateWith(Set("X", "ON")),
			"a statistics option set to a name" => UpdateWith(Set("MAXDOP", "PRIMARY")),
			"a statistics switch set to a number" => StatsWith(new Option(new Identifier("INCREMENTAL"), Two, [])),
			"STATS_STREAM set to a number" => StatsWith(new Option(new Identifier("STATS_STREAM"), Two, [])),
			"a SAMPLE of a name" => UpdateWith(new Option(new Identifier("SAMPLE"), new Expression.Measured(A, new Identifier("ROWS")), [])),
			"a SAMPLE of a signed number" => UpdateWith(new Option(new Identifier("SAMPLE"), new Expression.Measured(Number("-5"), new Identifier("PERCENT")), [])),
			"PERSIST_SAMPLE_PERCENT without a scan" => StatsWith(Set("PERSIST_SAMPLE_PERCENT", "ON"), Flag("NORECOMPUTE")),
			"a table type with an option other than MEMORY_OPTIMIZED" => new Statement.CreateTableType(T, [IntColumn()]) { Options = [Set("DATA_COMPRESSION", "PAGE")] },
			"a table type with two options" => new Statement.CreateTableType(T, [IntColumn()]) { Options = [Set("MEMORY_OPTIMIZED", "ON"), Set("MEMORY_OPTIMIZED", "OFF")] },
			"a table type option with partitions" => new Statement.CreateTableType(T, [IntColumn()]) { Options = [Set("MEMORY_OPTIMIZED", "ON") with { Partitions = [new PartitionRange(Two, null)] }] },
			"a table type with a SPARSE column" => new Statement.CreateTableType(T, [IntColumn(new ColumnOption.Sparse())]),
			"a table type with a named constraint" => new Statement.CreateTableType(T, [IntColumn(), new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Name = U, Keys = [new SortItem(A)] })]),
			"a table type with a foreign key" => new Statement.CreateTableType(T, [IntColumn(), new TableElement.TableConstraint(new Constraint.ForeignKey([new Identifier("a")], null, new ReferencesSpecification(U, [], null, null, null, null)))]),
			"a table type with a computed column alone" => new Statement.CreateTableType(T, [new TableElement.Column(new ColumnDefinition(new Identifier("c"), null, null, [], null) { Options = [new ColumnOption.Computed(A)] })]),
			"a table type with a key told FILLFACTOR" => new Statement.CreateTableType(T, [IntColumn(), new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(A)], Options = [Flag("FILLFACTOR")] })]),
			"a table type named with an empty part" => new Statement.CreateTableType(new QualifiedName([new Identifier(""), new Identifier("t")]), [IntColumn()]),
			"an alias type named with an empty part" => new Statement.CreateAliasType(new QualifiedName([new Identifier(""), new Identifier("t")]), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }),
			"a full-text option outside the list" => TextWith(Set("X", "ON")),
			"a full-text option with no value" => TextWith(Flag("CHANGE_TRACKING")),
			"a full-text option written twice" => TextWith(Set("CHANGE_TRACKING", "AUTO"), Set("change_tracking", "OFF")),
			"CHANGE_TRACKING set to ON" => TextWith(Set("CHANGE_TRACKING", "ON")),
			"a STOPLIST of two parts" => TextWith(new Option(new Identifier("STOPLIST"), new Expression.Reference(new QualifiedName([new Identifier("a"), new Identifier("b")])), [])),
			"a STOPLIST set to a number" => TextWith(new Option(new Identifier("STOPLIST"), Two, [])),
			"a spatial option set to an expression" => SpatialWith(new Option(new Identifier("CELLS_PER_OBJECT"), new Expression.Binary(A, BinaryOperator.Add, Two), [])),
			"a spatial option set to a variable" => SpatialWith(new Option(new Identifier("CELLS_PER_OBJECT"), P, [])),
			"a spatial option set to a name of two parts" => SpatialWith(new Option(new Identifier("CELLS_PER_OBJECT"), new Expression.Reference(new QualifiedName([new Identifier("a"), new Identifier("b")])), [])),
			"a spatial option with no value" => SpatialWith(Flag("CELLS_PER_OBJECT")),
			"a spatial FILLFACTOR of zero" => SpatialWith(new Option(new Identifier("FILLFACTOR"), Number("0"), [])),
			"a spatial FILLFACTOR above 100" => SpatialWith(new Option(new Identifier("FILLFACTOR"), Number("101"), [])),
			"a spatial MAXDOP with a fraction" => SpatialWith(new Option(new Identifier("MAXDOP"), Number("1.5", NumericLiteralKind.Decimal), [])),
			"a spatial MAXDOP above 32767" => SpatialWith(new Option(new Identifier("MAXDOP"), Number("32768"), [])),
			"a spatial MAXDOP set to a name" => SpatialWith(Set("MAXDOP", "A")),
			"a spatial ONLINE set to ON" => SpatialWith(Set("ONLINE", "ON")),
			"a spatial DATA_COMPRESSION set to a word it does not read" => SpatialWith(Set("DATA_COMPRESSION", "FAST")),
			"a spatial XML_COMPRESSION" => SpatialWith(Set("XML_COMPRESSION", "OFF")),
			"a spatial STATISTICS_INCREMENTAL" => SpatialWith(Set("STATISTICS_INCREMENTAL", "OFF")),
			"a spatial option set to ON that is no switch" => SpatialWith(Set("CELLS_PER_OBJECT", "ON")),
			"a cache set to a name" => SequenceWith(new SequenceOption.Cache(A)),
			"a cache set to a signed number" => SequenceWith(new SequenceOption.Cache(Number("-5"))),
			"a cache set to a number with an exponent" => SequenceWith(new SequenceOption.Cache(Number("1e3", NumericLiteralKind.Approximate))),
			"CACHE beside NO CACHE" => SequenceWith(new SequenceOption.Cache(Two), new SequenceOption.NoCache()),
			"a cache on a new identity column" => IdentityColumn(new SequenceOption.Cache(null)),
			"NO CACHE on a new identity column" => IdentityColumn(new SequenceOption.NoCache()),
			"a cache size on a new identity column" => IdentityColumn(new SequenceOption.Cache(Two)),
			"an XML index built ONLINE" => XmlWith(Set("ONLINE", "ON")),
			"an XML index ignoring a duplicate key" => XmlWith(Set("IGNORE_DUP_KEY", "ON")),
			"an XML index option the statement does not read" => XmlWith(Set("RESUMABLE", "OFF")),
			"an XML index PAD_INDEX set to a name" => XmlWith(Set("PAD_INDEX", "A")),
			"an XML index FILLFACTOR set to a name" => XmlWith(Set("FILLFACTOR", "A")),
			"an XML index MAXDOP set to a signed number" => XmlWith(new Option(new Identifier("MAXDOP"), Number("-1"), [])),
			"an XML index option with no value" => XmlWith(Flag("PAD_INDEX")),
			"an XML index option with options of its own" => XmlWith(Set("ONLINE", "OFF") with { Options = [Flag("X")] }),
			"an XML index DATA_COMPRESSION" => XmlWith(Set("DATA_COMPRESSION", "PAGE")),
			"MINVALUE twice" => SequenceWith(new SequenceOption.Min(Two), new SequenceOption.Min(null, true)),
			"an identity option of one group twice" => Altered(new AlterTableAction.AlterColumn(C, new AlterColumnAction.IdentityOptions([new SequenceOption.Increment(Two), new SequenceOption.Increment(Two)]), true)),
			"an index key that is a number" => Created(new IndexDefinition(I) { Columns = [new IndexElement(Two)] }),
			"an index key with a null ordering" => Created(new IndexDefinition(I) { Columns = [new IndexElement(A, Nulls: NullOrdering.First)] }),
			"an index key of two parts" => Created(new IndexDefinition(I) { Columns = [new IndexElement(new Expression.Reference(new QualifiedName([new Identifier("a"), new Identifier("b")])))] }),
			"an inline index key that is a number" => Tabled(null, Indexed(new IndexDefinition(I) { Columns = [new IndexElement(Two)] })),
			"a view's Verb Create" => Viewed() with { Verb = DefinitionVerb.Create },
			"a view's Verb beside RECURSIVE" => Viewed() with { Verb = DefinitionVerb.Alter, Recursive = true },
			"a view's attributes beside a LOCAL check option" => Viewed() with { Attributes = [ViewAttribute.SchemaBinding], CheckOption = CheckOption.Local },
			"a cache on an identity column" => Altered(new AlterTableAction.AlterColumn(C, new AlterColumnAction.IdentityOptions([new SequenceOption.Cache(null)]), true)),
			"an option with partitions and options" => Altered(new AlterTableAction.Rebuild(null, false, [Set("DATA_COMPRESSION", "PAGE") with { Partitions = [new PartitionRange(Two, null)], Options = [Flag("X")] }])),
			"an option with an empty list of partitions" => Altered(new AlterTableAction.Rebuild(null, false, [Set("DATA_COMPRESSION", "PAGE") with { Partitions = [] }])),
			"a constraint dropped without its word by a name of two parts" => Altered(new AlterTableAction.DropConstraint(new QualifiedName([new Identifier("s"), new Identifier("c")]), null) { ConstraintKeywordOmitted = true }),
			"NOT FOR REPLICATION dropped online" => Altered(new AlterTableAction.AlterColumn(C, new AlterColumnAction.Property(false, ColumnPropertyKind.NotForReplication, null, [Set("ONLINE", "ON")]), true)),
			"TRUNCATE with IDENTITY and partitions" => new Statement.TruncateTable
			{
				Target     = new TableSource.Named(T),
				Identity   = IdentityRestart.Restart,
				Partitions = [new PartitionRange(Two, null)],
			},
			"a union join with a condition"         => UnionJoin with { Specification = new JoinSpecification.On(A) },
			"a natural union join"                  => UnionJoin with { Natural = true },
			"an outer union join"                   => UnionJoin with { OuterKeyword = true },
			"a partitioned union join"              => UnionJoin with { LeftPartition = [A] },
			"a union join partitioned on its right" => UnionJoin with { RightPartition = [A] },
			"a union join with a hint"              => UnionJoin with { Hint = JoinHint.Hash },
			_                                       => new LiteralValue.Binary("0A"),
		};

		Assert.ThrowsAny<ArgumentException>(() => SqlWriter.Write(node));
	}

	/// <summary><c>2</c>.</summary>
	static readonly Expression Two = Number("2");

	static readonly Expression Null = new LiteralValue.Null();

	static readonly Expression.Variable V = new(new Identifier("@v"));

	static Expression Number(string text, NumericLiteralKind kind = NumericLiteralKind.DecimalInteger)
	{
		return new LiteralValue.Numeric(text, kind);
	}

	/// <summary>A bulk option that is a word alone.</summary>
	static Option Flag(string name)
	{
		return new Option(new Identifier(name), null, []);
	}

	/// <summary><c>UPDATE t SET</c> the assignment given.</summary>
	static Statement.Update Updated(Assignment assignment)
	{
		return new Statement.Update { Target = new TableSource.Named(T), Assignments = [assignment] };
	}

	/// <summary><c>DELETE t OUTPUT a</c>, a statement that returns its rows.</summary>
	static Statement.Delete Returning()
	{
		return new Statement.Delete { Target = new TableSource.Named(T), Returning = new ReturningClause.Output([new SelectColumn.ExpressionItem(A)], null, null, null) };
	}

	/// <summary><c>INSERT u SELECT a FROM (</c>the statement<c>) AS c</c>, and any other tables given beside it.</summary>
	static Statement.Insert ReturnedInto(Statement change, params TableSource[] beside)
	{
		var rows = new TableSource.DataChange(null, change, new Alias(new Identifier("c")));

		return new Statement.Insert
		{
			Target      = new TableSource.Named(U),
			SourceValue = new InsertSource.Subquery(Selected with { From = new FromClause([rows, ..beside]) }),
		};
	}

	/// <summary>A pivot of t, for a refusal to be asked of.</summary>
	static TableSource.Pivot Pivoted(TableSource source, SqlList<QualifiedName>? names = null, Alias? alias = null)
	{
		return new TableSource.Pivot(source, new Expression.Invocation(T, [new Argument(A)]), new QualifiedName([new Identifier("b")]), names ?? [new QualifiedName([new Identifier("[1]", IdentifierStyle.Bracketed)])], alias ?? new Alias(new Identifier("p")));
	}

	/// <summary><c>'s'</c>, a string written out.</summary>
	static readonly LiteralValue.String Str = new("s");

	static readonly OpenDataSource Server = new(new LiteralValue.String("p"), new LiteralValue.String("i"));

	/// <summary>A collation named by the parts given.</summary>
	static CollationName Collation(params string[] parts)
	{
		return new CollationName(new QualifiedName([.. parts.Select(static one => new Identifier(one))]));
	}

	static CollationName Collation(Identifier part)
	{
		return new CollationName(new QualifiedName([part]));
	}

	static RowsetColumn Column(string? path = null, int? ordinal = null, bool typed = true)

	{
		return new RowsetColumn(new Identifier("c"), typed ? new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int } : null, path, false, ordinal);
	}

	/// <summary>That a T-SQL part of a query the writer has no text for is refused, rather than written as another.</summary>
	[Theory]
	[InlineData("a table variable whose name is not a variable")]
	[InlineData("a variable assignment whose name is not a variable")]
	[InlineData("a named table of one part starting with @")]
	[InlineData("a join hint on a CROSS JOIN")]
	[InlineData("a join hint without a join type")]
	[InlineData("a PIVOT whose alias has columns")]
	[InlineData("a PIVOT with no names")]
	[InlineData("an ODBC join directly over a PIVOT")]
	[InlineData("a table variable whose alias has columns")]
	[InlineData("a data source with hints")]
	[InlineData("a data source with a sample")]
	[InlineData("a data source with a system time")]
	[InlineData("a data source with alias columns")]
	[InlineData("a data source with ONLY")]
	[InlineData("GROUP BY ALL with WITH CUBE")]
	[InlineData("GROUP BY ALL with a quantifier")]
	[InlineData("XMLNAMESPACES with RECURSIVE")]
	[InlineData("a query hint with arguments in brackets")]
	[InlineData("a hint written bare with two arguments")]
	[InlineData("a hint written with = and no argument")]
	[InlineData("an OPTIMIZE FOR variable with a value and UNKNOWN")]
	[InlineData("a FOR XML mode that is none")]
	[InlineData("a FOR directive that is none")]
	[InlineData("a name on a FOR directive other than ROOT")]
	[InlineData("ABSENT on a FOR directive other than ELEMENTS")]
	[InlineData("an XML directive under FOR JSON")]
	[InlineData("a JSON directive under FOR XML")]
	[InlineData("INTO variables and INTO a table")]
	[InlineData("an APPLY with NATURAL")]
	[InlineData("an APPLY with OUTER")]
	[InlineData("an APPLY with a hint")]
	[InlineData("an APPLY with ON")]
	[InlineData("OPENROWSET with a provider string and a login")]
	[InlineData("OPENROWSET with neither a provider string nor a login")]
	[InlineData("OPENROWSET with a provider that is not a string")]
	[InlineData("OPENROWSET with a login part that is not a string")]
	[InlineData("an element name that is not a string")]
	[InlineData("a FOR directive's name that is not a string")]
	[InlineData("USE HINT with a hint that is not a string")]
	[InlineData("a query hint named for a phrase's first word")]
	[InlineData("a query hint whose name is not a regular identifier")]
	[InlineData("FORCESEEK with arguments as a named hint")]
	[InlineData("an ORDER of no column")]
	[InlineData("OPENDATASOURCE with FOR PATH")]
	[InlineData("a string as a table's name")]
	[InlineData("a string as a column reference")]
	[InlineData("the alias first with no alias")]
	[InlineData("the alias first with AS")]
	[InlineData("the alias first that is a variable's name")]
	[InlineData("a BULK option with options")]
	[InlineData("a BULK ORDER option with a value")]
	[InlineData("OPENXML with a schema and a schema table")]
	[InlineData("T-SQL's sample flags on a source not a table's name")]
	[InlineData("SYSTEM left out of a BERNOULLI sample")]
	[InlineData("an empty schema")]
	[InlineData("a schema column without a type")]
	[InlineData("a schema column with a path and an ordinal")]
	[InlineData("a schema column whose path is not one string")]
	[InlineData("CHANGETABLE VERSION with no key column")]
	[InlineData("CHANGETABLE VERSION with no key value")]
	[InlineData("CONTAINSTABLE with no column")]
	[InlineData("CONTAINSTABLE with two columns unbracketed")]
	[InlineData("CONTAINSTABLE with * among other columns")]
	[InlineData("CONTAINSTABLE with PROPERTY in brackets")]
	[InlineData("CONTAINSTABLE with the engine's own column")]
	[InlineData("CONTAINSTABLE with a column left out")]
	[InlineData("a schema column's qualified collation")]
	[InlineData("a schema column's bracketed collation")]
	[InlineData("a schema column's collation left out")]
	[InlineData("an INSERT BULK column's qualified collation")]
	[InlineData("an INSERT BULK column's bracketed collation")]
	[InlineData("FREETEXTTABLE with a qualified column")]
	[InlineData("FREETEXTTABLE with a value for a column")]
	[InlineData("a MATCH with no pattern")]
	[InlineData("a graph chain with no step")]
	[InlineData("a shortest path with no step")]
	[InlineData("a shortest path whose step is a last node")]
	[InlineData("+ with bounds other than {1,}")]
	[InlineData("a quantifier whose most is below its least")]
	[InlineData("a graph edge pointing nowhere")]
	[InlineData("FOR PATH on a LATERAL subquery")]
	public void A_query_part_with_no_text_is_refused(string which)
	{
		var named = new TableSource.Named(T);
		var json  = (SqlList<RowsetColumn>? schema) => Joined(new TableSource.OpenJson(A, null, schema));

		ISqlNode node = which switch
		{
			"a table variable whose name is not a variable"      => Joined(new TableSource.Variable(new Identifier("t"))),
			"a variable assignment whose name is not a variable" => new Query.Select { Columns = [new SelectColumn.VariableAssignment(new Identifier("x"), AssignmentOperator.Assign, A)] },
			"a named table of one part starting with @"          => Joined(new TableSource.Named(new QualifiedName([new Identifier("@t")]))),
			"a join hint on a CROSS JOIN"                        => Joined(new TableSource.Join { Left = named, Right = new TableSource.Named(U), Kind = JoinKind.Cross, Hint = JoinHint.Hash }),
			"a join hint without a join type"                    => Joined(new TableSource.Join { Left = named, Right = new TableSource.Named(U), Hint = JoinHint.Loop, Specification = new JoinSpecification.On(A) }),
			"a PIVOT whose alias has columns"                    => Joined(Pivoted(named, alias: new Alias(new Identifier("p"), [new Identifier("x")]))),
			"a PIVOT with no names"                              => Joined(Pivoted(named, [])),
			"an ODBC join directly over a PIVOT"                 => Joined(new TableSource.OdbcJoin(Pivoted(named))),
			"a table variable whose alias has columns"           => Joined(new TableSource.Variable(new Identifier("@t")) { Alias = new Alias(new Identifier("x"), [new Identifier("c")]) }),
			"a data source with hints"                           => Joined(named with { DataSource = Server, Hints = [new TableHint.Named(new Identifier("NOLOCK"), [])] }),
			"a data source with a sample"                        => Joined(named with { DataSource = Server, Sample = new SampleClause(SampleMethod.System, A) }),
			"a data source with a system time"                   => Joined(named with { DataSource = Server, SystemTime = new SystemTimeSpecification.All() }),
			"a data source with alias columns"                   => Joined(named with { DataSource = Server, Alias = new Alias(new Identifier("x"), [new Identifier("c")]) }),
			"a data source with ONLY"                            => Joined(named with { DataSource = Server, Only = true }),
			"GROUP BY ALL with WITH CUBE"                        => Selected with { GroupBy = new GroupByClause(null, [new GroupingElement.Ordinary([A])]) { AllKeyword = true, With = GroupByWith.Cube } },
			"GROUP BY ALL with a quantifier"                     => Selected with { GroupBy = new GroupByClause(SetQuantifier.All, [new GroupingElement.Ordinary([A])]) { AllKeyword = true } },
			"XMLNAMESPACES with RECURSIVE"                       => Selected with { With = new WithClause(true, []) { XmlNamespaces = [new XmlNamespace(new LiteralValue.String("u"), null)] } },
			"a query hint with arguments in brackets"            => new Statement.Select { Query = Selected, Hints = [new QueryHint.Named(new Identifier("MAXDOP"), [A])] },
			"a hint written bare with two arguments"             => new Statement.Select { Query = Selected, Hints = [new QueryHint.Named(new Identifier("MAXDOP"), [A, B]) { Form = HintArgumentForm.Bare }] },
			"a hint written with = and no argument"              => Joined(named with { Hints = [new TableHint.Named(new Identifier("INDEX"), []) { Form = HintArgumentForm.Assigned }] }),
			"an OPTIMIZE FOR variable with a value and UNKNOWN"  => new Statement.Select { Query = Selected, Hints = [new QueryHint.OptimizeFor([new OptimizeForVariable(new Identifier("@a"), A, true)])] },
			"a FOR XML mode that is none"                        => Selected with { For = new ForClause.Xml((XmlMode)99, null, []) },
			"a FOR directive that is none"                       => Selected with { For = new ForClause.Xml(XmlMode.Raw, null, [new ForDirective((ForDirectiveKind)99)]) },
			"a name on a FOR directive other than ROOT"          => Selected with { For = new ForClause.Xml(XmlMode.Raw, null, [new ForDirective(ForDirectiveKind.Type, A)]) },
			"ABSENT on a FOR directive other than ELEMENTS"      => Selected with { For = new ForClause.Xml(XmlMode.Raw, null, [new ForDirective(ForDirectiveKind.ElementsXsiNil, Absent: true)]) },
			"an XML directive under FOR JSON"                    => Selected with { For = new ForClause.Json(JsonMode.Path, [new ForDirective(ForDirectiveKind.XmlSchema)]) },
			"a JSON directive under FOR XML"                     => Selected with { For = new ForClause.Xml(XmlMode.Raw, null, [new ForDirective(ForDirectiveKind.WithoutArrayWrapper)]) },
			"INTO variables and INTO a table"                    => Selected with { Into = new IntoClause([A]), IntoTable = new SelectIntoTable(T, null) },
			"an APPLY with NATURAL"                              => Joined(new TableSource.Join { Left = named, Right = new TableSource.Named(U), Kind = JoinKind.CrossApply, Natural = true }),
			"an APPLY with OUTER"                                => Joined(new TableSource.Join { Left = named, Right = new TableSource.Named(U), Kind = JoinKind.OuterApply, OuterKeyword = true }),
			"an APPLY with a hint"                               => Joined(new TableSource.Join { Left = named, Right = new TableSource.Named(U), Kind = JoinKind.CrossApply, Hint = JoinHint.Hash }),
			"an APPLY with ON"                                   => Joined(new TableSource.Join { Left = named, Right = new TableSource.Named(U), Kind = JoinKind.CrossApply, Specification = new JoinSpecification.On(A) }),
			"OPENROWSET with a provider string and a login"      => Joined(new TableSource.OpenRowset(Str, Str, new RowsetLogin(Str, Str, Str), A)),
			"OPENROWSET with a provider that is not a string"    => Joined(new TableSource.OpenRowset(A, Str, null, A)),
			"OPENROWSET with a login part that is not a string"  => Joined(new TableSource.OpenRowset(Str, null, new RowsetLogin(Str, A, Str), A)),
			"an element name that is not a string"               => Selected with { For = new ForClause.Xml(XmlMode.Path, A, []) },
			"a FOR directive's name that is not a string"        => Selected with { For = new ForClause.Xml(XmlMode.Raw, null, [new ForDirective(ForDirectiveKind.Root, A)]) },
			"USE HINT with a hint that is not a string"          => new Statement.Select { Query = Selected, Hints = [new QueryHint.UseHint([A])] },
			"a query hint named for a phrase's first word"       => new Statement.Select { Query = Selected, Hints = [new QueryHint.Named(new Identifier("HASH"), [])] },
			"a query hint whose name is not a regular identifier" => new Statement.Select { Query = Selected, Hints = [new QueryHint.Named(new Identifier("[KEEP PLAN]", IdentifierStyle.Bracketed), [])] },
			"FORCESEEK with arguments as a named hint"           => Joined(named with { Hints = [new TableHint.Named(new Identifier("FORCESEEK"), [A])] }),
			"an ORDER of no column"                              => Joined(new TableSource.OpenRowsetBulk(A, [new Option(new Identifier("ORDER"), null, []) { Order = new RowOrder([], false) }], null)),
			"a string as a table's name"                         => Joined(new TableSource.Named(new QualifiedName([new Identifier("t", IdentifierStyle.String)]))),
			"a string as a column reference"                     => Selected with { Columns = [new SelectColumn.ExpressionItem(new Expression.Reference(new QualifiedName([new Identifier("a", IdentifierStyle.NationalString)])))] },
			"the alias first with no alias"                      => Selected with { Columns = [new SelectColumn.ExpressionItem(A) { AliasFirst = true }] },
			"the alias first with AS"                            => Selected with { Columns = [new SelectColumn.ExpressionItem(A, new Identifier("x"), true) { AliasFirst = true }] },
			"the alias first that is a variable's name"          => Selected with { Columns = [new SelectColumn.ExpressionItem(A, new Identifier("@x")) { AliasFirst = true }] },
			"OPENDATASOURCE with FOR PATH"                       => Joined(named with { DataSource = Server, ForPath = true }),
			"OPENROWSET with neither a provider string nor a login" => Joined(new TableSource.OpenRowset(Str, null, null, A)),
			"a BULK option with options"                         => Joined(new TableSource.OpenRowsetBulk(A, [new Option(new Identifier("FORMAT"), A, [new Option(new Identifier("X"), null, [])])], null)),
			"a BULK ORDER option with a value"                   => Joined(new TableSource.OpenRowsetBulk(A, [new Option(new Identifier("ORDER"), A, []) { Order = new RowOrder([new SortItem(A)], false) }], null)),
			"OPENXML with a schema and a schema table"           => Joined(new TableSource.OpenXml(A, B, null, [Column()], T)),
			"T-SQL's sample flags on a source not a table's name" => Joined(new TableSource.Function(new Expression.Invocation(T, [])) { Sample = new SampleClause(SampleMethod.System, A) { Unit = SampleUnit.Rows } }),
			"SYSTEM left out of a BERNOULLI sample"              => Joined(named with { Sample = new SampleClause(SampleMethod.Bernoulli, A) { MethodOmitted = true } }),
			"CHANGETABLE VERSION with no key column"             => Joined(new TableSource.ChangeTableVersion(T, [], [A], false)),
			"CHANGETABLE VERSION with no key value"              => Joined(new TableSource.ChangeTableVersion(T, [new Identifier("k")], [], false)),
			"CONTAINSTABLE with no column"                       => Joined(new TableSource.ContainsTable(T, [], A, null, null) { ColumnsBracketed = true }),
			"CONTAINSTABLE with two columns unbracketed"         => Joined(new TableSource.ContainsTable(T, [Searched("a"), Searched("b")], A, null, null)),
			"CONTAINSTABLE with the engine's own column"         => Joined(new TableSource.ContainsTable(T, [Searched("$ACTION")], A, null, null)),
			"a schema column's qualified collation"              => json([Column() with { Collation = Collation("a", "b") }]),
			"a schema column's bracketed collation"              => json([Column() with { Collation = Collation(new Identifier("[a]", IdentifierStyle.Bracketed)) }]),
			"a schema column's collation left out"               => json([Column() with { Collation = Collation("") }]),
			"an INSERT BULK column's qualified collation"        => new Statement.InsertBulk(T, [new ColumnDefinition(new Identifier("a"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null, [], Collation("a", "b"))], []),
			"an INSERT BULK column's bracketed collation"        => new Statement.InsertBulk(T, [new ColumnDefinition(new Identifier("a"), new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, null, [], null) { Options = [new ColumnOption.Collation(Collation(new Identifier("[a]", IdentifierStyle.Bracketed)))] }], []),
			"CONTAINSTABLE with a column left out"               => Joined(new TableSource.ContainsTable(T, [Searched("")], A, null, null)),
			"CONTAINSTABLE with * among other columns"           => Joined(
new TableSource.ContainsTable(T, [Searched(), new Expression.Asterisk()], A, null, null) { ColumnsBracketed = true }),
			"CONTAINSTABLE with PROPERTY in brackets"            => Joined(new TableSource.ContainsTable(T, [new Expression.Invocation(new QualifiedName([new Identifier("PROPERTY")]), [new Argument(Searched()), new Argument(A)])], A, null, null) { ColumnsBracketed = true }),
			"FREETEXTTABLE with a qualified column"              => Joined(new TableSource.FreetextTable(T, [new Expression.Reference(new QualifiedName([new Identifier("t"), new Identifier("c")]))], A, null, null)),
			"FREETEXTTABLE with a value for a column"            => Joined(new TableSource.FreetextTable(T, [new Expression.Variable(new Identifier("@v"))], A, null, null)),
			"a MATCH with no pattern"                            => Matched(),
			"a graph chain with no step"                         => Matched(new GraphPattern.Chain(Node("a"), [])),
			"a shortest path with no step"                       => Matched(new GraphPattern.ShortestPath(Node("a"), [], new GraphQuantifier(1, null, true), false)),
			"a shortest path whose step is a last node"          => Matched(Shortest(new GraphQuantifier(1, null, true), step: Node("b", true))),
			"+ with bounds other than {1,}"                      => Matched(Shortest(new GraphQuantifier(1, 3, true))),
			"a quantifier whose most is below its least"         => Matched(Shortest(new GraphQuantifier(3, 1, false))),
			"a graph edge pointing nowhere"                      => Matched(new GraphPattern.Chain(Node("a"), [new GraphStep(new GraphEdge(new Identifier("e"), (GraphDirection)9), Node("b"))])),
			"FOR PATH on a LATERAL subquery"                     => Joined(new TableSource.Subquery(Selected) { Lateral = true, ForPath = true }),
			"an empty schema"                                    => json([]),
			"a schema column without a type"                     => json([Column(typed: false)]),
			"a schema column with a path and an ordinal"         => json([Column("'$.a'", 1)]),
			_                                                    => json([Column("'$.a') AS j; DROP TABLE t; --")]),
		};

		Assert.ThrowsAny<ArgumentException>(() => SqlWriter.Write(node));
	}

	/// <summary>
	/// A join's right side that is a join: bare only where the outer join writes its ON after it, which both grammars
	/// read as closing the chain on the right; bracketed after a CROSS JOIN, a NATURAL JOIN or an APPLY. Each text is
	/// read back by the parsers that read it and written again unchanged.
	/// </summary>
	[Theory]
	[InlineData("two right-nested CROSS JOINs",             "t CROSS JOIN (u CROSS JOIN v)",        true,  true)]
	[InlineData("a CROSS JOIN whose right side is an APPLY", "t CROSS JOIN (u CROSS APPLY v)",       false, true)]
	[InlineData("a NATURAL JOIN whose right side is a join", "t NATURAL JOIN (u CROSS JOIN v)",      true,  false)]
	[InlineData("the nested ON",                             "t JOIN u JOIN v ON a = b ON b = a",    true,  true)]
	[InlineData("an APPLY in a qualified join's right side", "t JOIN u CROSS APPLY f(u.a) ON c = a", false, true)]
	[InlineData("a PIVOT in a qualified join's right side",  "t JOIN u PIVOT (t(a) FOR b IN ([1])) p ON c = a", false, true)]
	public void A_join_on_the_right_is_bracketed_only_without_an_ON(string which, string written, bool standard, bool transactSql)
	{
		var t = new TableSource.Named(T);
		var u = new TableSource.Named(U);
		var v = new TableSource.Named(new QualifiedName([new Identifier("v")]));
		var c  = new Expression.Reference(new QualifiedName([new Identifier("c")]));
		var ab = new Expression.Comparison(A, ComparisonOperator.Equal, B);
		var ba = new Expression.Comparison(B, ComparisonOperator.Equal, A);
		var ca = new Expression.Comparison(c, ComparisonOperator.Equal, A);

		TableSource source = which switch
		{
			"two right-nested CROSS JOINs" =>
				new TableSource.Join { Left = t, Right = new TableSource.Join { Left = u, Right = v, Kind = JoinKind.Cross }, Kind = JoinKind.Cross },
			"a CROSS JOIN whose right side is an APPLY" =>
				new TableSource.Join { Left = t, Right = new TableSource.Join { Left = u, Right = v, Kind = JoinKind.CrossApply }, Kind = JoinKind.Cross },
			"a NATURAL JOIN whose right side is a join" =>
				new TableSource.Join { Left = t, Right = new TableSource.Join { Left = u, Right = v, Kind = JoinKind.Cross }, Natural = true },
			"the nested ON" =>
				new TableSource.Join
				{
					Left          = t,
					Right         = new TableSource.Join { Left = u, Right = v, Specification = new JoinSpecification.On(ab) },
					Specification = new JoinSpecification.On(ba),
				},
			"an APPLY in a qualified join's right side" =>
				new TableSource.Join
				{
					Left = t,
					Right = new TableSource.Join
					{
						Left  = u,
						Right = new TableSource.Function(new Expression.Invocation(new QualifiedName([new Identifier("f")]),
							[new Argument(new Expression.Reference(new QualifiedName([new Identifier("u"), new Identifier("a")])))])),
						Kind  = JoinKind.CrossApply,
					},
					Specification = new JoinSpecification.On(ca),
				},
			_ =>
				new TableSource.Join { Left = t, Right = Pivoted(u), Specification = new JoinSpecification.On(ca) },
		};

		var text = SqlWriter.Write(new Statement.Select { Query = Joined(source) });

		Assert.Contains("FROM " + written, text, StringComparison.Ordinal);

		if (standard)
			Assert.Equal(text, SqlWriter.Write(SqlStandardParser.ParseStatement(text)));

		if (transactSql)
			Assert.Equal(text, TransactSqlWriter.Write(TransactSqlParser.Located.ParseStatement(text)));
	}

	/// <summary>
	/// That the writer brackets what the grammar would otherwise read another way, and writes the T-SQL parts of a
	/// named table even where TABLE t would otherwise stand for it.
	/// </summary>
	[Theory]
	[InlineData("a PIVOT of a join",            "(t CROSS JOIN u) PIVOT (t(a) FOR b IN ([1])) p")]
	[InlineData("an APPLY of a join",           "t OUTER APPLY (u LEFT JOIN v ON a)")]
	[InlineData("TABLE t with a data source",   "OPENDATASOURCE('p', 'i').t")]
	[InlineData("xml written as a name",        "[xml](CONTENT s)")]
	[InlineData("xml qualified by sys",         "sys.xml")]
	[InlineData("JSON_QUERY with no path",      "JSON_QUERY(a)")]
	[InlineData("a string alias",               "SELECT a 'b c'")]
	[InlineData("a national string alias first", "SELECT N'h''i' = a")]
	[InlineData("a variable through a column",  "SET @v = a += b")]
	[InlineData("a method called on a column",  "SET a.WRITE(b)")]
	public void The_writer_brackets_and_keeps_what_the_grammar_needs(string which, string written)
	{
		var t = new TableSource.Named(T);
		var u = new TableSource.Named(U);
		var v = new TableSource.Named(new QualifiedName([new Identifier("v")]));

		ISqlNode node = which switch
		{
			"a PIVOT of a join"  => Joined(Pivoted(new TableSource.Join { Left = t, Right = u, Kind = JoinKind.Cross })),
			"an APPLY of a join" => Joined(new TableSource.Join
			{
				Left  = t,
				Right = new TableSource.Join { Left = u, Right = v, Kind = JoinKind.Left, Specification = new JoinSpecification.On(A) },
				Kind  = JoinKind.OuterApply,
			}),
			"xml written as a name" => new DataType.Xml(XmlTypeModifier.Content, new QualifiedName([new Identifier("s")]))
			{
				WrittenName = new QualifiedName([new Identifier("[xml]", IdentifierStyle.Bracketed)]),
			},
			"a string alias"       => Selected with { Columns = [new SelectColumn.ExpressionItem(A, new Identifier("b c", IdentifierStyle.String))] },
			"a national string alias first" => Selected with
			{
				Columns = [new SelectColumn.ExpressionItem(A, new Identifier("h'i", IdentifierStyle.NationalString)) { AliasFirst = true }],
			},
			"a variable through a column" => new Statement.Update
			{
				Target      = t,
				Assignments = [Assigned() with { Variable = new Expression.Variable(new Identifier("@v")), Operator = AssignmentOperator.Add }],
			},
			"a method called on a column" => new Statement.Update
			{
				Target      = t,
				Assignments = [new Assignment([], new Expression.Member(A, MemberAccessKind.Dot, new Identifier("WRITE"), [new Argument(B)]))],
			},
			"JSON_QUERY with no path" => new Expression.JsonQuery(new JsonApiCommon(A, null, null, []), null, null, null, null, null),
			"xml qualified by sys" => new DataType.Xml() { WrittenName = new QualifiedName([new Identifier("sys"), new Identifier("xml")]) },
			_                    => new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([t with { DataSource = Server }]), Table = true },
		};

		Assert.Contains(written, SqlWriter.Write(node), StringComparison.Ordinal);
	}

	/// <summary>SQL-92's own nodes, which SQL:2003 removed, written as SQL-92 writes them.</summary>
	[Fact]
	public void SQL92s_own_nodes_are_written()
	{
		Assert.Equal("SELECT a FROM t UNION JOIN u", SqlWriter.Write(Selected with { From = new FromClause([UnionJoin]) }));
		Assert.Equal("B'0101'", SqlWriter.Write(new LiteralValue.BitString("0101")));
		Assert.Equal("BIT VARYING(8)", SqlWriter.Write(new DataType.BitString(BitStringTypeKind.BitVarying, 8)));
	}

	static readonly TableSource.Join UnionJoin = new()
	{
		Left  = new TableSource.Named(T),
		Right = new TableSource.Named(new QualifiedName([new Identifier("u")])),
		Kind  = JoinKind.Union,
	};

	/// <summary>That a name which is neither a name nor a variable is refused rather than skipped.</summary>
	[Fact]
	public void A_transaction_name_that_names_nothing_is_refused()
	{
		var empty = new Statement.Commit { Keyword = TransactionKeyword.Transaction, Name = new TransactionName(null) };

		Assert.Throws<ArgumentException>(() => SqlWriter.Write(empty));
	}

	// A value the writer refuses outright is not a silent one, so a throw is read as "it has text for
	// this and declines to print it here", which is what the throwing default is for.
	/// <summary>
	/// The standard's text for the node, or PostgreSQL's where the standard refuses the node as one only PostgreSQL reads
	/// (marked as such, so that it is never the same text as the standard's for another value), or "(refused)".
	/// </summary>
	/// <summary>The kind a character type's spelling is a word for: the varying kinds where the spelling has one.</summary>
	static CharacterTypeKind CharacterKindSpelled(CharacterTypeSpelling spelling)
	{
		return spelling switch
		{
			CharacterTypeSpelling.Nchar or CharacterTypeSpelling.Nvarchar => CharacterTypeKind.NationalCharacterVarying,
			CharacterTypeSpelling.Clob                                    => CharacterTypeKind.CharacterLargeObject,
			CharacterTypeSpelling.Nclob                                   => CharacterTypeKind.NationalCharacterLargeObject,
			_                                                             => CharacterTypeKind.CharacterVarying,
		};
	}

	/// <summary>The kind a numeric type's spelling is a word for.</summary>
	static NumericTypeKind NumericKindSpelled(NumericTypeSpelling spelling)
	{
		return spelling switch
		{
			NumericTypeSpelling.Dec    => NumericTypeKind.Decimal,
			NumericTypeSpelling.Int2   => NumericTypeKind.SmallInt,
			NumericTypeSpelling.Int8   => NumericTypeKind.BigInt,
			NumericTypeSpelling.Float4 => NumericTypeKind.Real,
			NumericTypeSpelling.Float8 => NumericTypeKind.DoublePrecision,
			_                          => NumericTypeKind.Integer,
		};
	}

	static string? Write(Func<object, ISqlNode> build, object value)
	{
		try
		{
			return SqlWriter.Write(build(value));
		}
		catch (ArgumentException)
		{
			try
			{
				return "PostgreSQL: " + PostgreSqlWriter.Write(build(value));
			}
			catch (ArgumentException)
			{
				try
				{
					return "T-SQL: " + TransactSqlWriter.Write(build(value));
				}
				catch (Exception)
				{
					return "(refused)";
				}
			}
			catch (Exception)
			{
				return "(refused)";
			}
		}
		catch (Exception)
		{
			return "(refused)";
		}
	}
}
