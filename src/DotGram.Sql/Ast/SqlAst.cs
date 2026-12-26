using System;
using System.Collections.Generic;

namespace DotGram.Sql.Ast;

/// <summary>
/// What every node is. It introduces no class inheritance level: every polymorphic family is an
/// independent one-level hierarchy (Statement -> Statement.Select, Expression -> Expression.Binary).
/// </summary>
/// <remarks>
/// Where a node was written is <see cref="ISqlSpan"/>, as in the tree built today: a family's abstract
/// record keeps the span for all its members, and a record of no family keeps its own. It is a property
/// of the node, not a base class.
/// <para>
/// A node compares by what was written and not where: the span is held in a field whose values are
/// all equal, and every list is a <see cref="SqlList{T}"/>, which compares element by element. So a
/// tree equals its own reparse, located or not.
/// </para>
/// <para>
/// Everything else it compares, how a construct was spelled included: <c>a != b</c> and <c>a &lt;&gt; b</c>,
/// <c>DROP PROC p</c> and <c>DROP PROCEDURE p</c>, and a constant written as <c>'a'</c>, PostgreSQL's <c>E'a'</c> or
/// <c>$$a$$</c> are unequal trees. <see cref="SqlComparer.Semantic"/> compares them leaving the spelling out, and
/// finds those equal.
/// </para>
/// </remarks>
public interface ISqlNode : ISqlSpan;

/// <summary>
/// Marks a property that records WHICH of two spellings was written, where the reference publishes two
/// words for one meaning.
/// </summary>
/// <remarks>
/// <para>
/// The tree keeps one node for one meaning and the spelling beside it, so that a round trip gives the
/// text back as written: <c>!=</c> against <c>&lt;&gt;</c>, <c>MAX</c> against a number,
/// <c>READ_ONLY</c> against <c>READONLY</c>, <c>PROC</c> against <c>PROCEDURE</c>. Without the flag the
/// two spellings are one tree and the writer has to pick one, which loses the other.
/// </para>
/// <para>
/// Equality and the hash compare such a property as they compare every other, so two trees that differ only
/// in how something was spelled are unequal. <see cref="SqlComparer.Semantic"/> leaves the marked properties out,
/// and nothing else: the property is held in a <see cref="SqlSpelling{T}"/>, which answers equal and hashes as
/// nothing inside that comparer. A flag that says what a construct is rather than how it was written — <c>MAX</c>
/// on a character type with no length, hexits against bits — is not marked, and that comparer compares it too. A
/// literal's <see cref="LiteralSpelling"/>, how a constant written as quoted text was written, is marked and held
/// the same way.
/// </para>
/// <para>
/// It is here so that the check can find them. <c>SqlWriterCoverageTests</c> asks of every property
/// marked this way that turning it on changes what the writer prints, and refuses to pass while one of
/// them has no such row — so a flag added later joins the check by being a flag rather than by anyone
/// remembering it. Internal, so it is not part of what a consumer sees; the test reads it by name.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class SpellingAttribute : Attribute;

