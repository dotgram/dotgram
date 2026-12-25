using System;

using DotGram.Sql.Ast;
using DotGram.Sql.TransactSql;

using Xunit;

namespace DotGram.Sql.Tests;

using Expression = DotGram.Sql.Ast.Expression;
using Identifier = DotGram.Sql.Ast.Identifier;
using LiteralValue = DotGram.Sql.Ast.LiteralValue;
using QualifiedName = DotGram.Sql.Ast.QualifiedName;
using Query = DotGram.Sql.Ast.Query;
using Statement = DotGram.Sql.Ast.Statement;

/// <summary>
/// The writer for the remainder of the DDL statements: each tree written and read back by TransactSqlParser to the
/// same tree, and every tree whose text would read back as another refused.
/// </summary>
public sealed class DdlRemainderWriterTests
{
	static Identifier Name(string text)
	{
		return new Identifier(text);
	}

	static QualifiedName Qualified(string text)
	{
		return new QualifiedName([Name(text)]);
	}

	static Expression Ref(string word)
	{
		return new Expression.Reference(Qualified(word));
	}

	static Expression Number(string text)
	{
		return new LiteralValue.Numeric(text, NumericLiteralKind.DecimalInteger);
	}

	static Expression Text(string text)
	{
		return new LiteralValue.String(text);
	}

	static Option Set(string name, Expression? value = null)
	{
		return new Option(Name(name), value, []);
	}

	static IndexDefinition Index(params Option[] options)
	{
		return new IndexDefinition(Name("i")) { Columns = [new IndexElement(Ref("a"))], Options = [.. options] };
	}