// Text is the identifier as written, its quotes included. UnicodeEscape is `U&"a" UESCAPE '!'`'s character.
public sealed record Identifier(string Text, IdentifierStyle Style = IdentifierStyle.Regular, char? UnicodeEscape = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// T-SQL: Database Identifiers (Transact-SQL). `Bracketed` is T-SQL's `[x]`.
// T-SQL: SELECT Clause (Transact-SQL). `String` and `NationalString`: a column alias written as a string, 'x' or N'x',
// whose text is the string's content with its doubled quotes undone.
public enum IdentifierStyle { Regular, Delimited, UnicodeDelimited, Bracketed, String, NationalString }

// T-SQL: SQL Server Utilities Statements - GO. `GO` is the client tool's and not the language's, so the batch holds the line
// that ended it as written rather than as a statement.
/// <summary>
/// What a client sends the server in one call: the statements of one batch of a script, and
/// the <c>GO</c> line that ended it — <c>GO</c>, or <c>GO 5</c> for a batch sent five times —
/// or null where nothing did, which is the last batch of a file.
/// </summary>
/// <remarks>
/// Not a statement and not a node: a script is a client's idea, and the server never sees the
/// line a batch ends at. So it is a record of its own, holding the
/// statements, and it is what <c>TryParseScript</c> hands back a list of. Only T-SQL has the
/// <c>GO</c> line: a script of another dialect is one batch with no <c>GO</c>.
/// <para>
/// Two batches are equal when their statements and their <c>GO</c> lines are: <see cref="Source"/>
/// says where a batch was read from, as a node's span does, and takes no part in equality either,
/// so two readings of one script give equal batches.
/// </para>
/// </remarks>
/// <param name="Statements">The batch's statements, in order.</param>
/// <param name="Go">The <c>GO</c> line that ended the batch, as written; null where nothing did.</param>
public sealed record Batch(SqlList<Statement> Statements, string? Go = null)
{
	/// <summary>Where the batch was read from, held where the record's equality does not look.</summary>
	SqlUncompared<ScriptBatch> _source;

	/// <summary>
	/// The batch as the script was cut: its text, how many times it is sent, and the way back from
	/// a position in it to where that was written. Null for a batch made by hand.
	/// </summary>
	public ScriptBatch? Source { get => _source.Value; init => _source = new(value); }
}

/// <summary>
/// A statement: one of the records nested in this one, such as <see cref="Select"/>, <see cref="Insert"/>,
/// <see cref="Update"/>, <see cref="Delete"/>, <see cref="Merge"/> or <see cref="CreateTable"/>. What
/// <c>ParseStatement</c> returns, and what a <see cref="Batch"/> holds.
/// </summary>
/// <remarks>
/// BNF: the top-level SQL statement containers and the executable, schema, data, control, transaction,
/// session and dynamic statement families. Switch on the nested type, or walk the tree with
/// <c>SqlWalker</c>.
/// </remarks>
public abstract partial record Statement : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected Statement()
	{
	}

	/// <summary>
	/// BNF: <c>&lt;direct select statement: multiple rows&gt;</c>, <c>&lt;cursor specification&gt;</c>,
	/// <c>&lt;select statement: single row&gt;</c>, <c>&lt;dynamic single row select statement&gt;</c>. A
	/// query as a statement: the query, and what only a statement has.
	/// </summary>
	/// <remarks>
	/// Everything a query says is in <see cref="Query"/>, which is what a subquery, a derived table, a
	/// common table expression and an INSERT's source hold as well; a statement adds only what no
	/// subquery may write.
	/// </remarks>
	public sealed partial record Select : Statement
	{
		/// <summary>
		/// The query: its clauses, its set operations and its ORDER BY.
		/// </summary>
		public required Query Query { get; init; }

		/// <summary>T-SQL: Query Hints. The statement's <c>OPTION (…)</c>, which a subquery may not write.</summary>
		public SqlList<QueryHint> Hints { get; init; } = [];
	}

	/// <summary>
	/// BNF: <c>&lt;insert statement&gt;</c>. <c>INSERT INTO t (a, b) …</c>: the table, the columns named, and
	/// the rows, from <c>VALUES</c>, a query or <c>DEFAULT VALUES</c>.
	/// </summary>
	public sealed partial record Insert : Statement
	{
		/// <summary>T-SQL: TOP. <c>INSERT TOP (n) INTO t …</c>.</summary>
		public TopClause? Top { get; init; }

		/// <summary>
		/// The table the rows go into.
		/// </summary>
		public required TableSource Target { get; init; }

		/// <summary>
		/// The columns named after the table, in order; empty where none were.
		/// </summary>
		public SqlList<Identifier> Columns { get; init; } = [];

		/// <summary>
		/// <c>OVERRIDING USER VALUE</c> or <c>OVERRIDING SYSTEM VALUE</c>; null where neither was written.
		/// </summary>
		public OverrideKind? Override { get; init; }

		/// <summary>
		/// Where the rows come from: a query, a <c>VALUES</c> list, or <c>DEFAULT VALUES</c>, the default.
		/// </summary>
		public InsertSource SourceValue { get; init; } = new InsertSource.DefaultValues();

		/// <summary>
		/// What the statement gives back: PostgreSQL's <c>RETURNING</c>, at the end, or T-SQL's <c>OUTPUT</c>, after the column list, before the rows;
		/// null where neither was written.
		/// </summary>
		public ReturningClause? Returning { get; init; }
	}

	/// <summary>
	/// BNF: <c>&lt;update statement: searched&gt;</c>, <c>&lt;update statement: positioned&gt;</c>, and the
	/// dynamic and preparable positioned updates. <c>UPDATE t SET a = 1 WHERE …</c>, or
	/// <c>… WHERE CURRENT OF c</c>.
	/// </summary>
	public sealed partial record Update : Statement
	{
		/// <summary>T-SQL: TOP. <c>UPDATE TOP (n) t SET …</c>.</summary>
		public TopClause? Top { get; init; }

		/// <summary>
		/// The table updated; null in a preparable positioned statement, which may leave its table out.
		/// </summary>
		public TableSource? Target { get; init; }

		/// <summary>
		/// <c>FOR PORTION OF p FROM x TO y</c>: the part of an application-time period updated.
		/// </summary>
		public PeriodPortion? Portion { get; init; }

		/// <summary>
		/// The name the table is given after it (<c>UPDATE t AS u SET …</c>).
		/// </summary>
		public Alias? Alias { get; init; }

		/// <summary>
		/// The <c>SET</c> list, in order.
		/// </summary>
		public SqlList<Assignment> Assignments { get; init; } = [];

		/// <summary>
		/// The <c>WHERE</c> condition of a searched update; null where none was written.
		/// </summary>
		public Expression? Where { get; init; }

		/// <summary>
		/// The cursor of <c>WHERE CURRENT OF c</c>, in a positioned update.
		/// </summary>
		public CursorReference? CurrentOf { get; init; }

		/// <summary>
		/// What the statement gives back: PostgreSQL's <c>RETURNING</c>, at the end, or T-SQL's <c>OUTPUT</c>, after SET, before the second FROM;
		/// null where neither was written.
		/// </summary>
		public ReturningClause? Returning { get; init; }
	}

	/// <summary>
	/// BNF: <c>&lt;delete statement: searched&gt;</c>, <c>&lt;delete statement: positioned&gt;</c>, and the
	/// dynamic and preparable positioned deletes. <c>DELETE FROM t WHERE …</c>, or
	/// <c>… WHERE CURRENT OF c</c>.
	/// </summary>
	public sealed partial record Delete : Statement
	{
		/// <summary>T-SQL: TOP. <c>DELETE TOP (n) FROM t …</c>.</summary>
		public TopClause? Top { get; init; }

		/// <summary>
		/// The table rows are deleted from; null in a preparable positioned statement, which may leave its
		/// table out.
		/// </summary>
		public TableSource? Target { get; init; }

		/// <summary>
		/// <c>FOR PORTION OF p FROM x TO y</c>: the part of an application-time period deleted.
		/// </summary>
		public PeriodPortion? Portion { get; init; }

		/// <summary>
		/// The name the table is given after it (<c>DELETE FROM t AS u …</c>).
		/// </summary>
		public Alias? Alias { get; init; }

		/// <summary>
		/// The <c>WHERE</c> condition of a searched delete; null where none was written.
		/// </summary>
		public Expression? Where { get; init; }

		/// <summary>
		/// The cursor of <c>WHERE CURRENT OF c</c>, in a positioned delete.
		/// </summary>
		public CursorReference? CurrentOf { get; init; }

		/// <summary>
		/// What the statement gives back: PostgreSQL's <c>RETURNING</c>, at the end, or T-SQL's <c>OUTPUT</c>, after the target, before the second FROM;
		/// null where neither was written.
		/// </summary>
		public ReturningClause? Returning { get; init; }
	}

	/// <summary>
	/// BNF: <c>&lt;merge statement&gt;</c>. <c>MERGE INTO t USING s ON … WHEN MATCHED THEN …</c>: a table
	/// changed row by row from another, as each row matches or does not.
	/// </summary>
	public sealed partial record Merge : Statement
	{
		/// <summary>T-SQL: TOP. <c>MERGE TOP (n) INTO t …</c>.</summary>
		public TopClause? Top { get; init; }

		/// <summary>
		/// The table changed.
		/// </summary>
		public required TableSource Target { get; init; }

		/// <summary>
		/// The name the target is given after it.
		/// </summary>
		public Alias? Alias { get; init; }

		/// <summary>
		/// The table source of <c>USING</c>, which the rows come from.
		/// </summary>
		public required TableSource SourceTable { get; init; }

		/// <summary>
		/// The <c>ON</c> condition, which says whether a source row matches a target row.
		/// </summary>
		public required Expression On { get; init; }

		/// <summary>
		/// The <c>WHEN … THEN …</c> clauses, in the order written.
		/// </summary>
		public SqlList<MergeClause> Clauses { get; init; } = [];

		/// <summary>
		/// What the statement gives back: PostgreSQL's <c>RETURNING</c>, at the end, or T-SQL's <c>OUTPUT</c>, after the last WHEN;
		/// null where neither was written.
		/// </summary>
		public ReturningClause? Returning { get; init; }
	}

	// BNF: <truncate table statement>
	public sealed partial record TruncateTable : Statement
	{
		public required TableSource Target { get; init; }
		public IdentityRestart? Identity { get; init; }
	}

	// BNF: <schema definition>
	public sealed record CreateSchema : Statement
	{
		public QualifiedName? Name { get; init; }
		// BNF: <schema character set or path>, written either way round.
		[Spelling] public bool PathFirst { get => _pathFirst.Value; init => _pathFirst = new(value); }
		SqlSpelling<bool> _pathFirst;
		public AuthorizationIdentifier? Authorization { get; init; }
		public CharacterSetName? DefaultCharacterSet { get; init; }
		public PathSpecification? Path { get; init; }
		public SqlList<Statement> Elements { get; init; } = [];
	}

	/// <summary>
	/// BNF: <c>&lt;table definition&gt;</c>. <c>CREATE TABLE t (…)</c>: the table's name, and its columns
	/// and constraints, or the query it is made of.
	/// </summary>
	public sealed partial record CreateTable : Statement
	{
		/// <summary>
		/// <c>GLOBAL TEMPORARY</c> or <c>LOCAL TEMPORARY</c>; null for a persistent table.
		/// </summary>
		public TableScope? Scope { get; init; }

		/// <summary>
		/// The table's name, as written.
		/// </summary>
		public required QualifiedName Name { get; init; }

		/// <summary>
		/// What the table is made of: its column and constraint definitions, a structured type it is of, or
		/// a query.
		/// </summary>
		public required TableContents Contents { get; init; }

		/// <summary>
		/// The standard's <c>WITH SYSTEM VERSIONING</c> was written.
		/// </summary>
		public bool SystemVersioning { get; init; }

		/// <summary>
		/// A temporary table's <c>ON COMMIT PRESERVE ROWS</c> or <c>ON COMMIT DELETE ROWS</c>.
		/// </summary>
		public TableCommitAction? OnCommit { get; init; }
	}

	// BNF: <alter table statement>
	public sealed partial record AlterTable : Statement
	{
		public required QualifiedName Name { get; init; }
		// T-SQL: several actions in one statement; the standard's is a list of one (docs/internal/design/sql-tsql-tree.md, 17).
		public SqlList<AlterTableAction> Actions { get; init; } = [];
	}

	// BNF: <drop schema statement>. T-SQL's drops name a list, say IF EXISTS, and may leave the behavior out (docs/internal/design/sql-tsql-tree.md).
	public sealed partial record DropSchema : Statement { public SqlList<QualifiedName> Names { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }

	// BNF: <drop table statement>
	public sealed partial record DropTable : Statement { public SqlList<QualifiedName> Names { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }

	// BNF: <view definition>
	public sealed partial record CreateView : Statement
	{
		public bool Recursive { get; init; }
		public required QualifiedName Name { get; init; }
		public ViewSpecification? Specification { get; init; }
		public required Query Query { get; init; }
		public CheckOption? CheckOption { get; init; }

		/// <summary>
		/// <c>WITH CHECK OPTION</c> written with neither CASCADED nor LOCAL, which the standard calls CASCADED implicitly:
		/// <see cref="CheckOption"/> is <see cref="Ast.CheckOption.Cascaded"/>. T-SQL, which has neither word, reads the clause as
		/// <see cref="Ast.CheckOption.Unqualified"/> without this flag.
		/// </summary>
		[Spelling] public bool CheckOptionOmitted { get => _checkOptionOmitted.Value; init => _checkOptionOmitted = new(value); }
		SqlSpelling<bool> _checkOptionOmitted;
	}

	// BNF: <drop view statement>
	public sealed partial record DropView : Statement { public SqlList<QualifiedName> Names { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }

	// BNF: <domain definition>, <alter domain statement>, <drop domain statement>
	public sealed record CreateDomain : Statement { public required QualifiedName Name { get; init; } [Spelling] public bool AsKeyword { get => _asKeyword.Value; init => _asKeyword = new(value); } SqlSpelling<bool> _asKeyword; public required DataType Type { get; init; } public Expression? Default { get; init; } public SqlList<Constraint> Constraints { get; init; } = []; public CollationName? Collation { get; init; } }
	public sealed record AlterDomain : Statement { public required QualifiedName Name { get; init; } public required AlterDomainAction Action { get; init; } }
	// PostgreSQL: DROP DOMAIN. Several names, IF EXISTS, and the behavior left out, as DropType reads them; the standard's
	// is one name with its behavior.
	public sealed partial record DropDomain : Statement { public SqlList<QualifiedName> Names { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }

	// BNF: character set/collation/translation/assertion statements
	public sealed record CreateCharacterSet : Statement { public required CharacterSetName Name { get; init; } [Spelling] public bool AsKeyword { get => _asKeyword.Value; init => _asKeyword = new(value); } SqlSpelling<bool> _asKeyword; public required CharacterSetName Source { get; init; } public CollationName? Collation { get; init; } }
	public sealed record DropCharacterSet : Statement { public required CharacterSetName Name { get; init; } }
	public sealed record CreateCollation : Statement { public required CollationName Name { get; init; } public required CharacterSetName CharacterSet { get; init; } public required CollationName Source { get; init; } public PadCharacteristic? Padding { get; init; } }
	// PostgreSQL: DROP COLLATION. Several names, IF EXISTS, and the behavior left out, as DropDomain reads them; the standard's
	// is one name with its behavior.
	public sealed partial record DropCollation : Statement { public SqlList<CollationName> Names { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }
	public sealed record CreateTranslation : Statement { public required QualifiedName Name { get; init; } public required CharacterSetName SourceCharacterSet { get; init; } public required CharacterSetName TargetCharacterSet { get; init; } public required TranslationSource Source { get; init; } }
	public sealed record DropTranslation : Statement { public required QualifiedName Name { get; init; } }
	public sealed record CreateAssertion : Statement { public required QualifiedName Name { get; init; } public required Expression Condition { get; init; } public ConstraintCharacteristics? Characteristics { get; init; } }
	public sealed record DropAssertion : Statement { public required QualifiedName Name { get; init; } public DropBehavior? Behavior { get; init; } }

	// BNF: trigger definition/drop trigger
	public sealed partial record CreateTrigger : Statement
	{
		public required QualifiedName Name { get; init; }
		public required TriggerTime Time { get; init; }
		public required TriggerEvent? Event { get; init; }
		public required QualifiedName? Table { get; init; }
		public SqlList<TransitionReference> Referencing { get; init; } = [];
		public required TriggerAction? Action { get; init; }
	}
	// T-SQL: DROP TRIGGER (Transact-SQL). `On` is the DDL trigger's scope, which the page publishes as
	// `ON { DATABASE | ALL SERVER }` and requires there; null is the DML form, which has no scope.
	public sealed partial record DropTrigger : Statement { public SqlList<QualifiedName> Names { get; init; } = []; public bool IfExists { get; init; } public TriggerScope? On { get; init; } }

	// BNF: user-defined type/cast/ordering/transform statements
	public sealed record CreateType : Statement { public required UserDefinedTypeDefinition Definition { get; init; } }
	public sealed record AlterType : Statement { public required QualifiedName Name { get; init; } public required AlterTypeAction Action { get; init; } }
	public sealed partial record DropType : Statement { public SqlList<QualifiedName> Names { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }
	public sealed record CreateCast : Statement { public required DataType SourceType { get; init; } public required DataType TargetType { get; init; } public required RoutineDesignator Function { get; init; } public bool AsAssignment { get; init; } }
	// PostgreSQL: DROP CAST. IF EXISTS, and the behavior left out; the standard's says its behavior.
	public sealed record DropCast : Statement { public required DataType SourceType { get; init; } public required DataType TargetType { get; init; } public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }
	public sealed record CreateOrdering : Statement { public required QualifiedName TypeName { get; init; } public required OrderingDefinition Ordering { get; init; } }
	public sealed record DropOrdering : Statement { public required QualifiedName TypeName { get; init; } public required DropBehavior Behavior { get; init; } }
	public sealed record CreateTransform : Statement { [Spelling] public bool PluralKeyword { get => _pluralKeyword.Value; init => _pluralKeyword = new(value); } SqlSpelling<bool> _pluralKeyword; public required QualifiedName TypeName { get; init; } public SqlList<TransformGroup> Groups { get; init; } = []; }
	public sealed record AlterTransform : Statement { [Spelling] public bool PluralKeyword { get => _pluralKeyword.Value; init => _pluralKeyword = new(value); } SqlSpelling<bool> _pluralKeyword; public required QualifiedName TypeName { get; init; } public SqlList<TransformAlterGroup> Groups { get; init; } = []; }
	public sealed record DropTransform : Statement { [Spelling] public bool PluralKeyword { get => _pluralKeyword.Value; init => _pluralKeyword = new(value); } SqlSpelling<bool> _pluralKeyword; public required TransformDropTarget Target { get; init; } public required QualifiedName TypeName { get; init; } public required DropBehavior Behavior { get; init; } }

	// BNF: schema routine, alter/drop routine
	public sealed partial record CreateRoutine : Statement { public required RoutineDefinition Definition { get; init; } }
	public sealed record AlterRoutine : Statement { public required RoutineDesignator Routine { get; init; } public SqlList<RoutineCharacteristic> Characteristics { get; init; } = []; public required AlterRoutineBehavior Behavior { get; init; } }
	// T-SQL: DROP PROCEDURE (Transact-SQL). The page publishes `DROP { PROC | PROCEDURE }`, two words for
	// one statement, so which was written is kept beside it or `DROP PROC p` writes back as
	// `DROP PROCEDURE p`.
	public sealed partial record DropRoutine : Statement { public SqlList<RoutineDesignator> Routines { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } [Spelling] public bool Proc { get => _proc.Value; init => _proc = new(value); } SqlSpelling<bool> _proc; }

	// BNF: sequence generator definition/alter/drop
	public sealed record CreateSequence : Statement { public required QualifiedName Name { get; init; } public SqlList<SequenceOption> Options { get; init; } = []; }
	public sealed record AlterSequence : Statement { public required QualifiedName Name { get; init; } public SqlList<SequenceOption> Options { get; init; } = []; }
	public sealed partial record DropSequence : Statement { public SqlList<QualifiedName> Names { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }

	// BNF: GRANT/REVOKE/ROLE
	public sealed record Grant : Statement { public required GrantBody Body { get; init; } }
	public sealed record Revoke : Statement { public required RevokeBody Body { get; init; } }
	public sealed partial record CreateRole : Statement { public required Identifier Name { get; init; } public Grantor? Admin { get; init; } }
	public sealed partial record DropRole : Statement { public SqlList<Identifier> Names { get; init; } = []; public bool IfExists { get; init; } public DropBehavior? Behavior { get; init; } }

	// BNF: cursor/data control statements
	// T-SQL: DECLARE CURSOR (Transact-SQL). The page publishes two forms: the ISO one writes the
	// properties before the word CURSOR, the extended one after it, and `Extended` says which was
	// written. With no property written at all the two forms print the same, so the flag only decides
	// anything once one was.
	public sealed record DeclareCursor : Statement { public required CursorReference Cursor { get; init; } public required CursorProperties Properties { get; init; } public required CursorSource SourceValue { get; init; } [Spelling] public bool Extended { get => _extended.Value; init => _extended = new(value); } SqlSpelling<bool> _extended; }
	public sealed record OpenCursor : Statement { public required CursorReference Cursor { get; init; } public DynamicArguments? Using { get; init; } }
	// BNF: <fetch statement>, <dynamic fetch statement>: targets, or `INTO [SQL] DESCRIPTOR d`, and whether FROM was written.
	public sealed partial record FetchCursor : Statement { public FetchOrientation? Orientation { get; init; } [Spelling] public bool FromKeyword { get => _fromKeyword.Value; init => _fromKeyword = new(value); } SqlSpelling<bool> _fromKeyword; public required CursorReference Cursor { get; init; } public DynamicArguments? Into { get; init; } }
	public sealed record CloseCursor : Statement { public required CursorReference Cursor { get; init; } }
	public sealed record AllocateCursor : Statement { public required CursorReference Cursor { get; init; } [Spelling] public bool CursorKeyword { get => _cursorKeyword.Value; init => _cursorKeyword = new(value); } SqlSpelling<bool> _cursorKeyword; public CursorProperties? Properties { get; init; } public required CursorAllocationSource SourceValue { get; init; } }

	// BNF: <temporary table declaration>.
	public sealed partial record DeclareLocalTemporaryTable : Statement
	{
		public required QualifiedName Name { get; init; }
		public SqlList<TableElement> Elements { get; init; } = [];
		public TableCommitAction? OnCommit { get; init; }

		/// <summary>
		/// Written with no ON COMMIT: <see cref="OnCommit"/> is <see cref="TableCommitAction.Delete"/>, which the standard calls
		/// implicit.
		/// </summary>
		[Spelling] public bool OnCommitOmitted { get => _onCommitOmitted.Value; init => _onCommitOmitted = new(value); }
		SqlSpelling<bool> _onCommitOmitted;
	}

	// BNF: <get diagnostics statement>.
	public sealed record GetDiagnostics : Statement { public required DiagnosticsInformation Information { get; init; } }

	public sealed record FreeLocator : Statement { public SqlList<Expression> Locators { get; init; } = []; }
	public sealed record HoldLocator : Statement { public SqlList<Expression> Locators { get; init; } = []; }
	public sealed record Call : Statement { public required Expression.Invocation Invocation { get; init; } }
	public sealed record Return : Statement { public Expression? Value { get; init; } public bool NullKeyword { get; init; } }

	// BNF: transaction statements
	public sealed partial record StartTransaction : Statement { public SqlList<TransactionMode> Modes { get; init; } = []; }
	// T-SQL: SET TRANSACTION ISOLATION LEVEL (Transact-SQL). `Tran` is the word written where the page
	// publishes `TRAN` for `TRANSACTION`.
	public sealed partial record SetTransaction : Statement { public bool Local { get; init; } public SqlList<TransactionMode> Modes { get; init; } = []; [Spelling] public bool Tran { get => _tran.Value; init => _tran = new(value); } SqlSpelling<bool> _tran; }
	public sealed record SetConstraints : Statement { public ConstraintTarget Target { get; init; } = new ConstraintTarget.All(); public required ConstraintTiming Timing { get; init; } }
	public sealed record Savepoint : Statement { public required Identifier Name { get; init; } }
	public sealed partial record ReleaseSavepoint : Statement { public required Identifier Name { get; init; } }
	// T-SQL: COMMIT TRANSACTION, COMMIT WORK (Transact-SQL). `Keyword` is the word after COMMIT, which the
	// page makes optional — `COMMIT` and `COMMIT TRANSACTION` are both text and are not the same text — so
	// null is no word and each value is one. A flag for the word beside a flag for its spelling would have
	// had a state no text says: TRAN written and no keyword. `Name` is the transaction a commit may name,
	// and
	// `DelayedDurability` its `WITH (DELAYED_DURABILITY = { OFF | ON })`; null is no WITH at all.
	public sealed partial record Commit : Statement { [Spelling] public bool Work { get => _work.Value; init => _work = new(value); } SqlSpelling<bool> _work; public ChainMode? Chain { get; init; } [Spelling] public TransactionKeyword? Keyword { get => _keyword.Value; init => _keyword = new(value); } SqlSpelling<TransactionKeyword?> _keyword; public TransactionName? Name { get; init; } public bool? DelayedDurability { get; init; } }
	// T-SQL: ROLLBACK TRANSACTION, ROLLBACK WORK (Transact-SQL). `Keyword` is as Commit's. `Name` is what
	// T-SQL writes after `ROLLBACK TRAN`, which its page says may be a transaction or a savepoint and
	// which the syntax cannot tell apart; `ToSavepoint` is the standard's `TO SAVEPOINT s`, a different
	// construct that knows what it names. At most one of the two is set — the writer refuses a node with
	// both, and `SqlWriterCoverageTests` holds each grammar to the one it may use.
	public sealed partial record Rollback : Statement { [Spelling] public bool Work { get => _work.Value; init => _work = new(value); } SqlSpelling<bool> _work; public ChainMode? Chain { get; init; } public Identifier? ToSavepoint { get; init; } [Spelling] public TransactionKeyword? Keyword { get => _keyword.Value; init => _keyword = new(value); } SqlSpelling<TransactionKeyword?> _keyword; public TransactionName? Name { get; init; } }

	// BNF: connection/session statements
	public sealed record Connect : Statement { public required ConnectionTarget Target { get; init; } }
	public sealed record SetConnection : Statement { public required ConnectionObject Connection { get; init; } }
	public sealed record Disconnect : Statement { public required DisconnectObject Object { get; init; } }
	public sealed partial record SetSessionAuthorization : Statement { public required Expression Value { get; init; } }
	public sealed partial record SetRole : Statement { public Expression? Value { get; init; } public bool None { get; init; } }
	public sealed partial record SetTimeZone : Statement { public Expression? Value { get; init; } public bool Local { get; init; } }
	public sealed record SetCatalog : Statement { public required Expression Value { get; init; } }
	public sealed partial record SetSchema : Statement { public required Expression Value { get; init; } }
	// PostgreSQL: SET. `SET NAMES` alone, with no encoding after it, leaves the value null.
	public sealed partial record SetNames : Statement { public Expression? Value { get; init; } }
	public sealed record SetPath : Statement { public required Expression Value { get; init; } }
	public sealed record SetTransformGroup : Statement { public required TransformGroupCharacteristic Value { get; init; } }
	public sealed record SetCollation : Statement { public bool NoCollation { get; init; } public Expression? Value { get; init; } public SqlList<CharacterSetName> ForCharacterSets { get; init; } = []; }
	// BNF: <session characteristic list>: one list of modes per `TRANSACTION ...` written.
	public sealed partial record SetSessionCharacteristics : Statement { public SqlList<SqlList<TransactionMode>> Characteristics { get; init; } = []; }

	// BNF: diagnostics/descriptor/dynamic SQL
	public sealed record AllocateDescriptor : Statement { [Spelling] public bool SqlKeyword { get => _sqlKeyword.Value; init => _sqlKeyword = new(value); } SqlSpelling<bool> _sqlKeyword; public required DescriptorReference Descriptor { get; init; } public Expression? Max { get; init; } }
	public sealed record DeallocateDescriptor : Statement { [Spelling] public bool SqlKeyword { get => _sqlKeyword.Value; init => _sqlKeyword = new(value); } SqlSpelling<bool> _sqlKeyword; public required DescriptorReference Descriptor { get; init; } }
	public sealed record GetDescriptor : Statement { [Spelling] public bool SqlKeyword { get => _sqlKeyword.Value; init => _sqlKeyword = new(value); } SqlSpelling<bool> _sqlKeyword; public required DescriptorReference Descriptor { get; init; } public required DescriptorGet Body { get; init; } }
	public sealed record SetDescriptor : Statement { [Spelling] public bool SqlKeyword { get => _sqlKeyword.Value; init => _sqlKeyword = new(value); } SqlSpelling<bool> _sqlKeyword; public required DescriptorReference Descriptor { get; init; } public required DescriptorSet Body { get; init; } }
	public sealed record CopyDescriptor : Statement { public required DescriptorCopy Body { get; init; } }
	public sealed record Prepare : Statement { public required StatementReference Statement { get; init; } public Expression? Attributes { get; init; } public required Expression Sql { get; init; } }
	public sealed partial record DeallocatePrepare : Statement { public required StatementReference Statement { get; init; } }
	public sealed record Describe : Statement { public required DescribeBody Body { get; init; } }
	public sealed record Execute : Statement { public required StatementReference Statement { get; init; } public DynamicArguments? Result { get; init; } public DynamicArguments? Parameters { get; init; } }
	public sealed record ExecuteImmediate : Statement { public required Expression Sql { get; init; } }
	public sealed record PipeRow : Statement { public required DescriptorReference Descriptor { get; init; } }

	// BNF: embedded WHENEVER and implementation-defined preparable statement escape hatch
	public sealed record Whenever : Statement { public required SqlCondition Condition { get; init; } public required ConditionAction Action { get; init; } }
	public sealed record Extension : Statement { public required string Dialect { get; init; } public required string Kind { get; init; } public SqlList<ISqlNode> Parts { get; init; } = []; }
}

/// <summary>
/// BNF: <c>&lt;query expression&gt;</c>, <c>&lt;query expression body&gt;</c>, <c>&lt;query term&gt;</c>,
/// <c>&lt;query primary&gt;</c>. A query, wherever one stands: a SELECT statement's, a subquery's, a
/// derived table's, a common table expression's, a view's, an INSERT's source.
/// </summary>
/// <remarks>
/// <para>
/// <b>Set operations are a list on the query they follow.</b> <c>A UNION B EXCEPT C</c> is
/// <c>A</c> with <c>[UNION B, EXCEPT C]</c> in <see cref="SetOperations"/>, read as a left fold:
/// <c>(A UNION B) EXCEPT C</c>. What binds tighter is an operand with a list of its own and no
/// brackets: <c>A UNION B INTERSECT C</c> is <c>A [UNION B [INTERSECT C]]</c>, and
/// <c>A INTERSECT B UNION C</c> is the flat <c>A [INTERSECT B, UNION C]</c>.
/// </para>
/// <para>
/// <b>Which clauses are whose.</b> A query's <see cref="With"/>, <see cref="OrderBy"/>,
/// <see cref="Limit"/>, <see cref="For"/> and <see cref="Locking"/> apply to its whole result — the
/// query followed by its <see cref="SetOperations"/> — and are written before the first operand
/// (<c>WITH</c>) or after the last (the rest). The specification's members of a
/// <see cref="Select"/> (<c>TOP</c>, the columns, <c>FROM</c>, <c>WHERE</c> and the rest) are the
/// first operand's. So <c>SELECT a FROM t UNION SELECT b FROM u ORDER BY 1</c> sorts the union, and
/// <c>(SELECT a FROM t ORDER BY a) UNION …</c> keeps its own ORDER BY inside a
/// <see cref="Parenthesized"/>. Two consequences: T-SQL's <c>INTO</c> is written in the first operand
/// but receives the whole result's rows; and adding set operations to a query that has an ORDER BY or
/// a limit makes them the compound's — <see cref="Combine"/> brackets the query first to keep them its
/// own.
/// </para>
/// <para>
/// <b>Brackets are a node.</b> A pair written around a query is a <see cref="Parenthesized"/>; the
/// brackets a subquery, a derived table or <c>IN (…)</c> needs are that construct's own and are not
/// one — only a second pair, <c>x IN ((SELECT 1))</c>, is.
/// </para>
/// </remarks>
public abstract partial record Query : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	// The family is closed: Select and Parenthesized are every query there is.
	private protected Query()
	{
	}

	/// <summary>
	/// <c>WITH …</c>, written before the first operand. Of the whole result: the query and its
	/// <see cref="SetOperations"/>.
	/// </summary>
	/// <remarks>
	/// Only on the outermost query of a query expression — a statement's, a subquery's, a common table
	/// expression's, a view's, an INSERT's source. The brackets of a <see cref="Parenthesized"/> and the
	/// operand of a set operation take none, and the writer refuses a tree that has one there.
	/// </remarks>
	public WithClause? With { get; init; }

	/// <summary>
	/// The operations after this query, in text order, each with its operand: a left fold. Empty on a
	/// query with no set operator.
	/// </summary>
	[WalkedLast] public SqlList<SetOperation> SetOperations { get; init; } = [];

	/// <summary>
	/// <c>ORDER BY …</c>. Of the whole result: where <see cref="SetOperations"/> is not empty it sorts
	/// the compound, not the first operand. An operand's own ORDER BY stands inside a
	/// <see cref="Parenthesized"/>.
	/// </summary>
	[WalkedLast] public OrderByClause? OrderBy { get; init; }

	/// <summary>
	/// <c>OFFSET … FETCH …</c>. Of the whole result: where <see cref="SetOperations"/> is not empty it
	/// limits the compound, not the first operand.
	/// </summary>
	[WalkedLast] public Limit? Limit { get; init; }

	/// <summary>
	/// T-SQL: FOR Clause. <c>FOR XML</c>, <c>FOR JSON</c>, <c>FOR BROWSE</c>. Of the whole result, as
	/// <see cref="OrderBy"/> is.
	/// </summary>
	[WalkedLast] public ForClause? For { get; init; }

	/// <summary>
	/// <c>FOR UPDATE [OF …]</c>, <c>FOR READ ONLY</c> and the other locking clauses. Of the whole
	/// result, as <see cref="OrderBy"/> is.
	/// </summary>
	[WalkedLast] public SqlList<LockingClause> Locking { get; init; } = [];

	/// <summary>
	/// BNF: <c>&lt;query specification&gt;</c>, <c>&lt;table value constructor&gt;</c>,
	/// <c>&lt;explicit table&gt;</c>. One <c>SELECT … FROM …</c>, a <c>VALUES</c> list, or
	/// <c>TABLE t</c>, which is <c>SELECT * FROM t</c> with <see cref="Table"/> set.
	/// </summary>
	/// <remarks>
	/// Its members are the first operand's where the query has set operations; the clauses on
	/// <see cref="Query"/> are the whole result's.
	/// </remarks>
	public sealed partial record Select : Query
	{
		/// <summary>T-SQL: TOP. Of this operand alone, not of the whole result.</summary>
		public TopClause? Top { get; init; }

		/// <summary>
		/// <c>DISTINCT</c> or <c>ALL</c> after <c>SELECT</c>; ALL where neither was written (<see cref="QuantifierOmitted"/>),
		/// null in a query of <see cref="Values"/> or <see cref="Table"/>, which has none.
		/// </summary>
		public SetQuantifier? Quantifier { get; init; }

		/// <summary>
		/// A select list written with neither ALL nor DISTINCT: <see cref="Quantifier"/> is <see cref="SetQuantifier.All"/>,
		/// which the reference of every dialect names the default (the standard's by saying what a query is where DISTINCT is
		/// not specified).
		/// </summary>
		[Spelling] public bool QuantifierOmitted { get => _quantifierOmitted.Value; init => _quantifierOmitted = new(value); }
		SqlSpelling<bool> _quantifierOmitted;

		/// <summary>
		/// The select list: expressions with optional aliases, and wildcards (<c>*</c>, <c>t.*</c>); a
		/// wildcard entry stands for several result columns.
		/// </summary>
		public SqlList<SelectColumn> Columns { get; init; } = [];

		/// <summary>
		/// <c>VALUES (1), (2)</c>: the rows, written out. A query with rows has no columns, FROM or the
		/// clauses that go with them.
		/// </summary>
		public SqlList<RowValue> Values { get; init; } = [];

		/// <summary>
		/// <c>TABLE t</c> was written for <c>SELECT * FROM t</c>. Written so while the query is exactly
		/// that; a query changed into anything else is written in full.
		/// </summary>
		[Spelling] public bool Table { get => _table.Value; init => _table = new(value); }
		SqlSpelling<bool> _table;

		/// <summary>
		/// <c>INTO …</c>. In T-SQL it is written in the first operand and receives the whole result's
		/// rows.
		/// </summary>
		public IntoClause? Into { get; init; }

		/// <summary>
		/// The <c>FROM</c> clause; null where none was written (<c>SELECT 1</c>).
		/// </summary>
		public FromClause? From { get; init; }

		/// <summary>
		/// The <c>WHERE</c> condition; null where none was written.
		/// </summary>
		public Expression? Where { get; init; }

		/// <summary>
		/// The <c>GROUP BY</c> clause; null where none was written.
		/// </summary>
		public GroupByClause? GroupBy { get; init; }

		/// <summary>
		/// The <c>HAVING</c> condition; null where none was written.
		/// </summary>
		public Expression? Having { get; init; }

		/// <summary>
		/// The <c>WINDOW</c> clause, the windows named for this operand's <c>OVER</c>s.
		/// </summary>
		public WindowClause? Window { get; init; }
	}

	/// <summary>
	/// A pair of brackets written around a query: <c>(SELECT a FROM t ORDER BY a) UNION …</c>,
	/// <c>((SELECT 1))</c>. What is inside is <see cref="Query"/>, with its own clauses; this node's
	/// members are outside the brackets.
	/// </summary>
	public sealed record Parenthesized(Query Query) : Query;

	/// <summary>
	/// The query specifications, <c>VALUES</c> lists and explicit tables this query combines, in text
	/// order: itself or what its brackets hold, then the operand of every set operation, through every
	/// level of nesting. Not the queries of subqueries inside them.
	/// </summary>
	public IEnumerable<Select> Operands()
	{
		var pending = new Stack<Query>();

		pending.Push(this);

		while (pending.Count > 0)
		{
			var query = pending.Pop();

			for (var at = query.SetOperations.Count - 1; at >= 0; at--)
				pending.Push(query.SetOperations[at].Query);

			if (query is Parenthesized parenthesized)
				pending.Push(parenthesized.Query);
			else
				yield return (Select)query;
		}
	}

	/// <summary>
	/// This query followed by one more set operation. Where it has an ORDER BY, a limit, a FOR or a
	/// locking clause, which would then be the compound's, it is bracketed first so that they stay its
	/// own.
	/// </summary>
	/// <remarks>
	/// A query with a WITH is refused. Its WITH would be the whole result's, and a table it names would
	/// then capture the same name in the added operand: <c>WITH q AS (TABLE a) TABLE q</c> combined with
	/// <c>UNION ALL TABLE q</c> would read the CTE twice rather than the table <c>q</c> once. Where the
	/// WITH is meant to be shared, combine the query without it and put it on the result:
	/// <c>(left with { With = null }).Combine(operation) with { With = left.With }</c>.
	/// </remarks>
	/// <exception cref="ArgumentException">This query has a WITH.</exception>
	public Query Combine(SetOperation operation)
	{
		if (operation is null)
			throw new ArgumentNullException(nameof(operation));

		if (With is not null)
			throw new ArgumentException(
				"The query has a WITH, which would become the combined result's and could capture a name in the added operand. "
				+ "Combine the query without it and put it on the result explicitly: (left with { With = null }).Combine(operation) with { With = left.With }.",
				nameof(operation));

		if (OrderBy is not null || Limit is not null || For is not null || Locking.Count > 0)
			return new Parenthesized(this) { SetOperations = [operation] };

		return this with { SetOperations = SetOperations.Appended(operation) };
	}
}

/// <summary>BNF: <c>&lt;select list&gt;</c>, <c>&lt;select sublist&gt;</c>, <c>&lt;derived column&gt;</c>, <c>&lt;qualified asterisk&gt;</c>, <c>&lt;all fields reference&gt;</c>.</summary>
public abstract partial record SelectColumn : ISqlNode, ISqlLocatable
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected SelectColumn()
	{
	}

	// The T-SQL reader builds the items of a select list in its actions, as it builds values, and tells each where it
	// was written; the span is everybody's only where the reading was asked for locations (SqlLocation.Told).
	void ISqlLocatable.Locate(int at, int length, int gapStart)
	{
		_location = SqlLocation.Told(at, length);
	}

	public sealed record All : SelectColumn;
	public sealed partial record ExpressionItem(Expression Expression, Identifier? Alias = null, bool AsKeyword = false) : SelectColumn
	{
		[Spelling] public bool AsKeyword { get => _asKeyword.Value; init => _asKeyword = new(value); }
		SqlSpelling<bool> _asKeyword = new(AsKeyword);
	}
	public sealed record QualifiedAll(Expression Qualifier, SqlList<Identifier>? RenamedFields = null) : SelectColumn;
}

public enum SetQuantifier { All, Distinct }

/// <summary>
/// The six set operations. <c>ALL</c> changes the result — a bag rather than a set — so each kind with
/// it is an operation of its own; a <c>DISTINCT</c> written out changes nothing, and is
/// <see cref="SetOperation.Distinct"/>.
/// </summary>
public enum SetOperator { Union, UnionAll, Intersect, IntersectAll, Except, ExceptAll }

/// <summary>
/// BNF: the <c>UNION</c>, <c>EXCEPT</c> and <c>INTERSECT</c> of <c>&lt;query expression body&gt;</c> and
/// <c>&lt;query term&gt;</c>. One operation of a query's <see cref="Query.SetOperations"/> and the
/// operand after it.
/// </summary>
public sealed record SetOperation(SetOperator Operator, Query Query) : ISqlNode
{
	SqlLocation _location;
	Type EqualityContract => SqlLocation.Guard(GetType());
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	/// <summary><c>UNION DISTINCT</c> was written for <c>UNION</c>. Only with a kind without <c>ALL</c>.</summary>
	[Spelling] public bool Distinct { get => _distinct.Value; init => _distinct = new(value); }
	SqlSpelling<bool> _distinct;
	public CorrespondingClause? Corresponding { get; init; }
}

public sealed partial record WithClause(bool Recursive, SqlList<CommonTableExpression> Items) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record CommonTableExpression(Identifier Name, SqlList<Identifier> Columns, Query Query, SearchClause? Search = null, CycleClause? Cycle = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	/// <summary>PostgreSQL: WITH Queries. <c>AS MATERIALIZED</c> (true), <c>AS NOT MATERIALIZED</c> (false); null where neither was written.</summary>
	public bool? Materialized { get; init; }
}

// BNF: <search clause>, <recursive search order>, <sequence column>.
public sealed record SearchClause(SearchOrder Order, SqlList<Identifier> Columns, Identifier SequenceColumn) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum SearchOrder { DepthFirst, BreadthFirst }

// BNF: <cycle clause>, <cycle column list>, <cycle mark column>, <cycle mark option>, <path column>.
public sealed record CycleClause(SqlList<Identifier> Columns, Identifier MarkColumn, Expression? MarkValue, Expression? NonCycleMarkValue, Identifier PathColumn) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record FromClause(SqlList<TableSource> Sources) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record IntoClause(SqlList<Expression> Targets) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed partial record GroupByClause(SetQuantifier? Quantifier, SqlList<GroupingElement> Items) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record WindowClause(SqlList<WindowDefinition> Windows) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record OrderByClause(SqlList<SortItem> Items) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

/// <summary>
/// BNF: <c>&lt;result offset clause&gt;</c>, <c>&lt;fetch first clause&gt;</c>. How many rows a query
/// skips and how many it returns, however the dialect spells it.
/// </summary>
/// <remarks>
/// <c>FETCH</c> is written where <see cref="Count"/> or <see cref="FetchRowWord"/> is set, <c>OFFSET</c>
/// where <see cref="Offset"/> is.
/// </remarks>
public sealed record Limit : ISqlNode
{
	SqlLocation _location;
	Type EqualityContract => SqlLocation.Guard(GetType());
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	/// <summary>The rows skipped, <c>OFFSET m ROWS</c>; null where no OFFSET was written.</summary>
	public Expression? Offset { get; init; }

	/// <summary>The rows returned, <c>FETCH FIRST n ROWS ONLY</c>; null where none was written, as in <c>FETCH FIRST ROW ONLY</c>.</summary>
	public Expression? Count
	{
		get => _count;
		init
		{
			_count = value;
			_oneImplied = value is null && _fetchRowWord.Value is not null;
		}
	}

	Expression? _count;

	// A FETCH written with no count, `FETCH FIRST ROW ONLY`, which returns one row where a limit with neither a count
	// nor a FETCH returns them all. The record compares it, though which word FETCH was written with it does not.
	bool _oneImplied;

	/// <summary><c>FETCH FIRST n PERCENT ROWS ONLY</c>.</summary>
	public bool Percent { get; init; }

	/// <summary><c>WITH TIES</c> rather than <c>ONLY</c>.</summary>
	public bool WithTies { get; init; }

	/// <summary><c>OFFSET m ROW</c> or <c>ROWS</c>; null where no OFFSET was written.</summary>
	[Spelling] public RowWord? OffsetRowWord { get => _offsetRowWord.Value; init => _offsetRowWord = new(value); }
	SqlSpelling<RowWord?> _offsetRowWord;

	/// <summary><c>FETCH … ROW</c> or <c>ROWS</c>; null where no FETCH was written.</summary>
	/// <remarks>
	/// Which word was written is a spelling; whether one was, where no <see cref="Count"/> was, is not: <c>FETCH FIRST
	/// ROW ONLY</c> returns one row, and a limit with neither returns them all, so the record compares that apart from
	/// the word.
	/// </remarks>
	[Spelling] public RowWord? FetchRowWord
	{
		get => _fetchRowWord.Value;
		init
		{
			_fetchRowWord = new(value);
			_oneImplied = value is not null && _count is null;
		}
	}

	SqlSpelling<RowWord?> _fetchRowWord;

	/// <summary><c>FETCH FIRST</c> or <c>FETCH NEXT</c>.</summary>
	[Spelling] public FetchPosition Position { get => _position.Value; init => _position = new(value); }
	SqlSpelling<FetchPosition> _position;

	/// <summary>PostgreSQL: LIMIT and OFFSET. <c>LIMIT n</c> rather than <c>FETCH FIRST n ROWS ONLY</c>; the count is <see cref="Count"/>, or <see cref="LimitAll"/>.</summary>
	[Spelling] public bool LimitKeyword { get => _limitKeyword.Value; init => _limitKeyword = new(value); }
	SqlSpelling<bool> _limitKeyword;

	/// <summary>PostgreSQL: LIMIT and OFFSET. <c>LIMIT ALL</c>, which limits nothing and says so; <see cref="Count"/> is null.</summary>
	[Spelling] public bool LimitAll { get => _limitAll.Value; init => _limitAll = new(value); }
	SqlSpelling<bool> _limitAll;

	/// <summary>PostgreSQL: LIMIT and OFFSET. The OFFSET written after the LIMIT or FETCH, <c>LIMIT 10 OFFSET 5</c>; the standard writes OFFSET first.</summary>
	[Spelling] public bool OffsetAfter { get => _offsetAfter.Value; init => _offsetAfter = new(value); }
	SqlSpelling<bool> _offsetAfter;

	/// <summary>
	/// PostgreSQL: SELECT. <c>FETCH FIRST ROW ONLY</c>, the count left out, which the page says defaults to 1: <see cref="Count"/>
	/// is the number 1, which was not written and has no span.
	/// </summary>
	[Spelling] public bool CountOmitted { get => _countOmitted.Value; init => _countOmitted = new(value); }
	SqlSpelling<bool> _countOmitted;
}
public enum RowWord { Row, Rows }
public enum FetchPosition { First, Next }

/// <summary>
/// BNF: <c>&lt;updatability clause&gt;</c> of a <c>&lt;cursor specification&gt;</c>, and the row locks
/// other dialects write in its place. One of a query's <see cref="Query.Locking"/>: <c>FOR UPDATE OF a</c>.
/// </summary>
/// <param name="Of">The tables named after <c>OF</c>: names of one part in the standard, qualified names in PostgreSQL, which reads <c>FOR UPDATE OF s.t</c> and refuses it later.</param>
public sealed record LockingClause(LockingMode Mode, SqlList<QualifiedName> Of) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	/// <summary>PostgreSQL: The Locking Clause. <c>NOWAIT</c> or <c>SKIP LOCKED</c>; null where neither was written.</summary>
	public LockWait? Wait { get; init; }
}
public enum LockingMode { ReadOnly, Update, NoKeyUpdate, Share, KeyShare }
/// <summary>PostgreSQL: The Locking Clause. What a locking clause does about a row another transaction holds.</summary>
public enum LockWait { NoWait, SkipLocked }
public sealed record CorrespondingClause(bool By, SqlList<Identifier> Columns) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record SortItem(Expression Key, SortDirection? Direction = null, NullOrdering? NullOrdering = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	/// <summary>
	/// Written with neither ASC nor DESC, where the reference of the dialect that read it names ascending the default for
	/// that place: <see cref="Direction"/> is <see cref="SortDirection.Asc"/>. False where a word was written, and where
	/// none was and that reference names no direction there, which leaves <see cref="Direction"/> null.
	/// </summary>
	[Spelling] public bool DirectionOmitted { get => _directionOmitted.Value; init => _directionOmitted = new(value); }
	SqlSpelling<bool> _directionOmitted;
}
public enum SortDirection { Asc, Desc }
public enum NullOrdering { First, Last }

/// <summary>
/// A table source: what a <c>FROM</c> lists and a statement changes. One of the records nested in this
/// one — a table by name (<see cref="Named"/>), a derived table (<see cref="Subquery"/>), a
/// <see cref="Join"/> of two others, a table-valued function, and the rest.
/// </summary>
/// <remarks>
/// BNF: <c>&lt;table reference&gt;</c>, <c>&lt;table factor&gt;</c>, <c>&lt;table primary&gt;</c>,
/// <c>&lt;joined table&gt;</c>, and the derived, collection, function and JSON tables.
/// </remarks>
public abstract partial record TableSource : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected TableSource()
	{
	}

	/// <summary>
	/// BNF: <c>&lt;table factor&gt;</c>'s <c>&lt;sample clause&gt;</c>, <c>TABLESAMPLE …</c>, which may follow
	/// any table primary.
	/// </summary>
	public SampleClause? Sample { get; init; }

	/// <summary>
	/// A table or view by its name: <c>dbo.t AS x</c>.
	/// </summary>
	/// <param name="Name">The name, as written.</param>
	public sealed partial record Named(QualifiedName Name) : TableSource
	{
		/// <summary>
		/// <c>FOR SYSTEM_TIME …</c>: the rows of a system-versioned table at a time or over a span.
		/// </summary>
		public SystemTimeSpecification? SystemTime { get; init; }

		/// <summary>
		/// The name the table is given after it.
		/// </summary>
		public Alias? Alias { get; init; }

		/// <summary>
		/// The standard's <c>ONLY (t)</c>: the table without its subtables.
		/// </summary>
		public bool Only { get; init; }
	}

	/// <summary>
	/// A derived table: a query in brackets, <c>(SELECT …) AS d</c>.
	/// </summary>
	/// <param name="Query">The query inside the brackets.</param>
	public sealed partial record Subquery(Query Query) : TableSource
	{
		/// <summary>
		/// <c>LATERAL</c> was written: the query may name the table sources before it.
		/// </summary>
		public bool Lateral { get; init; }

		/// <summary>
		/// The name the derived table is given, and its columns' names where they are listed.
		/// </summary>
		public Alias? Alias { get; init; }
	}

	/// <summary>
	/// Two table sources joined: <c>t JOIN u ON …</c>, <c>t CROSS JOIN u</c>, <c>t CROSS APPLY f(t.a)</c>.
	/// </summary>
	public sealed partial record Join : TableSource
	{
		/// <summary>
		/// The table source before the join's words.
		/// </summary>
		public required TableSource Left { get; init; }

		/// <summary>
		/// The table source after them.
		/// </summary>
		public required TableSource Right { get; init; }

		/// <summary>
		/// BNF: <c>&lt;join type&gt;</c>. Null where a bare <c>JOIN</c> was written, which is not the same
		/// text as <c>INNER JOIN</c>.
		/// </summary>
		public JoinKind? Kind { get; init; }

		/// <summary>
		/// <c>NATURAL</c> was written.
		/// </summary>
		public bool Natural { get; init; }

		/// <summary>
		/// <c>OUTER</c> was written after <c>LEFT</c>, <c>RIGHT</c> or <c>FULL</c>.
		/// </summary>
		[Spelling] public bool OuterKeyword { get => _outerKeyword.Value; init => _outerKeyword = new(value); }
		SqlSpelling<bool> _outerKeyword;

		// BNF: <partitioned join table>'s <join column list> on either side, `t PARTITION BY (a) LEFT JOIN u`.
		public SqlList<Expression>? LeftPartition { get; init; }
		public SqlList<Expression>? RightPartition { get; init; }

		/// <summary>
		/// The <c>ON</c> condition or the <c>USING</c> columns; null for a join that takes neither.
		/// </summary>
		public JoinSpecification? Specification { get; init; }

		// T-SQL: Join hints (Transact-SQL). How the engine is told to perform the join.
		public JoinHint? Hint { get; init; }
	}

	public sealed partial record Unnest(SqlList<Expression> Expressions, bool WithOrdinality, Alias? Alias) : TableSource;
	public sealed partial record Function(Expression.Invocation Invocation, Alias? Alias = null) : TableSource;

	// BNF: <table function derived table>, `TABLE (f (a))`.
	public sealed record TableFunction(Expression Value, Alias? Alias = null) : TableSource;

	// BNF: <row pattern recognition clause> after a table primary, `t MATCH_RECOGNIZE (…) AS m`.
	public sealed record RowPatternRecognition(TableSource Source, RowPatternClause Clause, Alias? Alias = null) : TableSource;
	public sealed record JsonTable(JsonTableDefinition Definition, Alias? Alias = null) : TableSource;
	// T-SQL: INSERT (Transact-SQL). Option null is T-SQL's form, `(MERGE … OUTPUT …) AS c`, where the statement's OUTPUT is the rows.
	public sealed record DataChange(ResultOption? Option, Statement Change, Alias? Alias = null) : TableSource;
	public sealed partial record Parenthesized(TableSource Source) : TableSource;
	public sealed record Extension(string Dialect, string Kind, SqlList<ISqlNode> Parts) : TableSource;
}

// T-SQL: FROM plus JOIN, APPLY, PIVOT, UNPIVOT (Transact-SQL). `CrossApply` and `OuterApply` join a
// table source to one computed from each of its rows, which no standard join does.
// SQL-92: §7.5 <joined table>, `Union`, `t UNION JOIN u`; removed in SQL:2003.
public enum JoinKind { Cross, Inner, Left, Right, Full, CrossApply, OuterApply, Union }
public abstract record JoinSpecification : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected JoinSpecification()
	{
	}

	public sealed record On(Expression Condition) : JoinSpecification;
	public sealed record Using(SqlList<Identifier> Columns, Identifier? Correlation = null) : JoinSpecification;
}
public sealed record Alias(Identifier Name, SqlList<Identifier>? Columns = null, bool AsKeyword = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool AsKeyword { get => _asKeyword.Value; init => _asKeyword = new(value); } SqlSpelling<bool> _asKeyword = new(AsKeyword);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed partial record SampleClause(SampleMethod Method, Expression Percentage, Expression? Repeat = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum SampleMethod { Bernoulli, System }
public enum ResultOption { Final, New, Old }

/// <summary>
/// A value or a condition: one of the records nested in this one — a column or variable by name
/// (<see cref="Reference"/>), a literal, an operator over others (<see cref="Unary"/>,
/// <see cref="Binary"/>), a function call, a subquery, a predicate. What <c>ParseExpression</c> and
/// <c>ParseSearchCondition</c> return.
/// </summary>
/// <remarks>
/// BNF: <c>&lt;value expression&gt;</c> and its numeric, string, datetime, interval, boolean, predicate and
/// value-primary subgrammars. A search condition is an expression too: <c>WHERE</c> holds one.
/// </remarks>
public abstract partial record Expression : ISqlNode, ISqlLocatable
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected Expression()
	{
	}

	// The T-SQL reader builds values of this tree in its actions and tells each where it was written, as it told the
	// records it built before; the span is everybody's only where the reading was asked for locations (SqlLocation.Told).
	void ISqlLocatable.Locate(int at, int length, int gapStart)
	{
		_location = SqlLocation.Told(at, length);
	}

	/// <summary>Where a reading said the value was written, whether the reading published locations or not.</summary>
	internal SqlSpan Read => _location.Read;

	/// <summary>
	/// A name standing for a value: a column, <c>a</c> or <c>t.a</c>.
	/// </summary>
	/// <param name="Name">The name, as written, with every part.</param>
	public sealed record Reference(QualifiedName Name) : Expression;

	// BNF: <host parameter specification>, <embedded variable specification>, <dynamic parameter specification>.
	public sealed record Parameter(ParameterKind Kind, Identifier? Name = null) : Expression
	{
		// BNF: <indicator parameter>, <indicator variable> — `:a INDICATOR :i` or `:a :i`.
		public Identifier? Indicator { get; init; }
		[Spelling] public bool IndicatorKeyword { get => _indicatorKeyword.Value; init => _indicatorKeyword = new(value); }
		SqlSpelling<bool> _indicatorKeyword;

		/// <summary>PostgreSQL: Positional Parameters. The number of <c>$1</c>, where the parameter is <see cref="ParameterKind.Positional"/>.</summary>
		public int? Ordinal { get; init; }
	}

	// BNF: <general value specification>'s key words, <datetime value function>. Precision is `CURRENT_TIME (3)`'s.
	public sealed record Current(CurrentValue Kind, QualifiedName? TypeName = null, Expression? Precision = null) : Expression;

	/// <summary>
	/// An operator before its operand: <c>-x</c>, <c>NOT p</c>.
	/// </summary>
	/// <param name="Operator">The operator.</param>
	/// <param name="Operand">What it applies to.</param>
	public sealed record Unary(UnaryOperator Operator, Expression Operand) : Expression;

	/// <summary>
	/// An operator between two operands: <c>a + b</c>, <c>a || b</c>, <c>p AND q</c>. The grouping is the
	/// tree's: <c>a - b - c</c> is a <c>Binary</c> whose left operand is <c>a - b</c>.
	/// </summary>
	/// <param name="Left">The operand before the operator.</param>
	/// <param name="Operator">The operator.</param>
	/// <param name="Right">The operand after it.</param>
	public sealed record Binary(Expression Left, BinaryOperator Operator, Expression Right) : Expression;

	// BNF: <multiset value expression>, <multiset term> — `MULTISET UNION ALL`, which carries a quantifier.
	public sealed record MultisetOperation(Expression Left, MultisetOperator Operator, SetQuantifier? Quantifier, Expression Right) : Expression;

	public sealed record Row(SqlList<Expression> Items, bool RowKeyword = false) : Expression
	{
		[Spelling] public bool RowKeyword { get => _rowKeyword.Value; init => _rowKeyword = new(value); }
		SqlSpelling<bool> _rowKeyword = new(RowKeyword);
	}
	public sealed record Parenthesized(Expression Value) : Expression;
	public sealed record Subquery(Query Query) : Expression;

	// BNF: <case expression>. In a simple CASE a when operand may be a predicate without its left side,
	// `WHEN < 5`, whose missing operand is written as CaseOperand.
	public sealed record Case(Expression? Operand, SqlList<CaseWhen> Whens, Expression? Else) : Expression;

	// BNF: <case operand> standing where a <when operand> leaves it out. Nothing is written for it.
	public sealed record CaseOperand : Expression;

	public sealed partial record Cast(Expression Value, DataType Target, string? Format = null) : Expression;

	// BNF: <routine invocation>, <aggregate function>, <window function>, <row pattern navigation operation>,
	// and the functions whose arguments are a plain comma list.
	public sealed partial record Invocation(QualifiedName Name, SqlList<Argument> Arguments) : Expression
	{
		// BNF: <set quantifier> in a <general set function>, `COUNT (DISTINCT a)`.
		public SetQuantifier? Quantifier { get; init; }

		// BNF: <sort specification list> inside the brackets, `ARRAY_AGG (a ORDER BY b)`.
		public OrderByClause? OrderBy { get; init; }

		// BNF: <listagg overflow clause>.
		public ListaggOverflow? Overflow { get; init; }

		// BNF: <from first or last>, <null treatment>.
		public FromFirstOrLast? From { get; init; }
		public NullTreatment? Nulls { get; init; }

		// BNF: <row pattern navigation operation>'s `RUNNING` or `FINAL`.
		public RowPatternSemantics? Semantics { get; init; }

		public FilterClause? Filter { get; init; }
		public WindowReference? Over { get; init; }
		public WithinGroupClause? WithinGroup { get; init; }

		// BNF: <co-partition clause>: `COPARTITION (a, b), (c, d)`.
		public SqlList<SqlList<QualifiedName>>? Copartition { get; init; }

		// A row pattern measure used as a window function, `m OVER w`, is written without brackets.
		public bool WithoutParentheses { get; init; }
	}

	// BNF: `COUNT (*)`'s <asterisk>, as the one argument.
	public sealed record Asterisk : Expression;

	// BNF: <method invocation>, <attribute or method reference>, <static method invocation> (`T::m`), <dereference operation>.
	public sealed record Member(Expression Target, MemberAccessKind Kind, Identifier Name, SqlList<Argument>? Arguments = null) : Expression;

	// BNF: <generalized expression>, `(a AS t).m ()`.
	public sealed record Generalized(Expression Value, DataType Type) : Expression;

	// BNF: <subtype treatment>, <new specification>, <reference resolution>.
	public sealed record Treat(Expression Value, DataType Target) : Expression;
	public sealed record New(QualifiedName TypeName, SqlList<Argument> Arguments) : Expression;
	public sealed record Dereference(Expression Value) : Expression;

	public sealed record Array(SqlList<Expression> Items, bool Trigraphs = false) : Expression
	{
		[Spelling] public bool Trigraphs { get => _trigraphs.Value; init => _trigraphs = new(value); }
		SqlSpelling<bool> _trigraphs = new(Trigraphs);
	}
	public sealed record Multiset(SqlList<Expression> Items, bool Trigraphs = false) : Expression
	{
		[Spelling] public bool Trigraphs { get => _trigraphs.Value; init => _trigraphs = new(value); }
		SqlSpelling<bool> _trigraphs = new(Trigraphs);
	}
	public sealed record CollectionQuery(CollectionKind Kind, Query Query) : Expression;

	// BNF: <array element reference>, and a JSON simplified accessor's `[1 TO 3]`. Trigraphs are `??(` and `??)`.
	// PostgreSQL: Subscripts. `Index` is null where a slice's lower bound is left out, `a[:3]`.
	public sealed partial record Element(Expression Collection, Expression? Index, Expression? To = null, bool Trigraphs = false) : Expression
	{
		[Spelling] public bool Trigraphs { get => _trigraphs.Value; init => _trigraphs = new(value); }
		SqlSpelling<bool> _trigraphs = new(Trigraphs);
	}

	// BNF: a JSON simplified accessor's `.*` and `[*]`.
	// T-SQL: `t.*` as an argument (CHECKSUM, BINARY_CHECKSUM, CONTAINS, FREETEXT): all columns of `t`; the target is the table's reference, as in `SelectColumn.QualifiedAll`.
	public sealed record Wildcard(Expression Target, WildcardKind Kind) : Expression;

	// BNF: a JSON simplified accessor's <JSON array accessor>, whose subscripts are in the path language: `a[$ to last]`.
	public sealed record JsonAccessor(Expression Target, JsonPathAccessor Accessor) : Expression;

	public sealed partial record NextValue(QualifiedName Sequence) : Expression;

	// BNF: <collate clause> on a character factor.
	public sealed record Collate(Expression Value, CollationName Collation) : Expression;

	// BNF: <time zone>, `a AT TIME ZONE z` and `a AT LOCAL`, where Zone is null.
	public sealed record AtTimeZone(Expression Value, Expression? Zone) : Expression;

	// BNF: <interval value expression>'s `(a - b) DAY TO SECOND`.
	public sealed record IntervalQualified(Expression Value, IntervalQualifier Qualifier) : Expression;

	// BNF: <string value function>s whose arguments are key words and not a comma list.
	// PostgreSQL: substring. `From` is null where only `FOR` was written.
	public sealed partial record Substring(Expression Value, Expression? From, Expression? For, CharacterLengthUnits? Using) : Expression;
	public sealed record SubstringSimilar(Expression Value, Expression Pattern, Expression Escape) : Expression;
	public sealed record Trim(TrimSpecification? Specification, Expression? Character, bool FromKeyword, Expression Source) : Expression
	{
		[Spelling] public bool FromKeyword { get => _fromKeyword.Value; init => _fromKeyword = new(value); }
		SqlSpelling<bool> _fromKeyword = new(FromKeyword);

		/// <summary>
		/// Written with none of LEADING, TRAILING and BOTH: <see cref="Specification"/> is <see cref="TrimSpecification.Both"/>,
		/// which the dialect's reference names the default. PostgreSQL's page names it for the form with FROM only; written
		/// without FROM, the specification stays null.
		/// </summary>
		[Spelling] public bool SpecificationOmitted { get => _specificationOmitted.Value; init => _specificationOmitted = new(value); }
		SqlSpelling<bool> _specificationOmitted;
	}
	public sealed record Overlay(Expression Value, Expression Placing, Expression From, Expression? For, CharacterLengthUnits? Using) : Expression;
	public sealed record Position(Expression Value, Expression Within, CharacterLengthUnits? Using) : Expression;
	public sealed record Length(LengthFunction Function, Expression Value, CharacterLengthUnits? Using) : Expression
	{
		/// <summary>Which of the names was written: <c>CHARACTER_LENGTH</c>, the default, or <c>CHAR_LENGTH</c>.</summary>
		[Spelling] public LengthFunctionSpelling FunctionSpelling { get => _functionSpelling.Value; init => _functionSpelling = new(value); }
		SqlSpelling<LengthFunctionSpelling> _functionSpelling;
	}
	// PostgreSQL: EXTRACT. `Field` is null where the field is one the standard does not name (`NamedField`).
	public sealed partial record Extract(ExtractField? Field, Expression Source) : Expression;
	// BNF: <normalize function>; a result length may carry a multiplier and its units, `10 K CHARACTERS`.
	public sealed record Normalize(Expression Value, NormalForm? Form, Expression? MaxLength) : Expression
	{
		public char? MaxLengthMultiplier { get; init; }
		public LengthUnit? MaxLengthUnit { get; init; }
	}
	public sealed record TranslateUsing(TranslateFunction Function, Expression Value, QualifiedName Name) : Expression;

	// BNF: <regex occurrences function>, <regex position expression>, <regex substring function>, <regex transliteration>.
	public sealed record Regex(RegexFunction Function, Expression Pattern, Expression Value) : Expression
	{
		public Expression? Flag { get; init; }
		public Expression? From { get; init; }
		public CharacterLengthUnits? Using { get; init; }
		public RegexPositionStartOrAfter? StartOrAfter { get; init; }
		public Expression? Replacement { get; init; }
		public Expression? Occurrence { get; init; }
		public bool AllOccurrences { get; init; }
		public Expression? Group { get; init; }
	}

	// BNF predicate families collapsed into Expression children rather than a BooleanExpression hierarchy.
	// T-SQL: Comparison Operators (Transact-SQL). `Exclamation` is true only for `!=`, which is
	// `NotEqual` written with `!`; `!<` and `!>` are operators of their own, `NotLess` and
	// `NotGreater`. A spelling is kept as a flag beside the value here as `Trigraphs` is on
	// `AssignmentTarget`, so one meaning stays one operator and the text still writes back.
	public sealed record Comparison(Expression Left, ComparisonOperator Operator, Expression Right, bool Exclamation = false) : Expression
	{
		[Spelling] public bool Exclamation { get => _exclamation.Value; init => _exclamation = new(value); }
		SqlSpelling<bool> _exclamation = new(Exclamation);
	}
	public sealed record Between(Expression Value, bool Not, BetweenSymmetry? Symmetry, Expression Lower, Expression Upper) : Expression;
	public sealed record In(Expression Value, bool Not, InSource SourceValue) : Expression;

	// BNF: <like predicate>, <similar predicate>, <regex like predicate> — whose FLAG is Flag.
	public sealed partial record Like(Expression Value, bool Not, LikeKind Kind, Expression Pattern, Expression? Escape = null, Expression? Flag = null) : Expression;

	public sealed partial record IsNull(Expression Value, bool Not) : Expression;

	// BNF: <boolean test>, `a IS NOT UNKNOWN`.
	public sealed record IsTruth(Expression Value, bool Not, BooleanLiteral Truth) : Expression;

	public sealed record QuantifiedComparison(Expression Left, ComparisonOperator Operator, Quantifier Quantifier, Query Query) : Expression
	{
		/// <summary>Which of the words was written: <c>ANY</c>, the default, or <c>SOME</c>.</summary>
		[Spelling] public QuantifierSpelling QuantifierSpelling { get => _quantifierSpelling.Value; init => _quantifierSpelling = new(value); }
		SqlSpelling<QuantifierSpelling> _quantifierSpelling;
	}
	public sealed record Exists(Query Query) : Expression;
	public sealed record Unique(NullDistinctness? Nulls, Query Query) : Expression;

	// BNF: <match predicate>.
	public sealed record Match(Expression Value, bool UniqueKeyword, MatchType? Type, Query Query) : Expression;

	// BNF: <overlaps predicate>, whose two sides are rows.
	public sealed record Overlaps(Expression Left, Expression Right) : Expression;

	public sealed partial record IsDistinct(Expression Left, bool Not, Expression Right) : Expression;
	public sealed record IsNormalized(Expression Value, bool Not, NormalForm? Form) : Expression;
	public sealed record MemberOf(Expression Value, bool Not, bool OfKeyword, Expression Collection) : Expression
	{
		[Spelling] public bool OfKeyword { get => _ofKeyword.Value; init => _ofKeyword = new(value); }
		SqlSpelling<bool> _ofKeyword = new(OfKeyword);
	}
	public sealed record SubmultisetOf(Expression Value, bool Not, bool OfKeyword, Expression Collection) : Expression
	{
		[Spelling] public bool OfKeyword { get => _ofKeyword.Value; init => _ofKeyword = new(value); }
		SqlSpelling<bool> _ofKeyword = new(OfKeyword);
	}
	public sealed record IsSet(Expression Value, bool Not) : Expression;
	public sealed record IsOf(Expression Value, bool Not, SqlList<TypeTest> Types) : Expression;
	public sealed record PeriodPredicate(PeriodValue Left, PeriodOperator Operator, PeriodRight Right) : Expression;
	public sealed record JsonPredicate(Expression Value, JsonInputClause? Input, bool Not, JsonPredicateType? Type, JsonKeyUniqueness? Uniqueness) : Expression
	{
		/// <summary>Which of the words was written: <c>WITH UNIQUE KEYS</c> or <c>WITH UNIQUE</c>; the default writes <c>KEYS</c>.</summary>
		[Spelling] public JsonKeyUniquenessSpelling UniquenessSpelling { get => _uniquenessSpelling.Value; init => _uniquenessSpelling = new(value); }
		SqlSpelling<JsonKeyUniquenessSpelling> _uniquenessSpelling;
	}
	public sealed record JsonExists(JsonApiCommon Common, JsonExistsErrorBehavior? OnError) : Expression;

	// BNF: <JSON value function>, <JSON query>, the <JSON value constructor>s and <JSON aggregate function>s.
	public sealed record JsonValue(JsonApiCommon Common, DataType? Returning, JsonValueBehavior? OnEmpty, JsonValueBehavior? OnError) : Expression;
	public sealed record JsonQuery(JsonApiCommon Common, JsonOutput? Output, JsonWrapperBehavior? Wrapper, JsonQuotes? Quotes, JsonQueryBehavior? OnEmpty, JsonQueryBehavior? OnError) : Expression
	{
		/// <summary>Which of the words was written: <c>WITH ARRAY WRAPPER</c>, the default, or <c>WITH WRAPPER</c>.</summary>
		[Spelling] public JsonWrapperBehaviorSpelling WrapperSpelling { get => _wrapperSpelling.Value; init => _wrapperSpelling = new(value); }
		SqlSpelling<JsonWrapperBehaviorSpelling> _wrapperSpelling;
	}
	public sealed record JsonObject(SqlList<JsonMember> Members, JsonNullHandling? Nulls, JsonKeyUniqueness? Uniqueness, JsonOutput? Output) : Expression
	{
		/// <summary>Which of the words was written: <c>WITH UNIQUE KEYS</c> or <c>WITH UNIQUE</c>; the default writes <c>KEYS</c>.</summary>
		[Spelling] public JsonKeyUniquenessSpelling UniquenessSpelling { get => _uniquenessSpelling.Value; init => _uniquenessSpelling = new(value); }
		SqlSpelling<JsonKeyUniquenessSpelling> _uniquenessSpelling;

		/// <summary>
		/// T-SQL: JSON_OBJECT. Written with no NULL ON NULL or ABSENT ON NULL: <see cref="Nulls"/> is
		/// <see cref="JsonNullHandling.NullOnNull"/>, which the page names the default.
		/// </summary>
		[Spelling] public bool NullsOmitted { get => _nullsOmitted.Value; init => _nullsOmitted = new(value); }
		SqlSpelling<bool> _nullsOmitted;
	}
	public sealed record JsonArray(SqlList<JsonElement> Elements, JsonNullHandling? Nulls, JsonOutput? Output) : Expression
	{
		/// <summary>
		/// T-SQL: JSON_ARRAY. Written with no NULL ON NULL or ABSENT ON NULL: <see cref="Nulls"/> is
		/// <see cref="JsonNullHandling.AbsentOnNull"/>, which the page names the default.
		/// </summary>
		[Spelling] public bool NullsOmitted { get => _nullsOmitted.Value; init => _nullsOmitted = new(value); }
		SqlSpelling<bool> _nullsOmitted;
	}
	public sealed record JsonArrayQuery(Query Query, JsonInputClause? Format, JsonOutput? Output, JsonNullHandling? Nulls = null) : Expression;
	public sealed record JsonObjectAggregate(JsonMember Pair, JsonNullHandling? Nulls, JsonKeyUniqueness? Uniqueness, JsonOutput? Output) : Expression
	{
		/// <summary>Which of the words was written: <c>WITH UNIQUE KEYS</c> or <c>WITH UNIQUE</c>; the default writes <c>KEYS</c>.</summary>
		[Spelling] public JsonKeyUniquenessSpelling UniquenessSpelling { get => _uniquenessSpelling.Value; init => _uniquenessSpelling = new(value); }
		SqlSpelling<JsonKeyUniquenessSpelling> _uniquenessSpelling;

		/// <summary>
		/// T-SQL: JSON_OBJECTAGG. Written with no NULL ON NULL or ABSENT ON NULL: <see cref="Nulls"/> is
		/// <see cref="JsonNullHandling.NullOnNull"/>, which the page names the default.
		/// </summary>
		[Spelling] public bool NullsOmitted { get => _nullsOmitted.Value; init => _nullsOmitted = new(value); }
		SqlSpelling<bool> _nullsOmitted;

		// BNF: <aggregate function>'s <filter clause>, a <window function>'s window, a navigation's `RUNNING` or `FINAL`.
		public FilterClause? Filter { get; init; }
		public WindowReference? Over { get; init; }
		public RowPatternSemantics? Semantics { get; init; }
	}
	public sealed record JsonArrayAggregate(JsonElement Item, OrderByClause? OrderBy, JsonNullHandling? Nulls, JsonOutput? Output) : Expression
	{
		/// <summary>
		/// T-SQL: JSON_ARRAYAGG. Written with no NULL ON NULL or ABSENT ON NULL: <see cref="Nulls"/> is
		/// <see cref="JsonNullHandling.AbsentOnNull"/>, which the page names the default.
		/// </summary>
		[Spelling] public bool NullsOmitted { get => _nullsOmitted.Value; init => _nullsOmitted = new(value); }
		SqlSpelling<bool> _nullsOmitted;

		// BNF: <aggregate function>'s <filter clause>, a <window function>'s window, a navigation's `RUNNING` or `FINAL`.
		public FilterClause? Filter { get; init; }
		public WindowReference? Over { get; init; }
		public RowPatternSemantics? Semantics { get; init; }
	}
	public sealed record JsonParse(Expression Value, JsonInputClause? Input, JsonKeyUniqueness? Uniqueness) : Expression
	{
		/// <summary>Which of the words was written: <c>WITH UNIQUE KEYS</c> or <c>WITH UNIQUE</c>; the default writes <c>KEYS</c>.</summary>
		[Spelling] public JsonKeyUniquenessSpelling UniquenessSpelling { get => _uniquenessSpelling.Value; init => _uniquenessSpelling = new(value); }
		SqlSpelling<JsonKeyUniquenessSpelling> _uniquenessSpelling;
	}
	public sealed record JsonScalar(Expression Value) : Expression;
	public sealed record JsonSerialize(Expression Value, JsonOutput? Output) : Expression;

	// BNF: <table argument>: `TABLE (t)`, `TABLE (SELECT ...)` or a call, with its name, partitioning, pruning and order.
	public sealed record TableArgument(Expression Source, bool TableKeyword) : Expression
	{
		public Alias? Alias { get; init; }
		public SqlList<Expression>? PartitionBy { get; init; }
		[Spelling] public bool PartitionParenthesized { get => _partitionParenthesized.Value; init => _partitionParenthesized = new(value); }
		SqlSpelling<bool> _partitionParenthesized;
		public TablePruning? Pruning { get; init; }
		public SqlList<SortItem>? OrderBy { get; init; }
		[Spelling] public bool OrderByParenthesized { get => _orderByParenthesized.Value; init => _orderByParenthesized = new(value); }
		SqlSpelling<bool> _orderByParenthesized;
	}

	// BNF: <descriptor value constructor>, `DESCRIPTOR (a INT, b)`.
	public sealed record DescriptorConstructor(SqlList<DescriptorColumn> Columns) : Expression;

	// BNF: <current collation specification>, `COLLATION FOR (x)`.
	public sealed record CollationFor(Expression Value) : Expression;

	// BNF: <default specification>, `DEFAULT` where a value stands.
	public sealed record Default : Expression;

	// BNF: <row marker expression>, `END_FRAME - 1`, and <value_of expression at row>, `VALUE_OF (x AT BEGIN_FRAME, d)`.
	public sealed record RowMarker(RowMarkerKind Kind, UnaryOperator? DeltaSign = null, Expression? Delta = null) : Expression;
	public sealed record ValueOf(Expression Value, Expression At, Expression? Otherwise = null) : Expression;

	public sealed record Extension(string Dialect, string Kind, SqlList<ISqlNode> Parts) : Expression;
}

// PostgreSQL: Positional Parameters. `Positional` is PostgreSQL's `$1`, whose number is Parameter.Ordinal.
public enum ParameterKind { Host, Sql, Dynamic, Embedded, Positional }
public enum CurrentValue { Catalog, Date, DefaultTransformGroup, Path, Role, Schema, Time, Timestamp, User, SessionUser, SystemUser, Value, LocalTime, LocalTimestamp, CurrentUser, TransformGroupForType }
// T-SQL: Bitwise Operators (Transact-SQL). `BitwiseNot` is `~`.
public enum UnaryOperator { Plus, Minus, Not, BitwiseNot }
// T-SQL: Arithmetic Operators, Bitwise Operators (Transact-SQL). From `Modulo` on: `%`, `&`, `|`, `^`,
// `<<` and `>>`. `%` binds as `*` does.
// PostgreSQL: Mathematical Functions and Operators. `Power` is PostgreSQL's `^`; T-SQL's `^` is `BitwiseXor`, which PostgreSQL writes `#`.
public enum BinaryOperator { Add, Subtract, Multiply, Divide, Concatenate, And, Or, Modulo, BitwiseAnd, BitwiseOr, BitwiseXor, ShiftLeft, ShiftRight, Power }
public enum MultisetOperator { Union, Except, Intersect }
// T-SQL: Comparison Operators (Transact-SQL). `NotLess` is `!<` and `NotGreater` is `!>`, which the
// standard does not have. T-SQL's `!=` is `NotEqual` written differently, not an operator of its own.
public enum ComparisonOperator { Equal, NotEqual, Less, Greater, LessOrEqual, GreaterOrEqual, NotLess, NotGreater }
public enum BetweenSymmetry { Asymmetric, Symmetric }
/// <summary>The quantifiers, one member each whatever word names it (<see cref="QuantifierSpelling"/>).</summary>
public enum Quantifier { All, Any }

/// <summary>Which word names <see cref="Quantifier.Any"/>: <c>ANY</c>, the default, or <c>SOME</c>, which a writer refuses beside <c>ALL</c>.</summary>
public enum QuantifierSpelling { Any, Some }
// PostgreSQL: Pattern Matching. `ILike` is `ILIKE`, the match that ignores case.
public enum LikeKind { Like, Similar, Regex, ILike }
public enum CollectionKind { Array, Multiset, Table }
public enum MemberAccessKind { Dot, Dereference, StaticMethod }
public enum WildcardKind { Member, Array }
public enum NormalForm { NFC, NFD, NFKC, NFKD }
public enum FromFirstOrLast { First, Last }
public enum NullTreatment { RespectNulls, IgnoreNulls }
public enum RowPatternSemantics { Running, Final }
public enum CharacterLengthUnits { Characters, Octets }
public enum TrimSpecification { Leading, Trailing, Both }
/// <summary>The length functions, one member each whatever name it is written by (<see cref="LengthFunctionSpelling"/>).</summary>
public enum LengthFunction { CharacterLength, OctetLength }

/// <summary>
/// Which name <see cref="LengthFunction.CharacterLength"/> is written by: <c>CHARACTER_LENGTH</c>, the default, or
/// <c>CHAR_LENGTH</c>, which a writer refuses beside <c>OCTET_LENGTH</c>.
/// </summary>
public enum LengthFunctionSpelling { CharacterLength, CharLength }
public enum TranslateFunction { Convert, Translate }
public enum ExtractField { Year, Month, Day, Hour, Minute, Second, TimezoneHour, TimezoneMinute }
public enum RegexFunction { OccurrencesRegex, PositionRegex, SubstringRegex, TranslateRegex }
public enum RegexPositionStartOrAfter { Start, After }

// BNF: <listagg overflow clause>: `ON OVERFLOW ERROR`, or `ON OVERFLOW TRUNCATE [filler] WITH|WITHOUT COUNT`.
// BNF: <descriptor column specification>.
public sealed record DescriptorColumn(Identifier Name, DataType? Type = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// BNF: <row marker>.
public enum RowMarkerKind { BeginPartition, BeginFrame, CurrentRow, FrameRow, EndFrame, EndPartition }

public sealed record ListaggOverflow(bool Truncate, Expression? Filler = null, bool? WithCount = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

/// <summary>
/// A literal: a value written out. It is an <see cref="Expression"/> itself wherever a value stands, so a
/// literal costs one node; a position that takes only a literal (a default, an option, a length) is typed
/// <see cref="LiteralValue"/>.
/// </summary>
/// <remarks>
/// A constant written as quoted text — a string, a date, an interval, a binary or bit string, a typed constant — holds
/// its value in <c>Text</c>: the quotes, the doubled quotes, the escapes, the parts it was continued in and what stood
/// between them resolved. How it was written is its <c>Spelling</c>, a <see cref="LiteralSpelling"/>, so <c>'a'</c> and
/// PostgreSQL's <c>E'a'</c> are unequal under equality, equal under <see cref="SqlComparer.Semantic"/>, and each prints
/// back as written.
/// <c>Spelling</c> is null where the text is what the dialect's writer prints for the value anyway.
/// </remarks>
public abstract partial record LiteralValue : Expression
{
	private protected LiteralValue()
	{
	}

	public sealed record Numeric(string Text, NumericLiteralKind Kind) : LiteralValue;

	/// <summary>
	/// A character string: <c>'a'</c>, a national one, <c>N'a'</c>, and one introduced by a character set,
	/// <c>_latin1'a'</c>.
	/// </summary>
	/// <remarks>
	/// <see cref="Text"/> is the string's value: <c>'it''s'</c> has the text <c>it's</c>. <see cref="National"/> and
	/// <see cref="CharacterSet"/> are what the string is; whether it was written <c>E'…'</c>, <c>U&amp;'…'</c>,
	/// <c>$$…$$</c> or in continued parts is <see cref="Spelling"/>, which <see cref="SqlComparer.Semantic"/> leaves out.
	/// </remarks>
	public sealed record String(string Text, bool National = false, CharacterSetName? CharacterSet = null) : LiteralValue
	{
		/// <summary>How the string was written, where a writer would print it otherwise; null where it would not.</summary>
		[Spelling] public LiteralSpelling? Spelling { get => _spelling.Value; init => _spelling = new(value); }
		SqlSpelling<LiteralSpelling?> _spelling;
	}

	// `new`: Expression.Binary, an operator applied to two values, is another node, which a literal's own
	// Binary hides inside LiteralValue.
	/// <summary>A binary string: T-SQL's <c>0x0A</c>, the standard's <c>X'0A'</c>.</summary>
	/// <remarks>
	/// <see cref="Text"/> is the hex digits alone, in capitals, from either form: <c>0x0a</c> and <c>X'0A'</c> are one
	/// value. Which form was written, the case of its digits and the spaces between them are <see cref="Spelling"/>.
	/// </remarks>
	public new sealed partial record Binary(string Text) : LiteralValue
	{
		/// <summary>How the binary string was written, where a writer would print it otherwise; null where it would not.</summary>
		[Spelling] public LiteralSpelling? Spelling { get => _spelling.Value; init => _spelling = new(value); }
		SqlSpelling<LiteralSpelling?> _spelling;
	}

	public sealed record Boolean(BooleanLiteral Value) : LiteralValue;

	/// <summary>A date, a time or a timestamp, <c>DATE '2020-01-01'</c>.</summary>
	/// <remarks><see cref="Text"/> is the string's value, <c>2020-01-01</c>, never read as a date.</remarks>
	public sealed record DateTime(DateTimeLiteralKind Kind, string Text) : LiteralValue
	{
		/// <summary>How the string was written, where a writer would print it otherwise; null where it would not.</summary>
		[Spelling] public LiteralSpelling? Spelling { get => _spelling.Value; init => _spelling = new(value); }
		SqlSpelling<LiteralSpelling?> _spelling;
	}

	// Sign is `INTERVAL -'1' DAY`'s, null where none was written.
	// PostgreSQL: Interval Input. `Qualifier` is null where none was written, `INTERVAL '1 day'`.
	/// <summary>An interval, <c>INTERVAL '1' DAY</c>.</summary>
	/// <remarks><see cref="Text"/> is the string's value, <c>1</c>, never read as an interval.</remarks>
	public sealed record Interval(string Text, IntervalQualifier? Qualifier, UnaryOperator? Sign = null) : LiteralValue
	{
		/// <summary>How the string was written, where a writer would print it otherwise; null where it would not.</summary>
		[Spelling] public LiteralSpelling? Spelling { get => _spelling.Value; init => _spelling = new(value); }
		SqlSpelling<LiteralSpelling?> _spelling;
	}

	public sealed record Null : LiteralValue;
}

/// <summary>
/// How a constant written as quoted text was written: <see cref="Written"/>, its characters from the first through the
/// last closing quote, and <see cref="UnicodeEscape"/>, the character a <c>UESCAPE</c> clause after it named.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Written"/> holds the letter before the quote in the case it was written (<c>e</c>, <c>N</c>, <c>U&amp;</c>,
/// <c>x</c>), the quotes, the body exactly — escapes, doubled quotes —, every continued part with what stood before it,
/// a dollar quote's tags, and a binary string's <c>0x</c>. It does not hold a character set's introducer, the
/// <c>UESCAPE</c> clause, a typed constant's type, the key word of a date or an interval, or an interval's sign and
/// qualifier: those are the literal's own.
/// </para>
/// <para>
/// Not a node: it has no span, and no walker visits it. A writer prints <see cref="Written"/> where its dialect reads it
/// back as the literal's value, and the value in its own form otherwise.
/// </para>
/// </remarks>
public sealed record LiteralSpelling(string Written, char? UnicodeEscape = null)
{
	/// <summary>Which of the forms <see cref="Written"/> is, read from its first characters.</summary>
	public LiteralForm Form => QuotedText.FormOf(Written);
}

/// <summary>The forms of a constant written as quoted text.</summary>
public enum LiteralForm
{
	/// <summary><c>'…'</c>, with or without a letter before it: <c>N'…'</c>, <c>X'…'</c>, <c>B'…'</c>.</summary>
	Quoted,
	/// <summary>PostgreSQL: String Constants with C-Style Escapes. <c>E'…'</c>, whose backslashes escape.</summary>
	Escape,
	/// <summary><c>U&amp;'…'</c>, whose escapes name characters by their code points.</summary>
	Unicode,
	/// <summary>PostgreSQL: Dollar-Quoted String Constants. <c>$$…$$</c> or <c>$tag$…$tag$</c>.</summary>
	Dollar,
	/// <summary>T-SQL: Constants (Transact-SQL). A binary string written <c>0x…</c>.</summary>
	ZeroX,
}

// T-SQL: money and smallmoney (Transact-SQL). `Money` is a literal written with a currency sign.
public enum NumericLiteralKind { DecimalInteger, HexInteger, OctalInteger, BinaryInteger, Decimal, Approximate, Money }
public enum BooleanLiteral { True, False, Unknown }
public enum DateTimeLiteralKind { Date, Time, Timestamp }

// BNF: <simple when clause>, <searched when clause>. A simple one's <when operand list> is `WHEN 1, 2`; a
// searched one has a single condition.
public sealed record CaseWhen(SqlList<Expression> When, Expression Then) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed partial record Argument(Expression Value, Identifier? Name = null, bool NamedAssignment = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record FilterClause(Expression Condition) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record WithinGroupClause(OrderByClause OrderBy) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record WindowReference : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected WindowReference() { } public sealed record NameRef(Identifier Name) : WindowReference; public sealed record Specification(WindowSpecification Value) : WindowReference; }
public sealed record WindowSpecification(Identifier? Existing, SqlList<Expression> PartitionBy, OrderByClause? OrderBy, WindowFrame? Frame) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record WindowDefinition(Identifier Name, WindowSpecification Specification) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record WindowFrame(WindowFrameUnit Unit, WindowFrameExtent Extent, WindowFrameExclusion? Exclusion, RowPatternClause? Pattern) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	/// <summary>
	/// PostgreSQL: Window Function Calls. Written with no EXCLUDE: <see cref="Exclusion"/> is
	/// <see cref="WindowFrameExclusion.NoOthers"/>, which the page calls the default.
	/// </summary>
	[Spelling] public bool ExclusionOmitted { get => _exclusionOmitted.Value; init => _exclusionOmitted = new(value); }
	SqlSpelling<bool> _exclusionOmitted;
}
public enum WindowFrameUnit { Rows, Range, Groups }
public abstract record WindowFrameExtent : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected WindowFrameExtent() { } public sealed record Single(WindowFrameBound Bound) : WindowFrameExtent; public sealed record Between(WindowFrameBound From, WindowFrameBound To) : WindowFrameExtent; }
public sealed record WindowFrameBound(WindowBoundKind Kind, Expression? Offset = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum WindowBoundKind { UnboundedPreceding, Preceding, CurrentRow, Following, UnboundedFollowing }
public enum WindowFrameExclusion { CurrentRow, Group, Ties, NoOthers }

public abstract record InSource : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected InSource() { } public sealed record Subquery(Query Query) : InSource; public sealed record Values(SqlList<Expression> Items) : InSource; }
public sealed record TypeTest(QualifiedName TypeName, bool Only) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record PeriodValue : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected PeriodValue() { } public sealed record Reference(QualifiedName Name) : PeriodValue; public sealed record Range(Expression Start, Expression End) : PeriodValue; }
public abstract record PeriodRight : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected PeriodRight() { } public sealed record Period(PeriodValue Value) : PeriodRight; public sealed record Point(Expression Value) : PeriodRight; }
public enum PeriodOperator { Overlaps, Equals, Contains, Precedes, Succeeds, ImmediatelyPrecedes, ImmediatelySucceeds }

/// <summary>BNF: <c>&lt;data type&gt;</c> and all predefined/row/reference/collection/user-defined type rules.</summary>
public abstract partial record DataType : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected DataType()
	{
	}

	// T-SQL: char and varchar, nchar and nvarchar (Transact-SQL). `Max` is the length written as
	// `MAX`, and `Length` is null where it is set. It is no spelling: with no length, it is what tells a large
	// object from a type of one character, so it takes part in equality.
	public sealed record Character(CharacterTypeKind Kind, int? Length = null, LengthUnit? Unit = null, CharacterSetName? CharacterSet = null, CollationName? Collation = null, LargeObjectSize? LargeObject = null, bool Max = false) : DataType
	{
		/// <summary>
		/// Which of the words for the kind was written: <c>CHAR</c> for <c>CHARACTER</c>, <c>VARCHAR</c> for
		/// <c>CHARACTER VARYING</c>, <c>NCHAR</c> for <c>NATIONAL CHARACTER</c>. The default is the kind's full name.
		/// </summary>
		[Spelling] public CharacterTypeSpelling KindSpelling { get => _kindSpelling.Value; init => _kindSpelling = new(value); }
		SqlSpelling<CharacterTypeSpelling> _kindSpelling;
	}
	// T-SQL: binary and varbinary (Transact-SQL). `Max` is the length written as `MAX`, and
	// `Length` is null where it is set; as on Character, it takes part in equality.
	public sealed record Binary(BinaryTypeKind Kind, int? Length = null, LargeObjectSize? LargeObject = null, bool Max = false) : DataType
	{
		/// <summary>
		/// Which of the words for the kind was written: <c>VARBINARY</c> for <c>BINARY VARYING</c>, <c>BLOB</c> for
		/// <c>BINARY LARGE OBJECT</c>. The default is the kind's full name.
		/// </summary>
		[Spelling] public BinaryTypeSpelling KindSpelling { get => _kindSpelling.Value; init => _kindSpelling = new(value); }
		SqlSpelling<BinaryTypeSpelling> _kindSpelling;
	}
	public sealed record Numeric(NumericTypeKind Kind, int? Precision = null, int? Scale = null) : DataType
	{
		/// <summary>
		/// Which of the words for the kind was written: <c>INT</c> or PostgreSQL's <c>INT4</c> for <c>INTEGER</c>, <c>DEC</c>
		/// for <c>DECIMAL</c>, <c>FLOAT8</c> for <c>DOUBLE PRECISION</c>. The default is the kind's own name.
		/// </summary>
		[Spelling] public NumericTypeSpelling KindSpelling { get => _kindSpelling.Value; init => _kindSpelling = new(value); }
		SqlSpelling<NumericTypeSpelling> _kindSpelling;
	}
	public sealed partial record Boolean : DataType;
	public sealed partial record DateTime(DateTimeTypeKind Kind, int? Precision = null, TimeZoneMode? TimeZone = null) : DataType;
	// PostgreSQL: Date/Time Types. `interval`, `interval(3)`, `interval day to second(3)`: the qualifier may be left out, and a precision stand alone.
	public sealed record Interval(IntervalQualifier? Qualifier) : DataType
	{
		/// <summary>The precision in brackets after the word, <c>INTERVAL(3)</c>, where one was written and no qualifier was.</summary>
		public int? Precision { get; init; }
	}
	public sealed record Row(SqlList<FieldDefinition> Fields) : DataType;
	public sealed record Reference(QualifiedName ReferencedType, QualifiedName? Scope = null) : DataType;
	public sealed partial record Array(DataType ElementType, int? MaximumCardinality = null, bool Trigraphs = false) : DataType
	{
		[Spelling] public bool Trigraphs { get => _trigraphs.Value; init => _trigraphs = new(value); }
		SqlSpelling<bool> _trigraphs = new(Trigraphs);
	}
	public sealed record Multiset(DataType ElementType) : DataType;
	public sealed partial record UserDefined(QualifiedName Name) : DataType;
	public sealed record Json : DataType;
	public sealed record Domain(QualifiedName Name) : DataType;
	public sealed record Descriptor : DataType;
	public sealed record GenericTable(PassThroughMode? PassThrough, TableSemantics? Semantics, TablePruning? Pruning) : DataType;
	public sealed record Extension(string Dialect, string Name, SqlList<ISqlNode> Arguments) : DataType;
}

/// <summary>The character string types, one member a type whatever words name it (<see cref="CharacterTypeSpelling"/>).</summary>
public enum CharacterTypeKind { Character, CharacterVarying, CharacterLargeObject, NationalCharacter, NationalCharacterVarying, NationalCharacterLargeObject }

/// <summary>
/// Which words name a character string type (<see cref="DataType.Character.KindSpelling"/>). <c>Character</c>, the
/// default, is the full name every kind has; the others belong to the kinds named beside them, and a writer refuses one
/// with any other kind.
/// </summary>
public enum CharacterTypeSpelling
{
	/// <summary><c>CHARACTER</c>, <c>CHARACTER VARYING</c>, <c>NATIONAL CHARACTER LARGE OBJECT</c>: the word in full.</summary>
	Character,

	/// <summary><c>CHAR</c>, <c>CHAR VARYING</c>, <c>CHAR LARGE OBJECT</c>, <c>NATIONAL CHAR</c>, <c>NATIONAL CHAR VARYING</c>.</summary>
	Char,

	/// <summary><c>NCHAR</c>, <c>NCHAR VARYING</c>, <c>NCHAR LARGE OBJECT</c>: the national kinds.</summary>
	Nchar,

	/// <summary><c>VARCHAR</c>: <see cref="CharacterTypeKind.CharacterVarying"/>.</summary>
	Varchar,