	static Statement Tree(string which)
	{
		return which switch
		{
			"CREATE INDEX unbracketed" => new Statement.CreateIndex(Qualified("t"), Index(Set("PAD_INDEX"), Set("FILLFACTOR", Number("80"))) with { OptionsUnbracketed = true }),
			"CREATE INDEX unbracketed one word" => new Statement.CreateIndex(Qualified("t"), Index(Set("SORTED_DATA_REORG")) with { OptionsUnbracketed = true }),
			"CREATE FULLTEXT INDEX every option" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k"))
			{
				Options =
				[
					Set("CHANGE_TRACKING", Ref("MANUAL")) with { EqualsOmitted = true },
					new Option(Name("NO"), null, []) { Words = [Name("POPULATION")] },
					Set("STOPLIST", Ref("SYSTEM")),
					new Option(Name("SEARCH"), Ref("p"), []) { Words = [Name("PROPERTY"), Name("LIST")], EqualsOmitted = true },
				],
			},
			"ALTER FULLTEXT INDEX DROP with no population" => new Statement.AlterFullTextIndex(Qualified("t"), new FullTextAlteration.DropColumns([Name("c")]) { Options = [NoPopulation()] }),
			"CTAS a name of three words" => new Statement.CreateTable
			{
				Name     = Qualified("t"),
				Contents = new TableContents.AsQuery([], Select(), null) { BracketsOmitted = true },
				Options  = [new Option(Name("CLUSTERED"), null, []) { Words = [Name("COLUMNSTORE"), Name("INDEX")] }],
			},
			"CREATE SPATIAL INDEX brackets" => Spatial(
				Set("BOUNDING_BOX", new Expression.Row([new LiteralValue.Numeric("-1.5", NumericLiteralKind.Decimal), Number("0"), Number("500"), Number("200")])),
				new Option(Name("GRIDS"), null, [Set("LEVEL_1", Ref("HIGH")), Set("LEVEL_2", Ref("LOW"))])),
			"CREATE SELECTIVE XML INDEX" => new Statement.CreateSelectiveXmlIndex(Qualified("t"), Name("sxi"), Name("c"),
				[
					new PromotedPath(Name("p1"), Str("/a")) { Hints = [new PathHint.XQuery(Str("xs:string"), (LiteralValue.Numeric)Number("5")), new PathHint.Singleton()] },
					new PromotedPath(Name("p2"), Str("/b")) { Hints = [new PathHint.Sql(new DataType.Character(CharacterTypeKind.NationalCharacterVarying, 10) { KindSpelling = CharacterTypeSpelling.Nvarchar })] },
				])
			{
				XmlNamespaces = [new XmlNamespace(Text("urn:a"), Name("ns"))],
				Options       = [Set("PAD_INDEX", Ref("ON"))],
			},
			"ALTER INDEX paths" => new Statement.AlterIndex(Qualified("t"), new IndexAlteration.Paths([new PathAction.Remove(Name("p2")), new PathAction.Add(new PromotedPath(Name("p1"), Str("/a")))])) { Name = Name("sxi") },
			"WITH CHANGE_TRACKING_CONTEXT" => new Statement.Select { Query = ((Query.Select)Select()) with { With = new WithClause(false, []) { ChangeTrackingContext = new LiteralValue.Binary("FF") } } },
			"CREATE TABLE a column set" => Table(Column(new DataType.Xml()) with { Options = [new ColumnOption.Collation(new CollationName(Qualified("x"))), new ColumnOption.ColumnSet()] }),
			"ALTER COLUMN a front" => Altered(new AlterColumnAction.SetDataType(new DataType.Xml()) { SetDataTypeOmitted = true, ColumnOptions = [new ColumnOption.Collation(new CollationName(Qualified("x"))), new ColumnOption.ColumnSet()], Nullability = ColumnNullability.Null }),
			"ADD a default WITH VALUES" => new Statement.AlterTable { Name = Qualified("t"), Actions = [new AlterTableAction.Add([new TableElement.Column(Column(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }) with { Options = [new ColumnOption.Default(Number("1")) { WithValues = true }] }), new TableElement.TableConstraint(new Constraint.Default(Number("2"), Name("d")) { WithValues = true })])] },
			"DROP PERIOD" => new Statement.AlterTable { Name = Qualified("t"), Actions = [new AlterTableAction.DropPeriod(PeriodKind.SystemTime, null, null)] },
			"CREATE TABLE a DECIMAL (MAX)" => Table(Column(Max("DECIMAL"))),
			"CAST AS VECTOR" => Cast(new DataType.Vector(3) { BaseType = VectorBaseType.Float16 }),
			"CAST AS a user's type of MAX" => Cast(new DataType.UserDefined(new QualifiedName([Name("dbo"), Name("t")])) { Max = true }),
			"ALTER DATABASE REBUILD LOG ON with a termination" => new Statement.AlterDatabase(Name("d"), new AlterDatabaseAction.RebuildLog { On = new DatabaseFile([Set("NAME", Text("n"))]) }) { Termination = new Termination.RollbackImmediate() },
			"ALTER DATABASE ADD LOG FILE TO FILEGROUP" => new Statement.AlterDatabase(Name("d"), new AlterDatabaseAction.AddLogFile([new DatabaseFile([Set("NAME", Ref("l"))])]) { ToFileGroup = Name("g") }),
			"RESTORE MOVE and STOPATMARK" => new Statement.RestoreDatabase(Ref("d"))
			{
				From    = [new BackupDevice.Physical(DeviceKind.Disk, Text("x"))],
				Options = [new Option(Name("MOVE"), Text("a"), [Set("TO", Text("b"))]), new Option(Name("STOPATMARK"), Text("m"), [Set("AFTER", Text("t"))])],
			},
			"CREATE MATERIALIZED VIEW a list after =" => new Statement.CreateMaterializedView(Qualified("v"), Select()) { Options = [new Option(Name("X"), null, [Set("Y", Number("1"))])] },
			"CREATE MATERIALIZED VIEW a list with no =" => new Statement.CreateMaterializedView(Qualified("v"), Select()) { Options = [new Option(Name("X"), null, [Set("Y", Number("1"))]) { EqualsOmitted = true }] },
			"CREATE MATERIALIZED VIEW of any distribution" => new Statement.CreateMaterializedView(Qualified("v"), Select()) { Options = [Set("DISTRIBUTION", Ref("RANDOM"))] },
			"CREATE MATERIALIZED VIEW" => new Statement.CreateMaterializedView(Qualified("v"), Select()) { Options = [Set("DISTRIBUTION", Ref("ROUND_ROBIN")), Set("FOR_APPEND")] },
			"CREATE JSON INDEX" => new Statement.CreateJsonIndex(Qualified("t"), Name("ix"), Name("j")) { Paths = [Str("$.a")], Options = [Set("OPTIMIZE_FOR_ARRAY_SEARCH", Ref("ON"))] },
			"CREATE XML INDEX FOR a path" => new Statement.CreateXmlIndex(Qualified("t"), Name("i"), Name("c")) { Using = Name("sxi"), ForPath = Name("p") },
			_ => throw new ArgumentOutOfRangeException(nameof(which), which, null),
		};
	}

	static ColumnDefinition Column(DataType type)
	{
		return new ColumnDefinition(Name("c"), type, null, [], null);
	}

	static DataType Max(string name)
	{
		return new DataType.Named(Qualified(name), []) { Max = true };
	}

	static Statement Cast(DataType type)
	{
		return new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.ExpressionItem(new Expression.Cast(Ref("a"), type))] } };
	}

	static Statement Altered(AlterColumnAction action)
	{
		return new Statement.AlterTable { Name = Qualified("t"), Actions = [new AlterTableAction.AlterColumn(Name("c"), action, true)] };
	}

	static Statement Table(ColumnDefinition column)
	{
		return new Statement.CreateTable { Name = Qualified("t"), Contents = new TableContents.Elements([new TableElement.Column(column)]) };
	}

	static LiteralValue.String Str(string text)
	{
		return new LiteralValue.String(text);
	}

	static Statement Restore(params Option[] options)
	{
		return new Statement.RestoreDatabase(Ref("d")) { From = [new BackupDevice.Physical(DeviceKind.Disk, Text("x"))], Options = [.. options] };
	}

	static Statement Spatial(params Option[] options)
	{
		return new Statement.CreateSpatialIndex(Qualified("t"), Name("i"), Name("g")) { Options = [.. options] };
	}

	static Option NoPopulation()
	{
		return new Option(Name("NO"), null, []) { Words = [Name("POPULATION")] };
	}

	static Query Select()
	{
		return new Query.Select { Columns = [new SelectColumn.ExpressionItem(Ref("a"))], From = new FromClause([new TableSource.Named(Qualified("u"))]) };
	}

	[Theory]
	[InlineData("CREATE INDEX unbracketed", "CREATE INDEX i ON t (a) WITH PAD_INDEX, FILLFACTOR = 80")]
	[InlineData("CREATE INDEX unbracketed one word", "CREATE INDEX i ON t (a) WITH SORTED_DATA_REORG")]
	[InlineData("CREATE FULLTEXT INDEX every option", "CREATE FULLTEXT INDEX ON t KEY INDEX k WITH (CHANGE_TRACKING MANUAL, NO POPULATION, STOPLIST = SYSTEM, SEARCH PROPERTY LIST p)")]
	[InlineData("ALTER FULLTEXT INDEX DROP with no population", "ALTER FULLTEXT INDEX ON t DROP (c) WITH NO POPULATION")]
	[InlineData("CTAS a name of three words", "CREATE TABLE t WITH (CLUSTERED COLUMNSTORE INDEX) AS SELECT a FROM u")]
	[InlineData("CREATE SPATIAL INDEX brackets", "CREATE SPATIAL INDEX i ON t (g) WITH (BOUNDING_BOX = (-1.5, 0, 500, 200), GRIDS = (LEVEL_1 = HIGH, LEVEL_2 = LOW))")]
	[InlineData("CREATE SELECTIVE XML INDEX", "CREATE SELECTIVE XML INDEX sxi ON t (c) WITH XMLNAMESPACES ('urn:a' AS ns) FOR (p1 = '/a' AS XQUERY 'xs:string' MAXLENGTH (5) SINGLETON, p2 = '/b' AS SQL NVARCHAR(10)) WITH (PAD_INDEX = ON)")]
	[InlineData("ALTER INDEX paths", "ALTER INDEX sxi ON t FOR (REMOVE p2, ADD p1 = '/a')")]
	[InlineData("CREATE XML INDEX FOR a path", "CREATE XML INDEX i ON t (c) USING XML INDEX sxi FOR (p)")]
	[InlineData("CREATE JSON INDEX", "CREATE JSON INDEX ix ON t (j) FOR ('$.a') WITH (OPTIMIZE_FOR_ARRAY_SEARCH = ON)")]
	[InlineData("CREATE MATERIALIZED VIEW", "CREATE MATERIALIZED VIEW v WITH (DISTRIBUTION = ROUND_ROBIN, FOR_APPEND) AS SELECT a FROM u")]
	[InlineData("CREATE MATERIALIZED VIEW a list after =", "CREATE MATERIALIZED VIEW v WITH (X = (Y = 1)) AS SELECT a FROM u")]
	[InlineData("CREATE MATERIALIZED VIEW a list with no =", "CREATE MATERIALIZED VIEW v WITH (X (Y = 1)) AS SELECT a FROM u")]
	[InlineData("CREATE MATERIALIZED VIEW of any distribution", "CREATE MATERIALIZED VIEW v WITH (DISTRIBUTION = RANDOM) AS SELECT a FROM u")]
	[InlineData("WITH CHANGE_TRACKING_CONTEXT", "WITH CHANGE_TRACKING_CONTEXT (0xFF) SELECT a FROM u")]
	[InlineData("CREATE TABLE a column set", "CREATE TABLE t (c XML COLLATE x COLUMN_SET FOR ALL_SPARSE_COLUMNS)")]
	[InlineData("ALTER COLUMN a front", "ALTER TABLE t ALTER COLUMN c XML COLLATE x COLUMN_SET FOR ALL_SPARSE_COLUMNS NULL")]
	[InlineData("ADD a default WITH VALUES", "ALTER TABLE t ADD c INT DEFAULT 1 WITH VALUES, DEFAULT 2 FOR d WITH VALUES")]
	[InlineData("DROP PERIOD", "ALTER TABLE t DROP PERIOD FOR SYSTEM_TIME")]
	[InlineData("CREATE TABLE a DECIMAL (MAX)", "CREATE TABLE t (c DECIMAL(MAX))")]
	[InlineData("CAST AS VECTOR", "SELECT CAST(a AS VECTOR(3, FLOAT16))")]
	[InlineData("CAST AS a user's type of MAX", "SELECT CAST(a AS dbo.t(MAX))")]
	[InlineData("ALTER DATABASE REBUILD LOG ON with a termination", "ALTER DATABASE d REBUILD LOG ON (NAME = 'n') WITH ROLLBACK IMMEDIATE")]
	[InlineData("ALTER DATABASE ADD LOG FILE TO FILEGROUP", "ALTER DATABASE d ADD LOG FILE (NAME = l) TO FILEGROUP g")]
	[InlineData("RESTORE MOVE and STOPATMARK", "RESTORE DATABASE d FROM DISK = 'x' WITH MOVE 'a' TO 'b', STOPATMARK = 'm' AFTER 't'")]
	public void Each_tree_writes_its_text(string which, string text)
	{
		Assert.Equal(text, TransactSqlWriter.Write(Tree(which)));
	}

	[Theory]
	[InlineData("CREATE INDEX unbracketed")]
	[InlineData("CREATE INDEX unbracketed one word")]
	[InlineData("CREATE FULLTEXT INDEX every option")]
	[InlineData("ALTER FULLTEXT INDEX DROP with no population")]
	[InlineData("CTAS a name of three words")]
	[InlineData("CREATE SPATIAL INDEX brackets")]
	[InlineData("CREATE SELECTIVE XML INDEX")]
	[InlineData("ALTER INDEX paths")]
	[InlineData("CREATE XML INDEX FOR a path")]
	[InlineData("CREATE JSON INDEX")]
	[InlineData("CREATE MATERIALIZED VIEW")]
	[InlineData("CREATE MATERIALIZED VIEW of any distribution")]
	[InlineData("CREATE MATERIALIZED VIEW a list after =")]
	[InlineData("CREATE MATERIALIZED VIEW a list with no =")]
	[InlineData("WITH CHANGE_TRACKING_CONTEXT")]
	[InlineData("CREATE TABLE a column set")]
	[InlineData("ALTER COLUMN a front")]
	[InlineData("ADD a default WITH VALUES")]
	[InlineData("DROP PERIOD")]
	[InlineData("CREATE TABLE a DECIMAL (MAX)")]
	[InlineData("CAST AS VECTOR")]
	[InlineData("CAST AS a user's type of MAX")]
	[InlineData("ALTER DATABASE REBUILD LOG ON with a termination")]
	[InlineData("ALTER DATABASE ADD LOG FILE TO FILEGROUP")]
	[InlineData("RESTORE MOVE and STOPATMARK")]
	public void Each_tree_reads_back_as_itself(string which)
	{
		var tree = Tree(which);
		var text = TransactSqlWriter.Write(tree);

		Assert.Equal(tree, Spellings.WithoutImpliedDefaults(TransactSqlParser.Located.ParseStatement(text)));
	}

	/// <summary>The standard's DROP PERIOD demands a behavior, which T-SQL's leaves out.</summary>
	[Fact]
	public void The_standard_writer_refuses_a_period_dropped_with_no_behavior_and_a_user_type_with_numbers()
	{
		var node = new Statement.AlterTable { Name = Qualified("t"), Actions = [new AlterTableAction.DropPeriod(PeriodKind.SystemTime, null, null)] };

		Assert.ThrowsAny<ArgumentException>(() => SqlWriter.Write(node));
		Assert.ThrowsAny<ArgumentException>(() => SqlWriter.Write(Cast(new DataType.UserDefined(Qualified("t")) { Arguments = [Number("1")] })));
	}

	[Theory]
	[InlineData("unbracketed with no option")]
	[InlineData("unbracketed with a value on a word")]
	[InlineData("unbracketed with a word the old list does not have")]
	[InlineData("unbracketed FILLFACTOR without its number")]
	[InlineData("unbracketed at the table")]
	[InlineData("unbracketed on a columnstore index")]
	[InlineData("NO POPULATION first")]
	[InlineData("NO POPULATION after a stoplist")]
	[InlineData("a property list of two parts")]
	[InlineData("CHANGE_TRACKING with words")]
	[InlineData("NO POPULATION with a value")]
	[InlineData("ALTER NO POPULATION after ENABLE")]
	[InlineData("ALTER an option other than NO POPULATION")]
	[InlineData("CTAS a name whose words hold ON")]
	[InlineData("spatial an empty bracket")]
	[InlineData("spatial a switch in a bracket")]
	[InlineData("spatial a bracket in a bracket")]
	[InlineData("spatial a row with ROW")]
	[InlineData("spatial a setting with words")]
	[InlineData("spatial a value and settings")]
	[InlineData("spatial FILLFACTOR as a bracket")]
	[InlineData("filegroup first without a catalog")]
	[InlineData("catalog bracketed beside a filegroup")]
	[InlineData("catalog bracketed without a catalog")]
	[InlineData("selective with no path")]
	[InlineData("selective a national path")]
	[InlineData("selective a national XQuery type")]
	[InlineData("selective a signed length")]
	[InlineData("selective an option it does not read")]
	[InlineData("XML index FOR a kind and a path")]
	[InlineData("ALTER INDEX no path changed")]
	[InlineData("JSON an option it does not read")]
	[InlineData("spatial a grid in brackets that is none")]
	[InlineData("a change tracking context beside namespaces")]
	[InlineData("a column set after a type with brackets")]
	[InlineData("a column set after SPARSE")]
	[InlineData("a column set in the free list")]
	[InlineData("ALTER COLUMN a default")]
	[InlineData("CREATE TABLE a default WITH VALUES")]
	[InlineData("CREATE TABLE a default constraint WITH VALUES")]
	[InlineData("a columnstore key")]
	[InlineData("SPLIT RANGE at DEFAULT")]
	[InlineData("DROP PERIOD with a behavior")]
	[InlineData("DECIMAL (MAX) in a cast")]
	[InlineData("CHAR (MAX)")]
	[InlineData("VARCHAR as Named with MAX")]
	[InlineData("MAX beside arguments")]
	[InlineData("a vector of MAX and dimensions")]
	[InlineData("a vector's base type without dimensions")]
	[InlineData("a vector as a named type")]
	[InlineData("a user's type of three numbers")]
	[InlineData("NATIONAL before nchar written as a name")]
	[InlineData("RESTORE MOVE without TO")]
	[InlineData("RESTORE MOVE TO a number")]
	[InlineData("RESTORE STOPAT AFTER")]
	[InlineData("RESTORE STOPATMARK FROM")]
	[InlineData("a user's type of a signed number")]
	[InlineData("ALTER COLUMN a collation after SPARSE")]
	[InlineData("EqualsOmitted with neither a value nor a list")]
	[InlineData("EqualsOmitted before a list where the place fixes the form")]
	public void A_tree_with_no_text_is_refused(string which)
	{
		Statement node = which switch
		{
			// OldIndexOption: one option at least after WITH.
			"unbracketed with no option" => new Statement.CreateIndex(Qualified("t"), Index() with { OptionsUnbracketed = true }),
			// BareIndexWord & ?!'=': `WITH pad_index = ON` is Msg 156.
			"unbracketed with a value on a word" => new Statement.CreateIndex(Qualified("t"), Index(Set("PAD_INDEX", Ref("ON"))) with { OptionsUnbracketed = true }),
			// OldIndexOption: ALLOW_ROW_LOCKS is not among the eight (Msg 153).
			"unbracketed with a word the old list does not have" => new Statement.CreateIndex(Qualified("t"), Index(Set("ALLOW_ROW_LOCKS")) with { OptionsUnbracketed = true }),
			// FillFactor: FILLFACTOR = Number.
			"unbracketed FILLFACTOR without its number" => new Statement.CreateIndex(Qualified("t"), Index(Set("FILLFACTOR")) with { OptionsUnbracketed = true }),
			// TableIndexWith: brackets only.
			"unbracketed at the table" => new Statement.CreateTable { Name = Qualified("t"), Contents = new TableContents.Elements([new TableElement.Index(Index(Set("PAD_INDEX")) with { OptionsUnbracketed = true })]) },
			// ColumnstoreWith: brackets only (Msg 18054 for the old list).
			"unbracketed on a columnstore index" => new Statement.CreateIndex(Qualified("t"), Index(Set("PAD_INDEX")) with { OptionsUnbracketed = true, Storage = IndexStorage.Columnstore }),
			// FullTextOption: NO POPULATION comes after CHANGE_TRACKING and a comma, nowhere else.
			"NO POPULATION first" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k")) { Options = [NoPopulation()] },
			"NO POPULATION after a stoplist" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k")) { Options = [Set("STOPLIST", Ref("OFF")), NoPopulation()] },
			// FullTextPropertyList: OFF or TSqlIdentifier & ?!'.'.
			"a property list of two parts" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k")) { Options = [new Option(Name("SEARCH"), new Expression.Reference(new QualifiedName([Name("a"), Name("b")])), []) { Words = [Name("PROPERTY"), Name("LIST")] }] },
			// FullTextOption: CHANGE_TRACKING is one word.
			"CHANGE_TRACKING with words" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k")) { Options = [new Option(Name("CHANGE_TRACKING"), Ref("AUTO"), []) { Words = [Name("NOW")] }] },
			// FullTextOption: NO POPULATION takes nothing after it.
			"NO POPULATION with a value" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k")) { Options = [Set("CHANGE_TRACKING", Ref("OFF")), NoPopulation() with { Value = Ref("ON") }] },
			// FullTextAction: ENABLE takes no NoPopulation.
			"ALTER NO POPULATION after ENABLE" => new Statement.AlterFullTextIndex(Qualified("t"), new FullTextAlteration.Enable { Options = [NoPopulation()] }),
			// NoPopulation: WITH NO POPULATION is the statement's one WITH.
			"ALTER an option other than NO POPULATION" => new Statement.AlterFullTextIndex(Qualified("t"), new FullTextAlteration.DropColumns([Name("c")]) { Options = [Set("ONLINE", Ref("ON"))] }),
			// OptionName: a run of words ends at ON or OFF.
			"CTAS a name whose words hold ON" => new Statement.CreateTable { Name = Qualified("t"), Contents = new TableContents.AsQuery([], Select(), null), Options = [new Option(Name("CLUSTERED"), null, []) { Words = [Name("ON")] }] },
			// SpatialSet: one SpatialItem at least in a bracket.
			"spatial an empty bracket" => Spatial(Set("GRIDS", new Expression.Row([]))),
			// SpatialValue: `FOO = (ON)` is Msg 156.
			"spatial a switch in a bracket" => Spatial(Set("FOO", new Expression.Row([Ref("ON")]))),
			// SpatialItem: never a bracket.
			"spatial a bracket in a bracket" => Spatial(Set("FOO", new Expression.Row([new Expression.Row([Number("1")])]))),
			// SpatialSet: a bracket, never the word ROW.
			"spatial a row with ROW" => Spatial(Set("FOO", new Expression.Row([Number("1")], RowKeyword: true))),
			// SpatialSetting: a name of one word.
			"spatial a setting with words" => Spatial(new Option(Name("GRIDS"), null, [new Option(Name("LEVEL"), Ref("LOW"), []) { Words = [Name("ONE")] }])),
			// SpatialSet: a value, or a bracket, never both.
			"spatial a value and settings" => Spatial(new Option(Name("GRIDS"), Ref("LOW"), [Set("LEVEL_1", Ref("HIGH"))])),
			// Syntax.Spatial: FILLFACTOR is a number from 1 to 100.
			"spatial FILLFACTOR as a bracket" => Spatial(Set("FILLFACTOR", new Expression.Row([Number("80")]))),
			// FullTextCatalogOn: an order is said of two places only.
			"filegroup first without a catalog" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k")) { FileGroup = Name("fg"), FileGroupFirst = true },
			// FullTextCatalogOn: with a filegroup the brackets are always written.
			"catalog bracketed beside a filegroup" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k")) { Catalog = Name("c"), FileGroup = Name("fg"), CatalogBracketed = true },
			"catalog bracketed without a catalog" => new Statement.CreateFullTextIndex(Qualified("t"), [], Name("k")) { CatalogBracketed = true },
			// SelectivePaths: FOR (path, …), one at least.
			"selective with no path" => new Statement.CreateSelectiveXmlIndex(Qualified("t"), Name("sxi"), Name("c"), []),
			// PromotedPath: Lexical.CharacterStringLiteral.
			"selective a national path" => new Statement.CreateSelectiveXmlIndex(Qualified("t"), Name("sxi"), Name("c"), [new PromotedPath(Name("p"), new LiteralValue.String("/a", National: true))]),
			// PathHint: AS XQUERY Lexical.CharacterStringLiteral.
			"selective a national XQuery type" => new Statement.CreateSelectiveXmlIndex(Qualified("t"), Name("sxi"), Name("c"), [new PromotedPath(Name("p"), Str("/a")) { Hints = [new PathHint.XQuery(new LiteralValue.String("x", National: true), null)] }]),
			// PathLength: MAXLENGTH (Lexical.UnsignedNumericLiteral).
			"selective a signed length" => new Statement.CreateSelectiveXmlIndex(Qualified("t"), Name("sxi"), Name("c"), [new PromotedPath(Name("p"), Str("/a")) { Hints = [new PathHint.XQuery(null, new LiteralValue.Numeric("-5", NumericLiteralKind.DecimalInteger))] }]),
			// XmlIndexOption: ONLINE = ON is refused for an XML index.
			"selective an option it does not read" => new Statement.CreateSelectiveXmlIndex(Qualified("t"), Name("sxi"), Name("c"), [new PromotedPath(Name("p"), Str("/a"))]) { Options = [Set("ONLINE", Ref("ON"))] },
			// XmlIndexUsing: FOR a kind or a path, never both.
			"XML index FOR a kind and a path" => new Statement.CreateXmlIndex(Qualified("t"), Name("i"), Name("c")) { Using = Name("sxi"), For = XmlIndexFor.Path, ForPath = Name("p") },
			// SpatialIndex: USING names a grid; brackets around none are no text.
			"spatial a grid in brackets that is none" => new Statement.CreateSpatialIndex(Qualified("t"), Name("i"), Name("g")) { UsingBracketed = true },
			// WithClause: CHANGE_TRACKING_CONTEXT or XMLNAMESPACES first, one of them.
			"a change tracking context beside namespaces" => new Statement.Select { Query = ((Query.Select)Select()) with { With = new WithClause(false, []) { ChangeTrackingContext = Number("1"), XmlNamespaces = [new XmlNamespace(Text("u"), Name("x"))] } } },
			// Syntax.Tailed: a column set follows a type written with no brackets (VARCHAR (10) takes none).
			"a column set after a type with brackets" => Table(Column(new DataType.Character(CharacterTypeKind.CharacterVarying, 10) { KindSpelling = CharacterTypeSpelling.Varchar }) with { Options = [new ColumnOption.ColumnSet()] }),
			// Syntax.Tailed: a column set is one of the front's three, never beside SPARSE.
			"a column set after SPARSE" => Table(Column(new DataType.Xml()) with { Options = [new ColumnOption.Sparse(), new ColumnOption.ColumnSet()] }),
			// Syntax.Tailed: the front after the free list is Msg 102.
			"a column set in the free list" => Table(Column(new DataType.Xml()) with { Options = [new ColumnOption.Null(), new ColumnOption.ColumnSet()] }),
			// Syntax.AlteredColumn: ALTER COLUMN c INT DEFAULT 1 is Msg 156.
			"ALTER COLUMN a default" => Altered(new AlterColumnAction.SetDataType(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }) { SetDataTypeOmitted = true, ColumnOptions = [new ColumnOption.Default(Number("1"))] }),
			// Syntax.Tailed: a collation after the front is Msg 156.
			"ALTER COLUMN a collation after SPARSE" => Altered(new AlterColumnAction.SetDataType(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }) { SetDataTypeOmitted = true, ColumnOptions = [new ColumnOption.Sparse(), new ColumnOption.Collation(new CollationName(Qualified("x")))] }),
			// AddedDefaultTail: CREATE TABLE t (c INT DEFAULT 1 WITH VALUES) is Msg 156.
			"CREATE TABLE a default WITH VALUES" => Table(Column(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }) with { Options = [new ColumnOption.Default(Number("1")) { WithValues = true }] }),
			"CREATE TABLE a default constraint WITH VALUES" => new Statement.CreateTable { Name = Qualified("t"), Contents = new TableContents.Elements([new TableElement.Column(Column(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int })), new TableElement.TableConstraint(new Constraint.Default(Number("1"), Name("c")) { WithValues = true })]) },
			// ConstraintBody: HASH, never COLUMNSTORE.
			"a columnstore key" => new Statement.CreateTable { Name = Qualified("t"), Contents = new TableContents.Elements([new TableElement.Column(Column(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int })), new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.PrimaryKey, null, []) { Keys = [new SortItem(Ref("c"))], Storage = IndexStorage.Columnstore })]) },
			// RANGE (SetValue): NULL or a value expression, and DEFAULT is neither.
			"SPLIT RANGE at DEFAULT" => new Statement.AlterTable { Name = Qualified("t"), Actions = [new AlterTableAction.SplitRange(new Expression.Default())] },
			// DropTarget: PERIOD FOR SYSTEM_TIME and nothing after it.
			"DROP PERIOD with a behavior" => new Statement.AlterTable { Name = Qualified("t"), Actions = [new AlterTableAction.DropPeriod(PeriodKind.SystemTime, null, DropBehavior.Cascade)] },
			// ExactMax: DECIMAL (MAX) only where a column is declared; a cast's is Msg 156.
			"DECIMAL (MAX) in a cast" => Cast(Max("DECIMAL")),
			// TSqlDataType: a fixed-length string is never MAX (Msg 156).
			"CHAR (MAX)" => Cast(Max("char")),
			// The standard's record holds VARCHAR (MAX), so Named would read back as it.
			"VARCHAR as Named with MAX" => Cast(Max("varchar")),
			// AnyLength: MAX alone in the brackets.
			"MAX beside arguments" => Cast(new DataType.Named(Qualified("int"), [Number("10")]) { Max = true }),
			// VectorLength: MAX alone in the brackets.
			"a vector of MAX and dimensions" => Cast(new DataType.Vector(3) { Max = true }),
			// VectorLength: the base type after the dimensions.
			"a vector's base type without dimensions" => Cast(new DataType.Vector(null) { BaseType = VectorBaseType.Float32 }),
			// TSqlDataType: VECTOR reads back as the vector type.
			"a vector as a named type" => Cast(new DataType.Named(Qualified("VECTOR"), [Number("3")])),
			// Syntax.Dotted: NATIONAL stands before char, character and text alone (national sys.nchar is Msg 102).
			"NATIONAL before nchar written as a name" => Cast(new DataType.Character(CharacterTypeKind.NationalCharacter) { KindSpelling = CharacterTypeSpelling.Char, WrittenName = new QualifiedName([Name("sys"), Name("nchar")]) }),
			// RestoreOption: MOVE BackupString TO BackupString.
			"RESTORE MOVE without TO" => Restore(new Option(Name("MOVE"), Text("a"), [])),
			"RESTORE MOVE TO a number" => Restore(new Option(Name("MOVE"), Text("a"), [Set("TO", Number("1"))])),
			// RestoreOption: STOPAT = BackupValue, and AFTER only on STOPATMARK and STOPBEFOREMARK.
			"RESTORE STOPAT AFTER" => Restore(new Option(Name("STOPAT"), Text("a"), [Set("AFTER", Text("t"))])),
			"RESTORE STOPATMARK FROM" => Restore(new Option(Name("STOPATMARK"), Text("a"), [Set("FROM", Text("t"))])),
			// DottedTail: one or two whole numbers.
			"a user's type of three numbers" => Cast(new DataType.UserDefined(Qualified("t")) { Arguments = [Number("1"), Number("2"), Number("3")] }),
			"a user's type of a signed number" => Cast(new DataType.UserDefined(Qualified("t")) { Arguments = [Number("-1")] }),
			// JsonIndexOptionSyntax: FILLFACTOR is Msg 153.
			"JSON an option it does not read" => new Statement.CreateJsonIndex(Qualified("t"), Name("ix"), Name("j")) { Options = [Set("FILLFACTOR", Number("80"))] },
			// JsonIndexPath: a plain or national string.
			// OptionTail: an = to leave out stands before a value or a list.
			"EqualsOmitted with neither a value nor a list" => new Statement.CreateMaterializedView(Qualified("v"), Select()) { Options = [new Option(Name("X"), null, []) { EqualsOmitted = true }] },
			// A place whose own rule fixes the form of a list reads it with no =, and keeps no flag for it.
			"EqualsOmitted before a list where the place fixes the form" => new Statement.CreateXmlIndex(Qualified("t"), Name("i"), Name("c")) { Options = [new Option(Name("X"), null, [Set("Y", Number("1"))]) { EqualsOmitted = true }] },
			// SelectivePaths: one at least.
			"ALTER INDEX no path changed" => new Statement.AlterIndex(Qualified("t"), new IndexAlteration.Paths([])) { Name = Name("sxi") },
			_ => throw new ArgumentOutOfRangeException(nameof(which), which, null),
		};

		Assert.ThrowsAny<ArgumentException>(() => TransactSqlWriter.Write(node));
	}
}