	/// <summary><c>CLOB</c>: <see cref="CharacterTypeKind.CharacterLargeObject"/>; not T-SQL's.</summary>
	Clob,

	/// <summary>T-SQL: nchar and nvarchar (Transact-SQL). <c>NVARCHAR</c>: <see cref="CharacterTypeKind.NationalCharacterVarying"/>; T-SQL's alone.</summary>
	Nvarchar,

	/// <summary><c>NCLOB</c>: <see cref="CharacterTypeKind.NationalCharacterLargeObject"/>; not T-SQL's.</summary>
	Nclob,
}

/// <summary>The binary string types, one member a type whatever words name it (<see cref="BinaryTypeSpelling"/>).</summary>
public enum BinaryTypeKind { Binary, BinaryVarying, BinaryLargeObject }

/// <summary>Which words name a binary string type (<see cref="DataType.Binary.KindSpelling"/>).</summary>
public enum BinaryTypeSpelling
{
	/// <summary><c>BINARY</c>, <c>BINARY VARYING</c>, <c>BINARY LARGE OBJECT</c>: the words in full.</summary>
	Binary,

	/// <summary><c>VARBINARY</c>: <see cref="BinaryTypeKind.BinaryVarying"/>.</summary>
	Varbinary,

	/// <summary><c>BLOB</c>: <see cref="BinaryTypeKind.BinaryLargeObject"/>; not T-SQL's.</summary>
	Blob,
}

/// <summary>The numeric types, one member a type whatever word names it (<see cref="NumericTypeSpelling"/>).</summary>
public enum NumericTypeKind { Numeric, Decimal, SmallInt, Integer, BigInt, Float, Real, DoublePrecision, DecFloat }

/// <summary>
/// Which word names a numeric type (<see cref="DataType.Numeric.KindSpelling"/>). PostgreSQL: Numeric Types. <c>Int2</c>,
/// <c>Int4</c>, <c>Int8</c>, <c>Float4</c> and <c>Float8</c> are PostgreSQL's names of the small, plain and big integers, real and
/// double precision, which the standard and T-SQL read as types of a user's own.
/// </summary>
public enum NumericTypeSpelling
{
	/// <summary>The kind's own name: <c>INTEGER</c>, <c>DECIMAL</c>, <c>DOUBLE PRECISION</c>.</summary>
	Name,

	/// <summary><c>DEC</c>: <see cref="NumericTypeKind.Decimal"/>.</summary>
	Dec,

	/// <summary><c>INT</c>: <see cref="NumericTypeKind.Integer"/>.</summary>
	Int,

	/// <summary><c>INT2</c>: <see cref="NumericTypeKind.SmallInt"/>.</summary>
	Int2,

	/// <summary><c>INT4</c>: <see cref="NumericTypeKind.Integer"/>.</summary>
	Int4,

	/// <summary><c>INT8</c>: <see cref="NumericTypeKind.BigInt"/>.</summary>
	Int8,

	/// <summary><c>FLOAT4</c>: <see cref="NumericTypeKind.Real"/>.</summary>
	Float4,

	/// <summary><c>FLOAT8</c>: <see cref="NumericTypeKind.DoublePrecision"/>.</summary>
	Float8,
}
public enum DateTimeTypeKind { Date, Time, Timestamp }
public enum TimeZoneMode { With, Without }
public enum LengthUnit { Characters, Octets }
public readonly record struct LargeObjectSize(long Value, char? Multiplier);
public sealed record FieldDefinition(Identifier Name, DataType Type) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record IntervalQualifier(DateTimeField Start, int? LeadingPrecision = null, DateTimeField? End = null, int? FractionalPrecision = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum DateTimeField { Year, Month, Day, Hour, Minute, Second }

/// <summary>BNF: table element/column/period/constraint/LIKE/typed-table/as-subquery structures.</summary>
public abstract partial record TableContents : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected TableContents()
	{
	}

	public sealed record Elements(SqlList<TableElement> Items) : TableContents;
	public sealed record Typed(QualifiedName TypeName, QualifiedName? Under, SqlList<TableElement> Items) : TableContents;
	// T-SQL: CREATE TABLE AS SELECT (Microsoft Fabric and Azure Synapse Analytics) writes no `WITH [NO] DATA`: Data is null there.
	public sealed partial record AsQuery(SqlList<Identifier> Columns, Query Query, WithDataMode? Data) : TableContents;
}
public enum WithDataMode { WithData, WithNoData }
public abstract partial record TableElement : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected TableElement()
	{
	}

	public sealed record Column(ColumnDefinition Definition) : TableElement;
	public sealed record Period(PeriodDefinition Definition) : TableElement;
	public sealed record TableConstraint(Constraint Value) : TableElement;
	public sealed record Like(QualifiedName Table, SqlList<LikeOption> Options) : TableElement;
	public sealed record SelfReference(Identifier Name, ReferenceGeneration? Generation) : TableElement;
	public sealed partial record ColumnOptions(Identifier Name, ColumnOptionList Options) : TableElement;
}
public sealed partial record ColumnDefinition(Identifier Name, DataType? Type, ColumnGeneration? Generation, SqlList<Constraint> Constraints, CollationName? Collation) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract partial record ColumnGeneration : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected ColumnGeneration()
	{
	}

	public sealed record Default(Expression Value) : ColumnGeneration;
	public sealed record Identity(IdentityGeneration Generation, SqlList<SequenceOption> Options) : ColumnGeneration;
	public sealed partial record Generated(Expression Expression) : ColumnGeneration;
	public sealed record RowStart : ColumnGeneration;
	public sealed record RowEnd : ColumnGeneration;
}
public enum IdentityGeneration { Always, ByDefault }
public sealed partial record ColumnOptionList(QualifiedName? Scope, Expression? Default, SqlList<Constraint> Constraints) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// PostgreSQL: CREATE TABLE. The members after ExcludingGenerated are PostgreSQL's, in gram.y's TableLikeOption order.
public enum LikeOption
{
	IncludingIdentity, ExcludingIdentity, IncludingDefaults, ExcludingDefaults, IncludingGenerated, ExcludingGenerated,
	IncludingComments, ExcludingComments, IncludingCompression, ExcludingCompression, IncludingConstraints, ExcludingConstraints,
	IncludingIndexes, ExcludingIndexes, IncludingStatistics, ExcludingStatistics, IncludingStorage, ExcludingStorage, IncludingAll, ExcludingAll,
}
public enum ReferenceGeneration { SystemGenerated, UserGenerated, Derived }

public abstract partial record Constraint : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected Constraint()
	{
	}

	public QualifiedName? Name { get; init; }
	public ConstraintCharacteristics? Characteristics { get; init; }
	public sealed partial record NotNull : Constraint;
	public sealed partial record Unique(UniqueKind Kind, NullDistinctness? Nulls, SqlList<Identifier> Columns, Identifier? WithoutOverlapsPeriod = null) : Constraint;
	public sealed partial record ForeignKey(SqlList<Identifier> Columns, Identifier? ReferencingPeriod, ReferencesSpecification References) : Constraint;
	public sealed partial record Check(Expression Condition) : Constraint;
}
public enum UniqueKind { Unique, PrimaryKey, UniqueValue }
public enum NullDistinctness { Distinct, NotDistinct }
public sealed partial record ReferencesSpecification(QualifiedName Table, SqlList<Identifier> Columns, Identifier? Period, MatchType? Match, ReferentialAction? OnUpdate, ReferentialAction? OnDelete, bool DeleteRuleFirst = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool DeleteRuleFirst { get => _deleteRuleFirst.Value; init => _deleteRuleFirst = new(value); } SqlSpelling<bool> _deleteRuleFirst = new(DeleteRuleFirst);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	/// <summary>
	/// Written with no ON UPDATE: <see cref="OnUpdate"/> is <see cref="ReferentialAction.NoAction"/>, which the reference
	/// of every dialect that reads REFERENCES names the default.
	/// </summary>
	[Spelling] public bool OnUpdateOmitted { get => _onUpdateOmitted.Value; init => _onUpdateOmitted = new(value); }
	SqlSpelling<bool> _onUpdateOmitted;

	/// <summary>
	/// Written with no ON DELETE: <see cref="OnDelete"/> is <see cref="ReferentialAction.NoAction"/>, which the reference
	/// of every dialect that reads REFERENCES names the default.
	/// </summary>
	[Spelling] public bool OnDeleteOmitted { get => _onDeleteOmitted.Value; init => _onDeleteOmitted = new(value); }
	SqlSpelling<bool> _onDeleteOmitted;
}
public enum MatchType { Full, Partial, Simple }
public enum ReferentialAction { Cascade, SetNull, SetDefault, Restrict, NoAction }
// DeferrableFirst: `DEFERRABLE INITIALLY DEFERRED` rather than `INITIALLY DEFERRED DEFERRABLE`.
public sealed record ConstraintCharacteristics(ConstraintTiming? Timing, bool? Deferrable, bool? Enforced, bool DeferrableFirst = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool DeferrableFirst { get => _deferrableFirst.Value; init => _deferrableFirst = new(value); } SqlSpelling<bool> _deferrableFirst = new(DeferrableFirst);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	/// <summary>
	/// PostgreSQL: CREATE TABLE. A foreign key or a CHECK written with neither ENFORCED nor NOT ENFORCED: <see cref="Enforced"/>
	/// is true, which the page names the default, and such a constraint has these characteristics even where no other is written.
	/// </summary>
	[Spelling] public bool EnforcedOmitted { get => _enforcedOmitted.Value; init => _enforcedOmitted = new(value); }
	SqlSpelling<bool> _enforcedOmitted;
}
public enum ConstraintTiming { InitiallyDeferred, InitiallyImmediate, Deferred, Immediate }

public abstract partial record AlterTableAction : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected AlterTableAction()
	{
	}

	public sealed record AddColumn(ColumnDefinition Column, bool ColumnKeyword = false) : AlterTableAction
	{
		[Spelling] public bool ColumnKeyword { get => _columnKeyword.Value; init => _columnKeyword = new(value); }
		SqlSpelling<bool> _columnKeyword = new(ColumnKeyword);
	}
	public sealed record AlterColumn(Identifier Column, AlterColumnAction Action, bool ColumnKeyword = false) : AlterTableAction
	{
		[Spelling] public bool ColumnKeyword { get => _columnKeyword.Value; init => _columnKeyword = new(value); }
		SqlSpelling<bool> _columnKeyword = new(ColumnKeyword);
	}
	// T-SQL: ALTER TABLE (Transact-SQL) writes no behavior, so it is null there; the standard's parser always sets it.
	public sealed partial record DropColumn(Identifier Column, DropBehavior? Behavior, bool ColumnKeyword = false) : AlterTableAction
	{
		[Spelling] public bool ColumnKeyword { get => _columnKeyword.Value; init => _columnKeyword = new(value); }
		SqlSpelling<bool> _columnKeyword = new(ColumnKeyword);
	}
	public sealed record AddConstraint(Constraint Constraint) : AlterTableAction;
	public sealed record AlterConstraint(QualifiedName Name, bool Enforced) : AlterTableAction;
	// T-SQL: ALTER TABLE (Transact-SQL) writes no behavior, so it is null there; the standard's parser always sets it.
	public sealed partial record DropConstraint(QualifiedName Name, DropBehavior? Behavior) : AlterTableAction;
	public sealed record AddPeriod(PeriodDefinition Period, SqlList<AddColumn> AddedColumns) : AlterTableAction;
	// T-SQL: ALTER TABLE (Transact-SQL). `DROP PERIOD FOR SYSTEM_TIME` writes no behavior, which the standard demands: the
	// behavior is null there, and each writer refuses the form its own grammar does not read.
	public sealed record DropPeriod(PeriodKind Kind, Identifier? ApplicationName, DropBehavior? Behavior) : AlterTableAction;
	public sealed record AddSystemVersioning : AlterTableAction;
	public sealed record DropSystemVersioning(DropBehavior Behavior) : AlterTableAction;
	public sealed record Extension(string Dialect, string Kind, SqlList<ISqlNode> Parts) : AlterTableAction;
}
public abstract partial record AlterColumnAction : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected AlterColumnAction()
	{
	}

	public sealed record SetDefault(Expression Value) : AlterColumnAction;
	public sealed record DropDefault : AlterColumnAction;
	public sealed record SetNotNull : AlterColumnAction;
	public sealed record DropNotNull : AlterColumnAction;
	public sealed record AddScope(QualifiedName Table) : AlterColumnAction;
	public sealed record DropScope(DropBehavior Behavior) : AlterColumnAction;
	public sealed partial record SetDataType(DataType Type) : AlterColumnAction;
	public sealed record SetIdentityGeneration(IdentityGeneration Generation, SqlList<SequenceOption> Options) : AlterColumnAction;
	public sealed record IdentityOptions(SqlList<SequenceOption> Options) : AlterColumnAction;
	public sealed record DropIdentity : AlterColumnAction;
	public sealed record DropExpression : AlterColumnAction;
}
public sealed record PeriodDefinition(PeriodKind Kind, Identifier? ApplicationName, Identifier BeginColumn, Identifier EndColumn) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum PeriodKind { SystemTime, ApplicationTime }
public enum DropBehavior { Cascade, Restrict }
// PostgreSQL: CREATE TABLE. `Temporary` is TEMPORARY or TEMP written alone, neither GLOBAL nor LOCAL.
public enum TableScope { GlobalTemporary, LocalTemporary, Temporary }
// PostgreSQL: CREATE TABLE. `Drop` is ON COMMIT DROP.
public enum TableCommitAction { Preserve, Delete, Drop }

/// <summary>BNF: grouping element families.</summary>
public abstract partial record GroupingElement : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected GroupingElement()
	{
	}

	public sealed partial record Ordinary(SqlList<Expression> Expressions, bool Parenthesized = false) : GroupingElement;
	public sealed record Rollup(SqlList<GroupingElement> Items) : GroupingElement;
	public sealed record Cube(SqlList<GroupingElement> Items) : GroupingElement;
	public sealed record Sets(SqlList<GroupingElement> Items) : GroupingElement;
	public sealed record Empty : GroupingElement;
}

/// <summary>BNF: MATCH_RECOGNIZE and row-pattern grammar. Kept separate from normal SQL expressions.</summary>
public abstract record RowPattern : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected RowPattern()
	{
	}

	public sealed record Variable(Identifier Name) : RowPattern;
	public sealed record StartAnchor : RowPattern;
	public sealed record EndAnchor : RowPattern;
	public sealed record Sequence(SqlList<RowPattern> Items) : RowPattern;
	public sealed record Alternation(SqlList<RowPattern> Items) : RowPattern;
	public sealed record Quantified(RowPattern Pattern, RowPatternQuantifier Quantifier) : RowPattern;
	public sealed record Parenthesized(RowPattern? Pattern) : RowPattern;
	public sealed record Excluded(RowPattern Pattern) : RowPattern;
	public sealed record Permute(SqlList<RowPattern> Items) : RowPattern;
}
public sealed record RowPatternQuantifier(RowPatternQuantifierKind Kind, int? Min = null, int? Max = null, bool Reluctant = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum RowPatternQuantifierKind { ZeroOrMore, OneOrMore, ZeroOrOne, Range, Exact }
public sealed record RowPatternClause(SqlList<Expression> PartitionBy, OrderByClause? OrderBy, SqlList<RowPatternMeasure> Measures, RowsPerMatch? RowsPerMatch, RowPatternSkip? AfterMatch, RowPatternInitial? Initial, RowPattern? Pattern, SqlList<RowPatternSubset> Subsets, SqlList<RowPatternDefinition> Definitions) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record RowPatternMeasure(Expression Expression, Identifier Name) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record RowPatternSubset(Identifier Name, SqlList<Identifier> Variables) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record RowPatternDefinition(Identifier Variable, Expression Condition) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum RowsPerMatch { One, All, AllShowEmpty, AllOmitEmpty, AllWithUnmatched }
public enum RowPatternInitial { Initial, Seek }
public sealed record RowPatternSkip(RowPatternSkipKind Kind, Identifier? Variable = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum RowPatternSkipKind { NextRow, PastLastRow, First, Last, Variable }

/// <summary>BNF: SQL/JSON path language. Separate expression language embedded in SQL.</summary>
public abstract record JsonPathExpression : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected JsonPathExpression()
	{
	}

	public sealed record Literal(string Text, JsonPathLiteralKind Kind) : JsonPathExpression;
	public sealed record Variable(JsonPathVariableKind Kind, Identifier? Name = null) : JsonPathExpression;
	public sealed record Unary(JsonPathUnaryOperator Operator, JsonPathExpression Operand) : JsonPathExpression;
	public sealed record Binary(JsonPathExpression Left, JsonPathBinaryOperator Operator, JsonPathExpression Right) : JsonPathExpression;
	public sealed record Access(JsonPathExpression Target, JsonPathAccessor Accessor) : JsonPathExpression;
	public sealed record Predicate(JsonPathPredicate Value) : JsonPathExpression;
	public sealed record Parenthesized(JsonPathExpression Value) : JsonPathExpression;
}
public enum JsonPathLiteralKind { String, Numeric, Other }
public enum JsonPathVariableKind { Context, Named, Current, Last }
public enum JsonPathUnaryOperator { Plus, Minus }
public enum JsonPathBinaryOperator { Add, Subtract, Multiply, Divide, Modulo }
public abstract record JsonPathAccessor : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected JsonPathAccessor()
	{
	}

	public sealed record Member(string Name, bool Quoted) : JsonPathAccessor
	{
		[Spelling] public bool Quoted { get => _quoted.Value; init => _quoted = new(value); }
		SqlSpelling<bool> _quoted = new(Quoted);
	}
	public sealed record WildcardMember : JsonPathAccessor;
	public sealed record Array(SqlList<JsonSubscript> Subscripts) : JsonPathAccessor;
	public sealed record WildcardArray : JsonPathAccessor;
	public sealed record Filter(JsonPathPredicate Predicate) : JsonPathAccessor;
	public sealed record Method(JsonMethod Value) : JsonPathAccessor;
}
public sealed record JsonSubscript(JsonPathExpression From, JsonPathExpression? To = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record JsonPathPredicate : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected JsonPathPredicate()
	{
	}

	public sealed record Exists(JsonPathExpression Expression) : JsonPathPredicate;
	public sealed record Comparison(JsonPathExpression Left, JsonPathComparisonOperator Operator, JsonPathExpression Right) : JsonPathPredicate
	{
		/// <summary>Which of the operators was written for <see cref="JsonPathComparisonOperator.NotEqual"/>: <c>&lt;&gt;</c>, the default, or <c>!=</c>.</summary>
		[Spelling] public JsonPathComparisonOperatorSpelling OperatorSpelling { get => _operatorSpelling.Value; init => _operatorSpelling = new(value); }
		SqlSpelling<JsonPathComparisonOperatorSpelling> _operatorSpelling;
	}
	public sealed record LikeRegex(JsonPathExpression Value, string Pattern, string? Flags) : JsonPathPredicate;
	public sealed record StartsWith(JsonPathExpression Value, JsonPathExpression Initial) : JsonPathPredicate;
	public sealed record IsUnknown(JsonPathPredicate Predicate) : JsonPathPredicate;
	public sealed record Not(JsonPathPredicate Predicate) : JsonPathPredicate;
	public sealed record And(SqlList<JsonPathPredicate> Items) : JsonPathPredicate;
	public sealed record Or(SqlList<JsonPathPredicate> Items) : JsonPathPredicate;
	public sealed record Parenthesized(JsonPathPredicate Predicate) : JsonPathPredicate;
}
/// <summary>The comparison operators of a JSON path, one member each whatever symbol is written (<see cref="JsonPathComparisonOperatorSpelling"/>).</summary>
public enum JsonPathComparisonOperator { Equal, NotEqual, Less, Greater, LessOrEqual, GreaterOrEqual }

/// <summary>
/// Which symbol is written for <see cref="JsonPathComparisonOperator.NotEqual"/>: <c>&lt;&gt;</c>, the default, or <c>!=</c>, which a
/// writer refuses beside any other operator.
/// </summary>
public enum JsonPathComparisonOperatorSpelling { LessGreater, Exclamation }
public sealed record JsonMethod(JsonMethodKind Kind, int? Precision = null, int? Scale = null, string? DateTimeTemplate = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum JsonMethodKind { Type, Size, Double, Ceiling, Floor, Abs, DateTime, KeyValue, BigInt, Boolean, Date, Decimal, Integer, Number, String, Time, TimeTz, Timestamp, TimestampTz }
public sealed record JsonPath(JsonPathMode Mode, JsonPathExpression Expression) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum JsonPathMode { Strict, Lax }

// --- JSON SQL structures ----------------------------------------------------
// Path is the standard's character string literal, a value like any other; T-SQL takes any value there
// (`JSON_VALUE (@j, @p)`), and its one-argument `JSON_QUERY (x)` has none, the one place Path is null.
// ContextFormat is the context item's `FORMAT JSON`.
public sealed record JsonApiCommon(Expression Context, Expression? Path, Identifier? PathName, SqlList<JsonArgument> Passing, JsonInputClause? ContextFormat = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record JsonArgument(Expression Value, Identifier Name, JsonInputClause? Format = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record JsonInputClause(JsonRepresentation Representation) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record JsonRepresentation(JsonEncoding? Encoding = null, string? ImplementationDefined = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum JsonEncoding { Utf8, Utf16, Utf32 }
public enum JsonPredicateType { Value, Array, Object, Scalar }
/// <summary>
/// <c>WITH UNIQUE [KEYS]</c> and <c>WITHOUT UNIQUE [KEYS]</c>, one member each whether <c>KEYS</c> is written or not
/// (<see cref="JsonKeyUniquenessSpelling"/>).
/// </summary>
public enum JsonKeyUniqueness { WithUniqueKeys, WithoutUniqueKeys }

/// <summary>Whether a key uniqueness constraint writes its noise word <c>KEYS</c>: it does by default.</summary>
public enum JsonKeyUniquenessSpelling { Keys, KeysOmitted }
public enum JsonExistsErrorBehavior { True, False, Unknown, Error }
public sealed record JsonTableDefinition(JsonApiCommon Common, SqlList<JsonTableColumn> Columns, JsonTablePlan? Plan, JsonTableErrorBehavior? OnError, bool Primitive = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record JsonTableColumn : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected JsonTableColumn()
	{
	}

	public sealed record Ordinality(Identifier Name) : JsonTableColumn;
	public sealed record Regular(Identifier Name, DataType Type, string? Path, JsonValueBehavior? OnEmpty, JsonValueBehavior? OnError) : JsonTableColumn;
	public sealed record Formatted(Identifier Name, DataType Type, JsonRepresentation? Format, string? Path, JsonWrapperBehavior? Wrapper, JsonQuotes? Quotes, JsonQueryBehavior? OnEmpty, JsonQueryBehavior? OnError) : JsonTableColumn
	{
		/// <summary>Which of the words was written: <c>WITH ARRAY WRAPPER</c>, the default, or <c>WITH WRAPPER</c>.</summary>
		[Spelling] public JsonWrapperBehaviorSpelling WrapperSpelling { get => _wrapperSpelling.Value; init => _wrapperSpelling = new(value); }
		SqlSpelling<JsonWrapperBehaviorSpelling> _wrapperSpelling;
	}
	public sealed record Nested(string Path, Identifier? Name, SqlList<JsonTableColumn> Columns, bool PathKeyword = false) : JsonTableColumn
	{
		[Spelling] public bool PathKeyword { get => _pathKeyword.Value; init => _pathKeyword = new(value); }
		SqlSpelling<bool> _pathKeyword = new(PathKeyword);
	}
	public sealed record Chaining(Identifier Name) : JsonTableColumn;
}
public abstract record JsonTablePlan : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected JsonTablePlan()
	{
	}

	public sealed record Name(Identifier Value) : JsonTablePlan;
	public sealed record Outer(Identifier Parent, JsonTablePlan Child) : JsonTablePlan;
	public sealed record Inner(Identifier Parent, JsonTablePlan Child) : JsonTablePlan;
	public sealed record Union(SqlList<JsonTablePlan> Items) : JsonTablePlan;
	public sealed record Cross(SqlList<JsonTablePlan> Items) : JsonTablePlan;
	public sealed record Default(JsonTableDefaultInnerOuter? InnerOuter, JsonTableDefaultUnionCross? UnionCross, bool UnionCrossFirst = false) : JsonTablePlan
	{
		[Spelling] public bool UnionCrossFirst { get => _unionCrossFirst.Value; init => _unionCrossFirst = new(value); }
		SqlSpelling<bool> _unionCrossFirst = new(UnionCrossFirst);
	}
	public sealed record Parenthesized(JsonTablePlan Value) : JsonTablePlan;
}
public enum JsonTableDefaultInnerOuter { Inner, Outer }
public enum JsonTableDefaultUnionCross { Union, Cross }
public enum JsonTableErrorBehavior { Error, Empty }
public abstract record JsonValueBehavior : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected JsonValueBehavior() { } public sealed record Error : JsonValueBehavior; public sealed record Null : JsonValueBehavior; public sealed record Default(Expression Value) : JsonValueBehavior; }
/// <summary>
/// <c>WITHOUT [ARRAY]</c> and <c>WITH [CONDITIONAL | UNCONDITIONAL] [ARRAY]</c>, one member each whether <c>ARRAY</c> is written or
/// not (<see cref="JsonWrapperBehaviorSpelling"/>). <c>WITH</c> alone, which means <c>WITH UNCONDITIONAL</c>, is a member of its own
/// still: a word left out where another may stand is not a spelling here.
/// </summary>
public enum JsonWrapperBehavior { WithoutArray, WithArray, WithConditionalArray, WithUnconditionalArray }

/// <summary>Whether a wrapper behavior writes its noise word <c>ARRAY</c>: it does by default.</summary>
public enum JsonWrapperBehaviorSpelling { Array, ArrayOmitted }
public enum JsonQuotesBehavior { Keep, Omit }
public enum JsonQueryBehavior { Error, Null, EmptyArray, EmptyObject }

// BNF: <JSON output clause>: `RETURNING t FORMAT JSON ENCODING UTF8`.
public sealed record JsonOutput(DataType Type, JsonRepresentation? Format = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// BNF: <JSON query quotes behavior>: `KEEP QUOTES ON SCALAR STRING`.
public sealed record JsonQuotes(JsonQuotesBehavior Behavior, bool OnScalarString) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool OnScalarString { get => _onScalarString.Value; init => _onScalarString = new(value); } SqlSpelling<bool> _onScalarString = new(OnScalarString);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// BNF: <JSON name and value>: `KEY k VALUE v`, `k VALUE v` or `k : v`, with the value's format.
public sealed record JsonMember(Expression Key, Expression Value, JsonMemberSyntax Syntax, JsonInputClause? Format = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public JsonMemberSyntax Syntax { get => _syntax.Value; init => _syntax = new(value); } SqlSpelling<JsonMemberSyntax> _syntax = new(Syntax);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum JsonMemberSyntax { KeyValue, Value, Colon }

// BNF: <JSON value expression> in an array constructor or aggregate, with its format.
public sealed record JsonElement(Expression Value, JsonInputClause? Format = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// BNF: <JSON constructor null clause>.
public enum JsonNullHandling { NullOnNull, AbsentOnNull }

// --- DML helper families ----------------------------------------------------
public abstract partial record InsertSource : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected InsertSource()
	{
	}

	public sealed record Subquery(Query Query) : InsertSource;
	public sealed record Values(SqlList<RowValue> Rows) : InsertSource;
	public sealed record DefaultValues : InsertSource;
}
public sealed record RowValue(SqlList<Expression> Items, bool RowKeyword = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool RowKeyword { get => _rowKeyword.Value; init => _rowKeyword = new(value); } SqlSpelling<bool> _rowKeyword = new(RowKeyword);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum OverrideKind { UserValue, SystemValue }

/// <summary>
/// What a data change statement gives back: PostgreSQL's <c>RETURNING</c> (<see cref="Returned"/>), T-SQL's <c>OUTPUT</c>
/// (<see cref="Output"/>). One slot on each statement, <c>Returning</c>, holds either.
/// </summary>
public abstract partial record ReturningClause : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected ReturningClause()
	{
	}

	/// <summary>
	/// PostgreSQL: Returning Data from Modified Rows. <c>RETURNING a, b * 2 AS c, *</c>, and PostgreSQL 18's
	/// <c>RETURNING WITH (OLD AS o, NEW AS n) …</c>, the names the old and the new row go by in the items.
	/// </summary>
	public sealed record Returned(SqlList<SelectColumn> Items, Identifier? OldAlias = null, Identifier? NewAlias = null) : ReturningClause;
}
public abstract partial record MergeClause : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected MergeClause()
	{
	}

	public Expression? Condition { get; init; }
	public sealed record Matched(MergeMatchedAction Action) : MergeClause;
	public sealed partial record NotMatched(MergeInsertAction Action) : MergeClause;
}
public abstract partial record MergeMatchedAction : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected MergeMatchedAction() { } public sealed record Update(SqlList<Assignment> Assignments) : MergeMatchedAction; public sealed record Delete : MergeMatchedAction; }
public sealed partial record MergeInsertAction(SqlList<Identifier> Columns, OverrideKind? Override, SqlList<Expression> Values) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// BNF: <set clause>, <multiple column assignment>. Parenthesized where the targets were written in brackets: `(a) = (1)` is not `a = (1)`.
public sealed partial record Assignment(SqlList<AssignmentTarget> Targets, Expression Value, bool Parenthesized = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// BNF: <set target>, <update target>, <mutated set clause>. Trigraphs are `??(` and `??)` around the index.
public sealed record AssignmentTarget(QualifiedName Name, Expression? Index = null, SqlList<Identifier>? MutationPath = null, bool Trigraphs = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool Trigraphs { get => _trigraphs.Value; init => _trigraphs = new(value); } SqlSpelling<bool> _trigraphs = new(Trigraphs);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record PeriodPortion(Identifier Name, Expression From, Expression To) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum IdentityRestart { Continue, Restart }

// --- Names and small value objects -----------------------------------------
//
// A value of two references: the first part, and the others, if any, in an array of their own, so a
// one-part name costs nothing beyond what holds it and its identifier. Its span is its parts' first to
// last; it stores none. default(QualifiedName) has no parts and is no name; the writer and the walker
// refuse it.

/// <summary>
/// A name of one part or several, <c>t</c>, <c>s.t</c>, <c>c.s.t</c>: a value of its first
/// <see cref="Identifier"/> and an array of the others, where there are any.
/// </summary>
/// <remarks>
/// <para>
/// A value and not a record, so that a name costs the record holding it no object of its own: a
/// one-part name is its identifier alone, and a longer one adds an array. A position that may be left
/// out is a <c>QualifiedName?</c>, null where nothing was written.
/// </para>
/// <para>
/// <c>default(QualifiedName)</c> has no parts and is no name: no parser builds one,
/// <see cref="SqlWriter"/> refuses to write one, and <see cref="SqlWalker"/> to walk one.
/// </para>
/// <para>
/// It stores no span of its own: <see cref="Span"/> runs from its first part's start to its last
/// part's end where both are known, and is unknown otherwise, and <see cref="ISqlSpan.Locate"/> keeps nothing.
/// Equality is its parts', which leave where they were written out of theirs.
/// </para>
/// </remarks>
public readonly record struct QualifiedName : ISqlNode
{
	readonly Identifier    _first;
	readonly Identifier[]? _rest;

	/// <summary>A one-part name.</summary>
	public QualifiedName(Identifier first)
	{
		_first = first ?? throw new ArgumentNullException(nameof(first));
	}

	/// <summary>
	/// A name of <paramref name="first"/> and the parts after it. The array is kept as it is, not
	/// copied: it is the name's from then on, and changing it changes the name.
	/// </summary>
	public QualifiedName(Identifier first, Identifier[]? rest)
	{
		_first = first ?? throw new ArgumentNullException(nameof(first));
		_rest  = rest is { Length: > 0 } ? rest : null;
	}

	/// <summary>A name of the parts of <paramref name="parts"/>, which has one at least.</summary>
	public QualifiedName(SqlList<Identifier> parts)
	{
		if (parts.IsEmpty)
			throw new ArgumentException("A name has a part at least.", nameof(parts));

		_first = parts[0];
		_rest  = parts.Count > 1 ? parts.AsSpan().Slice(1).ToArray() : null;
	}

	internal static QualifiedName Of(params Identifier[] parts)
	{
		return new(SqlList.From(parts));
	}

	/// <summary>How many parts the name has; none only for <c>default</c>.</summary>
	public int Count => _first is null ? 0 : 1 + (_rest?.Length ?? 0);

	/// <summary>The part at <paramref name="index"/>, the first at nought.</summary>
	public Identifier this[int index]
	{
		get
		{
			if (index == 0 && _first is not null)
				return _first;

			if (_rest is not null && (uint)(index - 1) < (uint)_rest.Length)
				return _rest[index - 1];

			throw new ArgumentOutOfRangeException(nameof(index));
		}
	}

	/// <summary>The first part: the catalog's or the schema's name where there are several, null only for <c>default</c>.</summary>
	public Identifier First => _first;

	/// <summary>The last part, the name itself; null only for <c>default</c>.</summary>
	public Identifier Last => _rest is { } rest ? rest[rest.Length - 1] : _first;

	/// <summary>
	/// The parts as a list, made on each call for a name of two parts or more. The indexer and
	/// <c>foreach</c> read them without making one.
	/// </summary>
	public SqlList<Identifier> Parts
	{
		get
		{
			if (_first is null)
				return default;

			var parts = new Identifier[1 + (_rest?.Length ?? 0)];

			parts[0] = _first;
			_rest?.CopyTo(parts, 1);

			return SqlList.Own(parts);
		}
	}

	/// <summary>
	/// From the first part's start to the last part's end, where a reading said where both were
	/// written; unknown otherwise, never a part of the extent.
	/// </summary>
	public SqlSpan Span
	{
		get
		{
			if (_first is null)
				return default;

			var first = _first.Span;

			if (_rest is null || !first.IsKnown)
				return first;

			var last = _rest[_rest.Length - 1].Span;

			if (!last.IsKnown || last.End < first.At)
				return default;

			return new SqlSpan(first.At, last.End - first.At);
		}
	}

	/// <summary>Keeps nothing: the span is the parts'.</summary>
	void ISqlSpan.Locate(int at, int length)
	{
	}

	public bool Equals(QualifiedName other)
	{
		if (!EqualityComparer<Identifier>.Default.Equals(_first, other._first))
			return false;

		return new SqlList<Identifier>(_rest).Equals(new SqlList<Identifier>(other._rest));
	}

	public override int GetHashCode()
	{
		return SqlHash.Finish(SqlHash.Add(SqlHash.Add(SqlHash.Start(Count), _first?.GetHashCode() ?? 0), new SqlList<Identifier>(_rest).GetHashCode()));
	}

	bool PrintMembers(System.Text.StringBuilder builder)
	{
		builder.Append("Parts = ");
		builder.Append(Parts.ToString());
		builder.Append(", Span = ");
		builder.Append(Span.ToString());

		return true;
	}

	public Enumerator GetEnumerator()
	{
		return new Enumerator(this);
	}

	/// <summary>What <c>foreach</c> over a name walks with.</summary>
	public struct Enumerator
	{
		readonly QualifiedName _name;
		int                    _at;

		internal Enumerator(QualifiedName name)
		{
			_name = name;
			_at   = -1;
		}

		public readonly Identifier Current => _name[_at];

		public bool MoveNext()
		{
			return ++_at < _name.Count;
		}
	}
}
public sealed record CharacterSetName(QualifiedName Name) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record CollationName(QualifiedName Name) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record AuthorizationIdentifier(Identifier Name) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record PathSpecification(SqlList<QualifiedName> Schemas) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// --- Temporal/table source --------------------------------------------------
public abstract partial record SystemTimeSpecification : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected SystemTimeSpecification()
	{
	}

	public sealed record AsOf(Expression Point) : SystemTimeSpecification;
	public sealed record Between(Expression From, Expression To, BetweenSymmetry? Symmetry) : SystemTimeSpecification;
	public sealed record FromTo(Expression From, Expression To) : SystemTimeSpecification;
}

// --- ALTER DOMAIN -----------------------------------------------------------
public abstract record AlterDomainAction : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected AlterDomainAction()
	{
	}

	public sealed record SetDefault(Expression Value) : AlterDomainAction;
	public sealed record DropDefault : AlterDomainAction;
	public sealed record AddConstraint(Constraint Constraint) : AlterDomainAction;
	public sealed record DropConstraint(QualifiedName Name) : AlterDomainAction;
}

// --- Views -----------------------------------------------------------------
public abstract record ViewSpecification : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected ViewSpecification()
	{
	}

	public sealed record Regular(SqlList<Identifier> Columns) : ViewSpecification;
	public sealed record Referenceable(QualifiedName TypeName, QualifiedName? Under, SqlList<ViewElement> Elements) : ViewSpecification;
}
public abstract record ViewElement : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected ViewElement() { } public sealed record SelfReference(Identifier Name, ReferenceGeneration? Generation) : ViewElement; public sealed record ColumnOption(Identifier Name, QualifiedName Scope) : ViewElement; }
public enum CheckOption { Cascaded, Local, Unqualified }

// --- Triggers ---------------------------------------------------------------
public enum TriggerTime { Before, After, InsteadOf }
public sealed record TriggerEvent(TriggerEventKind Kind, SqlList<Identifier> Columns) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum TriggerEventKind { Insert, Delete, Update }
public sealed record TransitionReference(TransitionKind Kind, Identifier Name, bool RowKeyword = false, bool AsKeyword = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool AsKeyword { get => _asKeyword.Value; init => _asKeyword = new(value); } SqlSpelling<bool> _asKeyword = new(AsKeyword); [Spelling] public bool RowKeyword { get => _rowKeyword.Value; init => _rowKeyword = new(value); } SqlSpelling<bool> _rowKeyword = new(RowKeyword);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum TransitionKind { OldRow, NewRow, OldTable, NewTable }
public sealed record TriggerAction(TriggerGranularity? Granularity, Expression? When, SqlList<Statement> Statements, bool AtomicBlock = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum TriggerGranularity { Row, Statement }

// --- UDT/routines/transforms ------------------------------------------------
public sealed record UserDefinedTypeDefinition(QualifiedName Name, QualifiedName? Under, TypeRepresentation? Representation, SqlList<UserTypeOption> Options, SqlList<MethodSpecification> Methods) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record TypeRepresentation : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected TypeRepresentation() { } public sealed record Type(DataType Value) : TypeRepresentation; public sealed record Members(SqlList<AttributeDefinition> Attributes) : TypeRepresentation; /* T-SQL: CREATE TYPE (Transact-SQL). `CREATE TYPE t AS TABLE (...)`, which the standard has no representation for. */ public sealed record Table(SqlList<TableElement> Elements) : TypeRepresentation; }
public sealed record AttributeDefinition(Identifier Name, DataType Type, Expression? Default, CollationName? Collation) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record UserTypeOption : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected UserTypeOption()
	{
	}

	public sealed record Instantiable(bool Value) : UserTypeOption;
	public sealed record Final(bool Value) : UserTypeOption;
	public sealed record Reference(UserTypeReference Representation) : UserTypeOption;
	public sealed record Cast(UserTypeCastKind Kind, Identifier FunctionName) : UserTypeOption;
}
public abstract record UserTypeReference : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected UserTypeReference() { } public sealed record Using(DataType Type) : UserTypeReference; public sealed record FromAttributes(SqlList<Identifier> Attributes) : UserTypeReference; public sealed record SystemGenerated : UserTypeReference; }
public enum UserTypeCastKind { ToRef, ToType, ToDistinct, ToSource }
public abstract record AlterTypeAction : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected AlterTypeAction() { } public sealed record AddAttribute(AttributeDefinition Attribute) : AlterTypeAction; public sealed record DropAttribute(Identifier Name) : AlterTypeAction; public sealed record AddMethod(MethodSpecification Method, bool Overriding) : AlterTypeAction; public sealed record DropMethod(MethodDesignator Method) : AlterTypeAction; }
public sealed record MethodSpecification(MethodModifier? Modifier, Identifier Name, SqlList<ParameterDefinition> Parameters, ReturnsDefinition Returns, QualifiedName? SpecificName, bool SelfAsResult, bool SelfAsLocator, SqlList<RoutineCharacteristic> Characteristics, bool Overriding = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum MethodModifier { Instance, Static, Constructor }
public sealed record MethodDesignator(MethodModifier? Modifier, Identifier Name, SqlList<DataType> ParameterTypes) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// BNF: <schema procedure>, <schema function>, <method specification designator>. StaticDispatch is <dispatch clause>.
public sealed partial record RoutineDefinition(RoutineKind Kind, QualifiedName Name, SqlList<ParameterDefinition> Parameters, ReturnsDefinition? Returns, SqlList<RoutineCharacteristic> Characteristics, RoutineBody Body, MethodModifier? MethodModifier = null, QualifiedName? ForType = null, bool StaticDispatch = false, bool SpecificMethod = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// PostgreSQL: DROP AGGREGATE, COMMENT. `Aggregate` is an aggregate function; its designator's parameters are never
// null, and an empty list is `(*)`, an aggregate of no argument.
public enum RoutineKind { Routine, Procedure, Function, Method, Aggregate }
// BNF: <SQL parameter declaration>. Locator is <locator indication>, `AS LOCATOR`.
// T-SQL: CREATE PROCEDURE, CREATE FUNCTION (Transact-SQL). `ReadOnly`, `Varying` and `Nullable` are T-SQL's;
// its `OUTPUT` is `ParameterMode.Out` and needs nothing of its own.
public sealed partial record ParameterDefinition(ParameterMode? Mode, Identifier? Name, DataType Type, bool Result, Expression? Default, bool Locator = false, bool ReadOnly = false, bool Varying = false, bool? Nullable = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// PostgreSQL: CREATE FUNCTION. `Variadic` is `VARIADIC`, a last parameter that takes the rest of the arguments as an array.
public enum ParameterMode { In, Out, InOut, Variadic }
// BNF: <returns clause>, <returns type>, <result cast>. `RETURNS TABLE` with no columns is TableKeyword alone.
public sealed partial record ReturnsDefinition(DataType? Type, SqlList<FieldDefinition>? TableColumns, bool OnlyPassThrough = false) : ISqlNode
{
	SqlLocation _location;
	Type EqualityContract => SqlLocation.Guard(GetType());
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	public bool TableKeyword { get; init; }
	public bool Locator { get; init; }
	public DataType? CastFrom { get; init; }
	public bool CastFromLocator { get; init; }
}
public abstract record RoutineCharacteristic : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected RoutineCharacteristic()
	{
	}

	public sealed record Language(string Name) : RoutineCharacteristic;
	public sealed record ParameterStyle(ParameterStyleKind Style) : RoutineCharacteristic;
	public sealed record Specific(QualifiedName Name) : RoutineCharacteristic;
	public sealed record Deterministic(bool Value) : RoutineCharacteristic;
	public sealed record DataAccess(SqlDataAccess Value) : RoutineCharacteristic;
	public sealed record NullCall(NullCallMode Value) : RoutineCharacteristic;
	public sealed record DynamicResultSets(int Maximum) : RoutineCharacteristic;
	public sealed record SavepointLevel(SavepointLevelKind Value) : RoutineCharacteristic;
	// BNF: `NAME <external routine name>`. Name is written as it stands, quotes included: `NAME x` and `NAME 'x'` differ.
	public sealed record ExternalName(string Name) : RoutineCharacteristic;
}
public enum ParameterStyleKind { Sql, General }
public enum SqlDataAccess { NoSql, ContainsSql, ReadsSqlData, ModifiesSqlData }
public enum NullCallMode { ReturnsNullOnNullInput, CalledOnNullInput }
public enum SavepointLevelKind { New, Old }
public abstract partial record RoutineBody : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected RoutineBody()
	{
	}

	// BNF: <SQL routine spec>: the rights it runs with and one <SQL procedure statement>.
	public sealed record Sql(Statement Statement, SqlSecurity? Security = null) : RoutineBody;
	// BNF: <external body reference>. Name is the <external routine name> as written, quotes included.
	public sealed record External(string? Name, ParameterStyleKind? ParameterStyle, TransformGroupSpecification? TransformGroup, ExternalSecurity? Security) : RoutineBody;
	public sealed record PolymorphicTableFunction(PolymorphicTableFunctionBody Body) : RoutineBody;
}
public enum SqlSecurity { Invoker, Definer }
public enum ExternalSecurity { Definer, Invoker, ImplementationDefined }
// PrivateParameters is null where no `PRIVATE` was written; PrivateDataKeyword is `PRIVATE DATA`.
public sealed record PolymorphicTableFunctionBody(SqlList<ParameterDefinition>? PrivateParameters, RoutineDesignator? Describe, RoutineDesignator? Start, RoutineDesignator Fulfill, RoutineDesignator? Finish, bool PrivateDataKeyword = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool PrivateDataKeyword { get => _privateDataKeyword.Value; init => _privateDataKeyword = new(value); } SqlSpelling<bool> _privateDataKeyword = new(PrivateDataKeyword);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// Parameters is null where no brackets were written. The standard's and T-SQL's designators name the types alone, each a
// parameter with no mode and no name; PostgreSQL's function_with_argtypes may say a mode and a name beside the type.
public sealed record RoutineDesignator(RoutineKind Kind, QualifiedName Name, SqlList<ParameterDefinition>? Parameters = null, QualifiedName? ForType = null, bool SpecificKeyword = false, MethodModifier? MethodModifier = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum AlterRoutineBehavior { Restrict }

public sealed record TranslationSource(QualifiedName? Existing, RoutineDesignator? Routine) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record OrderingDefinition(OrderingForm Form, OrderingCategory Category) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum OrderingForm { EqualsOnly, Full }
public abstract record OrderingCategory : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected OrderingCategory() { } public sealed record Relative(RoutineDesignator Function) : OrderingCategory; public sealed record Map(RoutineDesignator Function) : OrderingCategory; public sealed record State(QualifiedName? SpecificName) : OrderingCategory; }
public sealed record TransformGroup(Identifier Name, SqlList<TransformElement> Elements) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record TransformElement(TransformDirection Direction, RoutineDesignator Function) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum TransformDirection { ToSql, FromSql }
public sealed record TransformAlterGroup(Identifier Name, SqlList<TransformAlterAction> Actions) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record TransformAlterAction(bool Add, SqlList<TransformElement> Elements, SqlList<TransformDirection> DropKinds, DropBehavior? Behavior) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record TransformDropTarget : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected TransformDropTarget() { } public sealed record All : TransformDropTarget; public sealed record Group(Identifier Name) : TransformDropTarget; }
public sealed record TransformGroupSpecification(Identifier? SingleGroup, SqlList<TransformGroupForType> Groups) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// BNF: <group specification>, a transform group for a type.
public sealed record TransformGroupForType(Identifier Group, QualifiedName Type) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// --- Sequences --------------------------------------------------------------
public abstract partial record SequenceOption : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected SequenceOption()
	{
	}

	public sealed record DataTypeOption(DataType Type) : SequenceOption;
	public sealed partial record Start(Expression Value) : SequenceOption;
	public sealed partial record Increment(Expression Value) : SequenceOption;
	public sealed record Max(Expression? Value, bool No = false) : SequenceOption;
	public sealed record Min(Expression? Value, bool No = false) : SequenceOption;
	public sealed record Cycle(bool Value) : SequenceOption;
	public sealed partial record Restart(Expression? Value) : SequenceOption;
}

// --- Privileges/roles -------------------------------------------------------
public abstract record GrantBody : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected GrantBody()
	{
	}

	// T-SQL: GRANT (Transact-SQL). `Object` is nullable because T-SQL's `ON` is optional — a server
	// permission is granted to a principal and names nothing — and `AsPrincipal` is its `AS p`, which is
	// not `GrantedBy`: that is the standard's `GRANTED BY { CURRENT_USER | CURRENT_ROLE }`, an enum of
	// two, where this is a principal's name.
	public sealed record Privileges(SqlList<Privilege> Items, PrivilegeObject? Object, SqlList<Grantee> Grantees, bool HierarchyOption, bool GrantOption, Grantor? GrantedBy, Identifier? AsPrincipal = null) : GrantBody;
	public sealed record Roles(SqlList<Identifier> Names, SqlList<Grantee> Grantees, bool AdminOption, Grantor? GrantedBy) : GrantBody;
}
public abstract record RevokeBody : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected RevokeBody()
	{
	}

	// T-SQL: REVOKE (Transact-SQL). `Object` and `AsPrincipal` are as GrantBody's. `Behavior` is nullable
	// because T-SQL writes CASCADE or nothing where the standard always writes one of the two words, and
	// `To` is the page's other spelling: it publishes `{ TO | FROM }` for the same clause, and FROM is
	// the standard's, so the flag marks the deviation and not the norm.
	public sealed record Privileges(RevokeOption? Option, SqlList<Privilege> Items, PrivilegeObject? Object, SqlList<Grantee> Grantees, Grantor? GrantedBy, DropBehavior? Behavior, Identifier? AsPrincipal = null, bool To = false) : RevokeBody
	{
		[Spelling] public bool To { get => _to.Value; init => _to = new(value); }
		SqlSpelling<bool> _to = new(To);
	}
	public sealed record Roles(bool AdminOptionFor, SqlList<Identifier> Names, SqlList<Grantee> Grantees, Grantor? GrantedBy, DropBehavior Behavior) : RevokeBody;
}
// BNF: <action>. PrivilegeKind is written by TransactSql/permissions.py, in SqlAst.Permissions.cs,
// because T-SQL's members are its permission catalogue (D148).
// T-SQL: GRANT (Transact-SQL). `Abbreviated` is the page's shorter word for the same permission: `ALL`
// for ALL PRIVILEGES and `EXEC` for EXECUTE. It has no text on any other kind, and the writer refuses
// it there.
public sealed record Privilege(PrivilegeKind Kind, SqlList<Identifier> Columns, SqlList<RoutineDesignator> Methods, bool Abbreviated = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool Abbreviated { get => _abbreviated.Value; init => _abbreviated = new(value); } SqlSpelling<bool> _abbreviated = new(Abbreviated);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// What a privilege is ON: the standard's <object name>, or T-SQL's securable written with its class. Two
// members rather than one record with a nullable class, so that a class beside the standard's kind word,
// its TABLE or its routine -- a node with no text -- cannot be built (Igor, D148).
public abstract record PrivilegeObject : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected PrivilegeObject()
	{
	}

	// BNF: <object name>. TableKeyword says `ON TABLE t` rather than `ON t`.
	// T-SQL: GRANT Object Permissions (Transact-SQL). `ON t`, with no class written, which T-SQL reads as
	// OBJECT. `Columns` is the column list that page lets follow the SECURABLE — `ON t (a, b)` — and not
	// only a permission, which is `Privilege.Columns`. The engine reads both and objects afterwards where
	// both are written (1019), so the tree holds them apart.
	public sealed record Named(PrivilegeObjectKind Kind, QualifiedName Name, RoutineDesignator? Routine = null, bool TableKeyword = false, SqlList<Identifier>? Columns = null) : PrivilegeObject
	{
		[Spelling] public bool TableKeyword { get => _tableKeyword.Value; init => _tableKeyword = new(value); }
		SqlSpelling<bool> _tableKeyword = new(TableKeyword);
	}

	// T-SQL: GRANT (Transact-SQL). `ON class::securable`, `SCHEMA::s`; `OBJECT::t` is the class written out.
	// The grammar reads a column list after any class, `ON SCHEMA::s (c1)`, which the engine objects to
	// afterwards (1019), so `Columns` is here too.
	public sealed record Classed(SecurableClass Class, QualifiedName Name, SqlList<Identifier>? Columns = null) : PrivilegeObject;
}
public enum PrivilegeObjectKind { Table, Domain, Collation, CharacterSet, Translation, Type, Sequence, Routine }
// T-SQL: GRANT (Transact-SQL). `Null` is the `NULL` the engine reads anywhere among the principals of GRANT,
// DENY and REVOKE (and refuses after AS), which the standard has no word for.
public abstract record Grantee : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected Grantee() { } public sealed record Public : Grantee; public sealed record Identifier(AuthorizationIdentifier Value) : Grantee; public sealed record Null : Grantee; }
public enum Grantor { CurrentUser, CurrentRole }
public enum RevokeOption { GrantOptionFor, HierarchyOptionFor }

// --- Cursors/dynamic SQL/descriptors ---------------------------------------
// BNF: <cursor name> (a <local qualified name>, `MODULE.c`), <extended cursor name>, and a dynamic cursor's <scope option>.
// Name is null where the cursor is named by an extended name alone, `GLOBAL :c`.
public sealed record CursorReference(QualifiedName? Name, Expression? ExtendedName = null, bool Ptf = false, bool Global = false, bool Local = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// T-SQL: DECLARE CURSOR, SET @local_variable (Transact-SQL). The extended form's words after CURSOR are
// properties here rather than records of their own: `Scope` is `LOCAL | GLOBAL`, `Type` the cursor's kind
// (`STATIC | KEYSET | DYNAMIC | FAST_FORWARD`, a different axis from the standard's sensitivity, which is
// why STATIC is not Insensitive), `Concurrency` is `READ_ONLY | SCROLL_LOCKS | OPTIMISTIC`, and
// `TypeWarning` is `TYPE_WARNING`. `ForwardOnly` is the word `FORWARD_ONLY` written where the standard
// writes `NO SCROLL`: one meaning, two words, so Scrollability stays NoScroll and the flag says which
// was written.
public sealed partial record CursorProperties(CursorSensitivity? Sensitivity, CursorScrollability? Scrollability, CursorHoldability? Holdability, CursorReturnability? Returnability) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	public CursorScope? Scope { get; init; }
	public CursorType? Type { get; init; }
	public CursorConcurrency? Concurrency { get; init; }
	public bool TypeWarning { get; init; }
	[Spelling] public bool ForwardOnly { get => _forwardOnly.Value; init => _forwardOnly = new(value); }
	SqlSpelling<bool> _forwardOnly;

	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum CursorSensitivity { Sensitive, Insensitive, Asensitive }
public enum CursorScrollability { Scroll, NoScroll }
public enum CursorHoldability { WithHold, WithoutHold }
public enum CursorReturnability { WithReturn, WithoutReturn }
// T-SQL: DECLARE CURSOR (Transact-SQL). `UpdatabilityBeforeOptions` says which of the query's `OPTION (…)`
// and the cursor's `FOR UPDATE` was written first, which the engine reads either way round. It is a flag
// about two children of this node — the Select whose OPTION it is, and the updatability beside it — and not
// about a sibling's text, which is why it is allowed to live here.
public abstract record CursorSource : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected CursorSource() { } public sealed record Query(Statement.Select Select, UpdatabilityClause? Updatability, bool UpdatabilityBeforeOptions = false) : CursorSource { [Spelling] public bool UpdatabilityBeforeOptions { get => _updatabilityBeforeOptions.Value; init => _updatabilityBeforeOptions = new(value); } SqlSpelling<bool> _updatabilityBeforeOptions = new(UpdatabilityBeforeOptions); } public sealed record Prepared(StatementReference Statement) : CursorSource; }
// T-SQL: DECLARE CURSOR (Transact-SQL). `Underscored` is `READ_ONLY`, which the ISO form of that page
// publishes where the standard and T-SQL's `SET @c = CURSOR` write `READ ONLY`.
public sealed record UpdatabilityClause(bool ReadOnly, SqlList<Identifier> UpdateColumns, bool Underscored = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span; [Spelling] public bool Underscored { get => _underscored.Value; init => _underscored = new(value); } SqlSpelling<bool> _underscored = new(Underscored);
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed partial record FetchOrientation(FetchOrientationKind Kind, Expression? Offset = null) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
// PostgreSQL: FETCH. `Forward` and `Backward` are PostgreSQL's, a count or ALL after them; the bare words are `Next` and
// `Prior` spelled so (`FetchOrientation.KindSpelling`).
public enum FetchOrientationKind { Next, Prior, First, Last, Absolute, Relative, Forward, Backward }
public abstract record CursorAllocationSource : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected CursorAllocationSource() { } public sealed record Prepared(StatementReference Statement) : CursorAllocationSource; public sealed record Routine(RoutineDesignator Designator) : CursorAllocationSource; }
public sealed record StatementReference(Identifier? Name, Expression? ExtendedName = null, bool Global = false, bool Local = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record DescriptorReference(Identifier? Name, Expression? ExtendedName = null, bool Ptf = false, bool Global = false, bool Local = false) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record DescriptorGet : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected DescriptorGet() { } public sealed record Header(SqlList<DescriptorRead> Items) : DescriptorGet; public sealed record Value(Expression Index, SqlList<DescriptorRead> Items) : DescriptorGet; }
public abstract record DescriptorSet : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected DescriptorSet() { } public sealed record Header(SqlList<DescriptorWrite> Items) : DescriptorSet; public sealed record Value(Expression Index, SqlList<DescriptorWrite> Items) : DescriptorSet; }
public sealed record DescriptorRead(Expression Target, DescriptorItem Item) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record DescriptorWrite(DescriptorItem Item, Expression Value) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum DescriptorItem { Count, KeyType, DynamicFunction, DynamicFunctionCode, TopLevelCount, Cardinality, CharacterSetCatalog, CharacterSetName, CharacterSetSchema, CollationCatalog, CollationName, CollationSchema, Data, DatetimeIntervalCode, DatetimeIntervalPrecision, Degree, Indicator, KeyMember, Length, Level, Name, Nullable, NullOrdering, OctetLength, ParameterMode, ParameterOrdinalPosition, ParameterSpecificCatalog, ParameterSpecificName, ParameterSpecificSchema, Precision, ReturnedCardinality, ReturnedLength, ReturnedOctetLength, Scale, ScopeCatalog, ScopeName, ScopeSchema, SortDirection, Type, Unnamed, UserDefinedTypeCatalog, UserDefinedTypeName, UserDefinedTypeSchema, UserDefinedTypeCode }
public abstract record DescriptorCopy : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected DescriptorCopy() { } public sealed record Whole(DescriptorReference Source, DescriptorReference Target) : DescriptorCopy; public sealed record Item(DescriptorReference Source, Expression SourceIndex, SqlList<DescriptorCopyOption> Options, DescriptorReference Target, Expression TargetIndex) : DescriptorCopy; }
public enum DescriptorCopyOption { Name, Type, Data }
public abstract record DescribeBody : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected DescribeBody() { } public sealed record Input(StatementReference Statement, DescriptorReference Descriptor, bool? WithNesting, bool SqlKeyword = false) : DescribeBody { [Spelling] public bool SqlKeyword { get => _sqlKeyword.Value; init => _sqlKeyword = new(value); } SqlSpelling<bool> _sqlKeyword = new(SqlKeyword); } public sealed record Output(DescribeObject Object, DescriptorReference Descriptor, bool? WithNesting, bool OutputKeyword, bool SqlKeyword = false) : DescribeBody { [Spelling] public bool SqlKeyword { get => _sqlKeyword.Value; init => _sqlKeyword = new(value); } SqlSpelling<bool> _sqlKeyword = new(SqlKeyword); [Spelling] public bool OutputKeyword { get => _outputKeyword.Value; init => _outputKeyword = new(value); } SqlSpelling<bool> _outputKeyword = new(OutputKeyword); } }
public abstract record DescribeObject : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected DescribeObject() { } public sealed record Statement(StatementReference Value) : DescribeObject; public sealed record Cursor(CursorReference Value) : DescribeObject; }
public abstract record DynamicArguments : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected DynamicArguments() { } public sealed record Values(SqlList<Expression> Items) : DynamicArguments; public sealed record Descriptor(DescriptorReference Value, bool SqlKeyword) : DynamicArguments { [Spelling] public bool SqlKeyword { get => _sqlKeyword.Value; init => _sqlKeyword = new(value); } SqlSpelling<bool> _sqlKeyword = new(SqlKeyword); } }

// --- Transactions/connections ---------------------------------------------
public abstract partial record TransactionMode : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected TransactionMode() { } public sealed record Isolation(IsolationLevel Level) : TransactionMode; public sealed record Access(TransactionAccess Mode) : TransactionMode; public sealed record DiagnosticsSize(Expression Size) : TransactionMode; }
// T-SQL: SET TRANSACTION ISOLATION LEVEL (Transact-SQL). `Snapshot` is T-SQL's.
public enum IsolationLevel { ReadUncommitted, ReadCommitted, RepeatableRead, Serializable, Snapshot }
public enum TransactionAccess { ReadOnly, ReadWrite }
public abstract record ConstraintTarget : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected ConstraintTarget() { } public sealed record All : ConstraintTarget; public sealed record Names(SqlList<QualifiedName> Values) : ConstraintTarget; }
public enum ChainMode { Chain, NoChain }
public sealed record ConnectionTarget(Expression? Server, Expression? Name, Expression? User, bool Default) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public abstract record ConnectionObject : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected ConnectionObject() { } public sealed record Default : ConnectionObject; public sealed record Named(Expression Name) : ConnectionObject; }
public abstract record DisconnectObject : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected DisconnectObject() { } public sealed record Connection(ConnectionObject Value) : DisconnectObject; public sealed record All : DisconnectObject; public sealed record Current : DisconnectObject; }
public sealed record TransformGroupCharacteristic(bool DefaultGroup, QualifiedName? ForType, Expression Value) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// --- Diagnostics ------------------------------------------------------------

// BNF: <SQL diagnostics information>: a statement's items, a condition's items, or all of either.
public abstract record DiagnosticsInformation : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected DiagnosticsInformation()
	{
	}

	public sealed record Statement(SqlList<StatementInformationItem> Items) : DiagnosticsInformation;
	public sealed record Condition(Expression Number, SqlList<ConditionInformationItem> Items) : DiagnosticsInformation;

	// BNF: <all information>, `:t = ALL CONDITION 1`; Qualifier null where none was written.
	public sealed record All(Expression Target, AllInformationQualifier? Qualifier, Expression? ConditionNumber = null) : DiagnosticsInformation;
}
public sealed record StatementInformationItem(Expression Target, StatementInformationItemName Name) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public sealed record ConditionInformationItem(Expression Target, ConditionInformationItemName Name) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum AllInformationQualifier { Statement, Condition }
public enum StatementInformationItemName { Number, More, CommandFunction, CommandFunctionCode, DynamicFunction, DynamicFunctionCode, RowCount, TransactionsCommitted, TransactionsRolledBack, TransactionActive }
public enum ConditionInformationItemName { CatalogName, ClassOrigin, ColumnName, ConditionNumber, ConnectionName, ConstraintCatalog, ConstraintName, ConstraintSchema, CursorName, MessageLength, MessageOctetLength, MessageText, ParameterMode, ParameterName, ParameterOrdinalPosition, ReturnedSqlstate, RoutineCatalog, RoutineName, RoutineSchema, SchemaName, ServerName, SpecificName, SubclassOrigin, TableName, TriggerCatalog, TriggerName, TriggerSchema }

// --- SQL conditions / WHENEVER ---------------------------------------------
public abstract record SqlCondition : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected SqlCondition() { } public sealed record Major(SqlConditionMajor Value) : SqlCondition; public sealed record State(string ClassCode, string? SubclassCode) : SqlCondition; public sealed record Constraint(QualifiedName Name) : SqlCondition; }
public enum SqlConditionMajor { Exception, Warning, NotFound }
public abstract record ConditionAction : ISqlNode { SqlLocation _location; public SqlSpan Span => _location.Span; void ISqlSpan.Locate(int at, int length) { _location = new SqlLocation(new SqlSpan(at, length)); } private protected ConditionAction() { } public sealed record Continue : ConditionAction; public sealed record GoTo(string Target, bool TwoWordKeyword) : ConditionAction { [Spelling] public bool TwoWordKeyword { get => _twoWordKeyword.Value; init => _twoWordKeyword = new(value); } SqlSpelling<bool> _twoWordKeyword = new(TwoWordKeyword); } }

// --- Embedded SQL -----------------------------------------------------------
/// <summary>BNF: embedded SQL host-program sections. Kept out of the core SQL families.</summary>
public abstract record EmbeddedSql : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected EmbeddedSql()
	{
	}

	public sealed record Statement(EmbeddedPrefix Prefix, DotGram.Sql.Ast.Statement Value, EmbeddedTerminator? Terminator) : EmbeddedSql;
	public sealed record DeclareSection(EmbeddedPrefix Prefix, CharacterSetName? CharacterSet, SqlList<HostDeclaration> Declarations, EmbeddedTerminator? Terminator, EmbeddedPrefix? EndPrefix = null, EmbeddedTerminator? EndTerminator = null) : EmbeddedSql;
	public sealed record Authorization(EmbeddedAuthorization Value) : EmbeddedSql;
	public sealed record Path(PathSpecification Value) : EmbeddedSql;
	public sealed record Transform(TransformGroupSpecification Value) : EmbeddedSql;
	public sealed record Collation(SqlList<ModuleCollation> Values) : EmbeddedSql;
}
public enum EmbeddedPrefix { ExecSql, AmpersandSqlParen }
public enum EmbeddedTerminator { EndExec, Semicolon, RightParen }
public abstract record HostDeclaration : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected HostDeclaration()
	{
	}

	public sealed record Ada(string Text) : HostDeclaration;
	public sealed record C(string Text) : HostDeclaration;
	public sealed record Cobol(string Text) : HostDeclaration;
	public sealed record Fortran(string Text) : HostDeclaration;
	public sealed record Mumps(string Text) : HostDeclaration;
	public sealed record Pascal(string Text) : HostDeclaration;
	public sealed record Pli(string Text) : HostDeclaration;
}
public sealed record EmbeddedAuthorization(QualifiedName? Schema, AuthorizationIdentifier? Authorization, EmbeddedStaticMode? StaticMode) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}
public enum EmbeddedStaticMode { StaticOnly, StaticAndDynamic }
public sealed record ModuleCollation(CollationName Collation, SqlList<CharacterSetName> CharacterSets) : ISqlNode { SqlLocation _location; Type EqualityContract => SqlLocation.Guard(GetType()); public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}
}

// --- SQL-client modules -----------------------------------------------------

// BNF: <SQL-client module definition>: its name and character set, language, authorization, path, transform groups,
// collations, temporary tables, and what it contains.
public sealed record SqlClientModule : ISqlNode
{
	SqlLocation _location;
	Type EqualityContract => SqlLocation.Guard(GetType());
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	public Identifier? Name { get; init; }
	public CharacterSetName? NamesAre { get; init; }
	public required string Language { get; init; }
	public required EmbeddedAuthorization Authorization { get; init; }
	public PathSpecification? Path { get; init; }
	public TransformGroupSpecification? TransformGroup { get; init; }
	public SqlList<ModuleCollation> Collations { get; init; } = [];
	public SqlList<Statement.DeclareLocalTemporaryTable> TemporaryTables { get; init; } = [];
	public SqlList<ModuleContent> Contents { get; init; } = [];
}

// BNF: <module contents>: a cursor declared, statically or dynamically, or an <externally-invoked procedure>.
public abstract record ModuleContent : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected ModuleContent()
	{
	}

	public sealed record Cursor(Statement.DeclareCursor Declaration) : ModuleContent;
	public sealed record Procedure(Identifier Name, SqlList<HostParameterDeclaration> Parameters, Statement Body) : ModuleContent;
}

// BNF: <host parameter declaration>: a host parameter with its type, or the status parameter SQLSTATE.
public abstract record HostParameterDeclaration : ISqlNode
{
	SqlLocation _location;
	public SqlSpan Span => _location.Span;
	void ISqlSpan.Locate(int at, int length)
	{
		_location = new SqlLocation(new SqlSpan(at, length));
	}

	private protected HostParameterDeclaration()
	{
	}

	public sealed record Parameter(Identifier Name, DataType Type, bool Locator = false) : HostParameterDeclaration;
	public sealed record Status : HostParameterDeclaration;
}

// --- Misc ------------------------------------------------------------------
public enum PassThroughMode { PassThrough, NoPassThrough }
public enum TableSemantics { Row, Set }
public enum TablePruning { PruneOnEmpty, KeepOnEmpty }
public enum PadCharacteristic { NoPad, PadSpace }
