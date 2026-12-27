using System;

using DotGram.Sql.Ast;
using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

namespace DotGram.Sql.Tests;

using DataType = DotGram.Sql.Ast.DataType;
using MatchType = DotGram.Sql.Ast.MatchType;
using Expression = DotGram.Sql.Ast.Expression;
using Query = DotGram.Sql.Ast.Query;
using Statement = DotGram.Sql.Ast.Statement;

/// <summary>
/// The table statements as <see cref="PostgreSqlParser"/> reads them — CREATE TABLE in all its forms, SELECT INTO — held
/// node by node to what was written and to the round trip, and held to the trees the standard's and T-SQL's parsers build
/// for a text they read too.
/// </summary>
public sealed class PostgreSqlTableTests
{
	/// <summary>
	/// The statement the text reads as, located, which must read back from its written text into an equal tree (spans
	/// aside) and write the same text again.
	/// </summary>
	static Statement Holds(string text)
	{
		var made    = PostgreSqlParser.Located.ParseStatement(text);
		var written = PostgreSqlWriter.Write(made);
		var back    = PostgreSqlParser.TryParseStatement(written);

		Assert.True(back.IsSuccess, $"{text}: written as {written}, which does not read back");
		Assert.True(Equals(made, back.Value), $"{text}: written as {written}, which reads back as {back.Value}");
		Assert.Equal(written, PostgreSqlWriter.Write(back.Value!));
		Assert.True(made.Equals(PostgreSqlParser.ParseStatement(text)), $"{text}: the located reading differs from the plain one");

		return made;
	}

	static ColumnDefinition Column(Statement made, int at = 0)
	{
		return ((TableElement.Column)((TableContents.Elements)((Statement.CreateTable)made).Contents).Items[at]).Definition;
	}

	static Constraint Element(Statement made, int at)
	{
		return ((TableElement.TableConstraint)((TableContents.Elements)((Statement.CreateTable)made).Contents).Items[at]).Value;
	}

	// ── CREATE TABLE ───────────────────────────────────────────────────────────

	[Theory]
	[InlineData("CREATE TABLE t (a int, b text)",                                              "plain")]
	[InlineData("CREATE TABLE t ()",                                                           "no columns")]
	[InlineData("CREATE TEMP TABLE t (a int)",                                                 "temp")]
	[InlineData("CREATE TEMPORARY TABLE t (a int)",                                            "temporary")]
	[InlineData("CREATE LOCAL TEMP TABLE t (a int)",                                           "local temp")]
	[InlineData("CREATE GLOBAL TEMPORARY TABLE t (a int) ON COMMIT PRESERVE ROWS",             "global temporary")]
	[InlineData("CREATE UNLOGGED TABLE IF NOT EXISTS s.t (a int)",                             "unlogged if not exists")]
	[InlineData("CREATE TEMP TABLE t (a int) ON COMMIT DROP",                                  "on commit drop")]
	[InlineData("CREATE TABLE t (a int) INHERITS (p, s.q)",                                    "inherits")]
	[InlineData("CREATE TABLE t (a int, b text) PARTITION BY RANGE (a, (b || 'x'), lower(b) COLLATE \"C\" text_ops)", "partition by")]
	[InlineData("CREATE TABLE t (a int) PARTITION BY \"list\" (a)",                            "partition by quoted strategy")]
	[InlineData("CREATE TABLE p PARTITION OF t FOR VALUES IN (1, 2)",                          "partition of in")]
	[InlineData("CREATE TABLE p PARTITION OF t (a NOT NULL, CONSTRAINT c CHECK (a > 0)) FOR VALUES FROM (MINVALUE, 1) TO (10, MAXVALUE)", "partition of range")]
	[InlineData("CREATE TABLE p PARTITION OF t FOR VALUES WITH (MODULUS 4, REMAINDER 0) PARTITION BY HASH (b)", "partition of hash")]
	[InlineData("CREATE TABLE p PARTITION OF t DEFAULT",                                       "partition of default")]
	[InlineData("CREATE TABLE t OF typ (a WITH OPTIONS NOT NULL, b DEFAULT 1, PRIMARY KEY (a))", "of type")]
	[InlineData("CREATE TABLE t OF typ",                                                       "of type bare")]
	[InlineData("CREATE TABLE t (a int) USING heap WITH (fillfactor = 70, autovacuum_enabled = false, x) TABLESPACE ts", "clauses")]
	[InlineData("CREATE TABLE t (a int) WITHOUT OIDS",                                         "without oids")]
	[InlineData("CREATE TABLE t AS SELECT 1 AS a",                                             "as")]
	[InlineData("CREATE TEMP TABLE t (x, y) USING heap WITH (fillfactor = 10) ON COMMIT DELETE ROWS TABLESPACE ts AS (SELECT 1, 2) WITH NO DATA", "as with all")]
	[InlineData("CREATE TABLE IF NOT EXISTS t AS WITH c AS (SELECT 1) SELECT * FROM c WITH DATA", "as with a common table expression")]
	[InlineData("CREATE TABLE t (LIKE s INCLUDING ALL EXCLUDING INDEXES, a int)",              "like")]
	[InlineData("CREATE TABLE t (a int STORAGE PLAIN COMPRESSION lz4, b text STORAGE DEFAULT COMPRESSION DEFAULT)", "storage and compression")]
	[InlineData("CREATE TABLE t (a int NOT NULL DEFAULT 1, b text NULL COLLATE \"C\")",       "qualifiers")]
	[InlineData("CREATE TABLE t (a int GENERATED ALWAYS AS IDENTITY (START WITH 1 INCREMENT 2 CACHE 10 NO CYCLE OWNED BY t.a SEQUENCE NAME s UNLOGGED AS bigint))", "identity")]
	[InlineData("CREATE TABLE t (a int GENERATED BY DEFAULT AS IDENTITY, b int GENERATED ALWAYS AS (a * 2) STORED, c int GENERATED ALWAYS AS (a + 1) VIRTUAL, d int GENERATED ALWAYS AS (a))", "generated")]
	[InlineData("CREATE TABLE t (a int CONSTRAINT k PRIMARY KEY WITH (fillfactor = 90) USING INDEX TABLESPACE ts, b int UNIQUE NULLS NOT DISTINCT, c int CHECK (c > 0) NO INHERIT, d int NOT NULL NO INHERIT)", "column constraints")]
	[InlineData("CREATE TABLE t (a int REFERENCES u (b) MATCH FULL ON DELETE SET NULL ON UPDATE CASCADE DEFERRABLE INITIALLY DEFERRED NOT ENFORCED)", "column references")]
	[InlineData("CREATE TABLE t (a int REFERENCES u ON DELETE SET DEFAULT (a) INITIALLY IMMEDIATE NOT DEFERRABLE)", "column references with delete columns")]
	[InlineData("CREATE TABLE t (a int UNIQUE COLLATE \"C\" DEFERRABLE)",                      "an attribute after a collation")]
	[InlineData("CREATE TABLE t (a int, CONSTRAINT k PRIMARY KEY (a) INCLUDE (b) WITH (fillfactor = 80) USING INDEX TABLESPACE ts DEFERRABLE)", "table key")]
	[InlineData("CREATE TABLE t (a int, b tstzrange, UNIQUE NULLS NOT DISTINCT (a, b WITHOUT OVERLAPS))", "table unique without overlaps")]
	[InlineData("CREATE TABLE t (a int, CHECK (a > 0) NO INHERIT NOT VALID NOT ENFORCED, NOT NULL a NOT VALID)", "table check and not null")]
	[InlineData("CREATE TABLE t (a int, FOREIGN KEY (a, PERIOD b) REFERENCES u (x, PERIOD y) ON DELETE CASCADE NOT VALID NOT DEFERRABLE)", "table foreign key")]
	[InlineData("CREATE TABLE t (a int, EXCLUDE USING gist (a WITH =, b gist_ops WITH OPERATOR(pg_catalog.&&)) INCLUDE (c) WITH (fillfactor = 70) WHERE (a > 0) INITIALLY DEFERRED)", "exclude")]
	[InlineData("CREATE TABLE t (a int, exclude int, constraint_name int)",                    "names like constraint words")]
	[InlineData("CREATE TABLE t (a int, b int, CONSTRAINT c FOREIGN KEY (a, b) REFERENCES u)", "table foreign key bare")]
	[InlineData("CREATE TABLE t (a int) PARTITION BY foo (a)",                                 "refused: an unknown strategy")]
	[InlineData("CREATE TABLE t (a, b)",                                                       "refused: names with no AS")]
	[InlineData("CREATE TABLE t (a int) AS SELECT 1",                                          "refused: elements before AS")]
	[InlineData("CREATE TABLE t () AS SELECT 1",                                               "refused: an empty column list before AS")]
	[InlineData("CREATE TABLE t (a) INHERITS (p) AS SELECT 1",                                 "refused: INHERITS before AS")]
	[InlineData("CREATE TABLE t",                                                              "refused: no body")]
	[InlineData("CREATE TABLE p PARTITION OF t FOR VALUES WITH (MODULUS 4)",                   "refused: hash with no remainder")]
	[InlineData("CREATE TABLE p PARTITION OF t FOR VALUES WITH (MODULUS 4, MODULUS 2, REMAINDER 0)", "refused: hash with two moduli")]
	[InlineData("CREATE TABLE t (a int GENERATED BY DEFAULT AS (1))",                          "refused: a generation BY DEFAULT")]
	[InlineData("CREATE TABLE t (a int COLLATE \"C\" COLLATE \"POSIX\")",                     "refused: two collations")]
	[InlineData("CREATE TABLE t (a int, CHECK (a > 0) DEFERRABLE)",                            "refused: a deferrable check")]
	[InlineData("CREATE TABLE t (a int, PRIMARY KEY (a) NOT VALID)",                           "refused: a key not valid")]
	[InlineData("CREATE TABLE t (a int, UNIQUE (a) DEFERRABLE NOT DEFERRABLE)",               "refused: conflicting attributes")]
	[InlineData("CREATE TABLE t (a int, FOREIGN KEY (a) REFERENCES u NO INHERIT)",             "refused: a foreign key no inherit")]
	[InlineData("CREATE TABLE t (a int REFERENCES u ON UPDATE SET NULL (a))",                  "refused: columns after ON UPDATE")]
	[InlineData("CREATE TABLE t (a int, PRIMARY KEY NULLS NOT DISTINCT (a))",                  "refused: a primary key with nulls")]
	[InlineData("CREATE TABLE t (a int, UNIQUE (a WITHOUT OVERLAPS))",                         "refused: a period alone")]
	[InlineData("CREATE TABLE a.b.c.d (x int)",                                                "refused: a name of four parts")]
	public void A_create_table_builds_its_record(string text, string expected)
	{
		if (expected.StartsWith("refused", StringComparison.Ordinal))
		{
			Assert.False(PostgreSqlParser.TryParseStatement(text).IsSuccess);
			return;
		}

		var made  = Holds(text);
		var table = (Statement.CreateTable)made;
		var holds = expected switch
		{
			"plain"                       => table is { Scope: null, Unlogged: false, IfNotExists: false, Contents: TableContents.Elements { Items: [TableElement.Column, TableElement.Column] }, PartitionOf: null, Options.Count: 0 },
			"no columns"                  => table.Contents is TableContents.Elements { Items.Count: 0 },
			"temp"                        => table is { Scope: TableScope.Temporary, TempWord: true },
			"temporary"                   => table is { Scope: TableScope.Temporary, TempWord: false },
			"local temp"                  => table is { Scope: TableScope.LocalTemporary, TempWord: true },
			"global temporary"            => table is { Scope: TableScope.GlobalTemporary, TempWord: false, OnCommit: TableCommitAction.Preserve },
			"unlogged if not exists"      => table is { Unlogged: true, IfNotExists: true, Scope: null, Name.Count: 2 },
			"on commit drop"              => table is { OnCommit: TableCommitAction.Drop },
			"inherits"                    => table is { Inherits: [{ Count: 1 }, { Count: 2 }] },
			"partition by"                => table is { PartitionBy: { Strategy.Text: "RANGE", Keys: [{ Key: Expression.Reference }, { Key: Expression.Parenthesized }, { Key: Expression.Invocation, Collation: not null, OperatorClass: not null }] } },
			"partition by quoted strategy" => table is { PartitionBy.Strategy.Style: IdentifierStyle.Delimited },
			"partition of in"             => table is { PartitionOf: { Parent: [{ Text: "t" }], Bound: PartitionBound.In { Values.Count: 2 } }, Contents: TableContents.Elements { Items.Count: 0 } },
			"partition of range"          => table is { PartitionOf.Bound: PartitionBound.Range { From: [Expression.Reference, LiteralValue.Numeric], To.Count: 2 }, Contents: TableContents.Elements { Items: [TableElement.ColumnOptions { WithOptionsOmitted: true, Options.Constraints: [Constraint.NotNull] }, TableElement.TableConstraint { Value: Constraint.Check { Name: not null } }] } },
			"partition of hash"           => table is { PartitionOf.Bound: PartitionBound.Hash { Options: [{ Name.Text: "MODULUS" }, { Name.Text: "REMAINDER" }] }, PartitionBy.Strategy.Text: "HASH" },
			"partition of default"        => table is { PartitionOf.Bound: PartitionBound.Default },
			"of type"                     => table is { Contents: TableContents.Typed { TypeName: [{ Text: "typ" }], Under: null, Items: [TableElement.ColumnOptions { WithOptionsOmitted: false }, TableElement.ColumnOptions { WithOptionsOmitted: true, Options.Default: LiteralValue.Numeric }, TableElement.TableConstraint] } },
			"of type bare"                => table is { Contents: TableContents.Typed { Items.Count: 0 } },
			"clauses"                     => table is { AccessMethod.Text: "heap", Options: [{ Name.Text: "fillfactor", Value: LiteralValue.Numeric }, { Value: LiteralValue.Boolean }, { Value: null }], Tablespace.Text: "ts" },
			"without oids"                => table is { WithoutOids: true, Options.Count: 0 },
			"as"                          => table is { Contents: TableContents.AsQuery { Columns.Count: 0, Data: WithDataMode.WithData, DataOmitted: true, Query: Query.Select, BracketsOmitted: true } },
			"as with all"                 => table is { Scope: TableScope.Temporary, AccessMethod: not null, Options.Count: 1, OnCommit: TableCommitAction.Delete, Tablespace: not null, Contents: TableContents.AsQuery { Columns.Count: 2, Data: WithDataMode.WithNoData, Query: Query.Select, BracketsOmitted: false } },
			"as with a common table expression" => table is { IfNotExists: true, Contents: TableContents.AsQuery { Data: WithDataMode.WithData, Query.With: not null } },
			"like"                        => table.Contents is TableContents.Elements { Items: [TableElement.Like { Options: [LikeOption.IncludingAll, LikeOption.ExcludingIndexes] }, TableElement.Column] },
			"storage and compression"     => Column(made) is { Storage.Text: "PLAIN", Compression.Text: "lz4" } && Column(made, 1) is { Storage.Text: "DEFAULT", Compression.Text: "DEFAULT" },
			"qualifiers"                  => Column(made) is { Generation: ColumnGeneration.Default, Constraints: [Constraint.NotNull] } && Column(made, 1) is { Constraints: [Constraint.Null], Collation: not null },
			"identity"                    => Column(made).Generation is ColumnGeneration.Identity { Generation: IdentityGeneration.Always, Options: [SequenceOption.Start { WithOmitted: false }, SequenceOption.Increment { ByOmitted: true }, SequenceOption.Cache, SequenceOption.Cycle { Value: false }, SequenceOption.OwnedBy, SequenceOption.SequenceName, SequenceOption.Logged { Value: false }, SequenceOption.DataTypeOption] },
			"generated"                   => Column(made).Generation is ColumnGeneration.Identity { Generation: IdentityGeneration.ByDefault, Options.Count: 0 }
			                                 && Column(made, 1).Generation is ColumnGeneration.Generated { Storage: GenerationStorage.Stored }
			                                 && Column(made, 2).Generation is ColumnGeneration.Generated { Storage: GenerationStorage.Virtual }
			                                 && Column(made, 3).Generation is ColumnGeneration.Generated { Storage: null },
			"column constraints"          => Column(made).Constraints is [Constraint.Unique { Kind: UniqueKind.PrimaryKey, Name: not null, Options.Count: 1, IndexTablespace.Text: "ts" }]
			                                 && Column(made, 1).Constraints is [Constraint.Unique { Kind: UniqueKind.Unique, Nulls: NullDistinctness.NotDistinct }]
			                                 && Column(made, 2).Constraints is [Constraint.Check { NoInherit: true }]
			                                 && Column(made, 3).Constraints is [Constraint.NotNull { NoInherit: true, Column: null }],
			"column references"           => Column(made).Constraints is [Constraint.ForeignKey { Columns.Count: 0, References: { Match: MatchType.Full, OnDelete: ReferentialAction.SetNull, OnUpdate: ReferentialAction.Cascade, DeleteRuleFirst: true }, Characteristics: { Deferrable: true, Timing: ConstraintTiming.InitiallyDeferred, Enforced: false, DeferrableFirst: true } }],
			"column references with delete columns" => Column(made).Constraints is [Constraint.ForeignKey { References: { OnDelete: ReferentialAction.SetDefault, OnDeleteColumns.Count: 1, Columns.Count: 0 }, Characteristics: { Deferrable: false, Timing: ConstraintTiming.InitiallyImmediate, DeferrableFirst: false } }],
			"an attribute after a collation" => Column(made) is { Constraints: [Constraint.Unique { Characteristics.Deferrable: true }], Collation: not null },
			"table key"                   => Element(made, 1) is Constraint.Unique { Kind: UniqueKind.PrimaryKey, Columns.Count: 1, Include.Count: 1, Options.Count: 1, IndexTablespace: not null, Characteristics.Deferrable: true },
			"table unique without overlaps" => Element(made, 2) is Constraint.Unique { Nulls: NullDistinctness.NotDistinct, Columns: [{ Text: "a" }], WithoutOverlapsPeriod.Text: "b" },
			"table check and not null"    => Element(made, 1) is Constraint.Check { NoInherit: true, NotValid: true, Characteristics.Enforced: false } && Element(made, 2) is Constraint.NotNull { Column.Text: "a", NotValid: true },
			"table foreign key"           => Element(made, 1) is Constraint.ForeignKey { Columns.Count: 1, ReferencingPeriod.Text: "b", References: { Columns.Count: 1, Period.Text: "y", OnDelete: ReferentialAction.Cascade }, NotValid: true, Characteristics.Deferrable: false },
			"exclude"                     => Element(made, 1) is Constraint.Exclude { Method.Text: "gist", Elements: [{ Operator: [{ Text: "=" }], OperatorKeyword: false }, { Element.OperatorClass: not null, OperatorKeyword: true, Operator.Count: 2 }], Include.Count: 1, Options.Count: 1, Where: not null, Characteristics.Timing: ConstraintTiming.InitiallyDeferred },
			"names like constraint words" => Column(made, 1).Name.Text == "exclude",
			"table foreign key bare"      => Element(made, 2) is Constraint.ForeignKey { Columns.Count: 2, References.Columns.Count: 0, Name: not null },
			_                             => throw new ArgumentOutOfRangeException(nameof(expected), expected, null),
		};

		Assert.True(holds, $"{text}: {made}");
	}

	// ── Defaults, collations and names, as pg_dump writes them ─────────────────

	/// <summary>
	/// A column's COLLATE after its DEFAULT is the column's, as gram.y's b_expr reads no COLLATE, and pg_dump writes a collated
	/// column with a default so: read either way round, it is one tree, and the written text reads back.
	/// </summary>
	[Theory]
	[InlineData("CREATE TABLE t (a text COLLATE \"C\" DEFAULT 'x')")]
	[InlineData("CREATE TABLE t (a text COLLATE pg_catalog.\"C\" DEFAULT ''::text)")]
	[InlineData("CREATE TABLE t (a int COLLATE \"C\" DEFAULT 1)")]
	[InlineData("CREATE TABLE t (a text DEFAULT 'x'::text COLLATE pg_catalog.\"C\")")]
	[InlineData("CREATE TABLE t (a text DEFAULT 'a' || 'b' COLLATE \"C\" NOT NULL)")]
	public void A_collation_after_a_default_is_the_columns(string text)
	{
		var column = Column(Holds(text));

		Assert.True(column is { Generation: ColumnGeneration.Default { Value: not Expression.Collate }, Collation: not null }, $"{text}: {column}");
	}

	/// <summary>A default gram.y's b_expr reads: one comparison, IS [NOT] DISTINCT FROM, IS [NOT] DOCUMENT; no zone.</summary>
	[Theory]
	[InlineData("CREATE TABLE t (a bool DEFAULT b IS DISTINCT FROM c)",        true)]
	[InlineData("CREATE TABLE t (a bool DEFAULT b IS NOT DISTINCT FROM c + 1)", true)]
	[InlineData("CREATE TABLE t (a bool DEFAULT b IS NOT DOCUMENT)",           true)]
	[InlineData("CREATE TABLE t (a bool DEFAULT 1 < 2)",                       true)]
	[InlineData("CREATE TABLE t (a timestamp DEFAULT now() AT TIME ZONE 'utc')", false)]
	[InlineData("CREATE TABLE t (a bool DEFAULT b AND c)",                     false)]
	[InlineData("CREATE TABLE t (a bool DEFAULT b IS NULL)",                   false)]
	public void A_default_is_gram_ys_b_expr(string text, bool read)
	{
		if (read)
			Holds(text);
		else
			Assert.False(PostgreSqlParser.TryParseStatement(text).IsSuccess, text);
	}

	/// <summary>
	/// A default that is no b_expr — built by hand — is written in brackets, and reads back as the same default inside
	/// them, where written bare it would be the column's collation, or refused.
	/// </summary>
	[Theory]
	[InlineData("'x' COLLATE \"C\"")]
	[InlineData("b AT TIME ZONE 'utc'")]
	[InlineData("b AND c")]
	[InlineData("b IS NULL")]
	[InlineData("b IN (1, 2)")]
	public void A_default_that_is_no_b_expr_is_written_in_brackets(string expression)
	{
		var value   = PostgreSqlParser.ParseExpression(expression);
		var tree    = Table(Int(null, new ColumnGeneration.Default(value)));
		var written = PostgreSqlWriter.Write(tree);
		var back    = PostgreSqlParser.TryParseStatement(written);

		Assert.True(back.IsSuccess, $"written as {written}: {back.Error}");
		Assert.Equal(Table(Int(null, new ColumnGeneration.Default(new Expression.Parenthesized(value)))), back.Value);
	}

	/// <summary>The server reads these, and so does this: a typed or a partition's column's COLLATE, a named generation.</summary>
	[Theory]
	[InlineData("CREATE TABLE t OF typ (a WITH OPTIONS COLLATE \"C\")",          "typed collation")]
	[InlineData("CREATE TABLE p PARTITION OF t (a COLLATE \"C\") DEFAULT",       "partition collation")]
	[InlineData("CREATE TABLE t (a int CONSTRAINT c GENERATED ALWAYS AS IDENTITY)", "named identity")]
	[InlineData("CREATE TABLE t (a int CONSTRAINT c GENERATED ALWAYS AS (1) STORED)", "named generation")]
	[InlineData("CREATE TABLE t (a int CONSTRAINT d DEFAULT 1 NOT NULL)",           "named default")]
	[InlineData("CREATE TABLE t (a int) PARTITION BY U&\"list\" (a)",              "unicode strategy")]
	[InlineData("CREATE TABLE t (a int) PARTITION BY U&\"\\006Cist\" (a)",        "escaped strategy")]
	[InlineData("CREATE TABLE t OF typ (a WITH OPTIONS CONSTRAINT n DEFAULT 1)",   "typed named default")]
	[InlineData("CREATE TABLE p PARTITION OF t (b WITH OPTIONS CONSTRAINT n DEFAULT 'x' COLLATE \"C\") FOR VALUES IN (1)", "partition named default")]
	[InlineData("CREATE TABLE p PARTITION OF t (b WITH OPTIONS GENERATED ALWAYS AS (a * 3) STORED) FOR VALUES IN (1)", "partition generation")]
	[InlineData("CREATE TABLE p PARTITION OF t (b CONSTRAINT g GENERATED ALWAYS AS (a * 3) STORED) DEFAULT", "partition named generation")]
	[InlineData("CREATE TABLE t OF typ (a WITH OPTIONS GENERATED BY DEFAULT AS IDENTITY (START WITH 5))", "typed identity")]
	[InlineData("CREATE TABLE t OF typ (a WITH OPTIONS DEFAULT 1 NOT NULL)",       "typed plain default")]
	public void What_the_server_reads_is_read(string text, string expected)
	{
		var made    = (Statement.CreateTable)Holds(text);
		var options = made.Contents switch
		{
			TableContents.Typed { Items: [TableElement.ColumnOptions typed] }       => typed.Options,
			TableContents.Elements { Items: [TableElement.ColumnOptions partition] } => partition.Options,
			_                                                                         => null,
		};
		var holds = expected switch
		{
			"typed collation" or "partition collation" => options is { Collation: not null },
			"typed named default"        => options is { Default: null, Generation: ColumnGeneration.Default { Name: not null } },
			"partition named default"    => options is { Default: null, Generation: ColumnGeneration.Default { Name: not null }, Collation: not null },
			"partition generation"       => options is { Default: null, Generation: ColumnGeneration.Generated { Name: null, Storage: GenerationStorage.Stored } },
			"partition named generation" => options is { Generation: ColumnGeneration.Generated { Name: not null } },
			"typed identity"             => options is { Generation: ColumnGeneration.Identity { Generation: IdentityGeneration.ByDefault, Options: [_] } },
			"typed plain default"        => options is { Default: not null, Generation: null, Constraints: [Constraint.NotNull] },
			"named identity"   => Column(made).Generation is ColumnGeneration.Identity { Name: not null },
			"named generation" => Column(made).Generation is ColumnGeneration.Generated { Name: not null },
			"named default"    => Column(made) is { Generation: ColumnGeneration.Default { Name: not null }, Constraints: [Constraint.NotNull] },
			_                  => made.PartitionBy is { Strategy.Style: IdentifierStyle.UnicodeDelimited },
		};

		Assert.True(holds, $"{text}: {made}");

		// A default with no name is the standard's slot: a text the standard's parser reads too is one tree.
		if (expected == "typed plain default")
			Assert.Equal(SqlStandardParser.ParseStatement(text), made);
	}

	/// <summary>gram.y's key_match refuses MATCH PARTIAL in its action (not yet implemented), and so does this.</summary>
	[Theory]
	[InlineData("CREATE TABLE t (a int REFERENCES u MATCH PARTIAL)")]
	[InlineData("CREATE TABLE t (a int, FOREIGN KEY (a) REFERENCES u MATCH PARTIAL)")]
	public void Match_partial_is_refused(string text)
	{
		Assert.False(PostgreSqlParser.TryParseStatement(text).IsSuccess, text);
	}

	/// <summary>SETOF before a type is written back, and keeps the array bounds after the type.</summary>
	[Theory]
	[InlineData("DROP FUNCTION f(SETOF int)")]
	[InlineData("COMMENT ON FUNCTION f(SETOF int[]) IS 'x'")]
	[InlineData("DROP CAST (SETOF int AS text)")]
	[InlineData("CREATE TABLE t (a SETOF int)")]
	[InlineData("SELECT a::SETOF int[]")]
	[InlineData("SELECT CAST(1 AS SETOF int)")]
	[InlineData("SELECT TREAT(a AS SETOF t)")]
	[InlineData("PREPARE q(SETOF int, int) AS SELECT 1")]
	[InlineData("SELECT a::SETOF int[][3]")]
	public void Setof_writes_back(string text)
	{
		Holds(text);
		Assert.NotEqual(PostgreSqlParser.ParseStatement("DROP FUNCTION f(SETOF int)"), PostgreSqlParser.ParseStatement("DROP FUNCTION f(SETOF int[])"));
	}

	/// <summary>SETOF is a record around the whole type after it, its array bounds included.</summary>
	[Fact]
	public void Setof_holds_the_whole_type_after_it()
	{
		var cast = (Expression.Cast)PostgreSqlParser.ParseExpression("a::SETOF int[]");

		Assert.Equal(new DataType.SetOf(new DataType.Array(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }) { Brackets = true }), cast.Target);
	}

	/// <summary>
	/// SETOF stands only before a type written in full: inside an array's element, after another SETOF, as a typed
	/// literal's type and as a sequence's AS the writer refuses it, where it would write a text that reads back as another
	/// tree (<c>SETOF int[]</c>, a set of arrays) or does not read at all.
	/// </summary>
	[Theory]
	[InlineData("array element")]
	[InlineData("array of arrays")]
	[InlineData("multiset element")]
	[InlineData("setof setof")]
	[InlineData("typed literal")]
	[InlineData("sequence as")]
	public void Setof_inside_a_type_is_refused(string where)
	{
		var setOf = new DataType.SetOf(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int });
		var one   = new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger);

		ISqlNode tree = where switch
		{
			"array element"    => new Expression.Cast(one, new DataType.Array(setOf) { Brackets = true }) { Spelling = CastSpelling.DoubleColon },
			"array of arrays"  => new Expression.Cast(one, new DataType.Array(new DataType.Array(setOf) { Brackets = true }) { Brackets = true }),
			"multiset element" => new Expression.Cast(one, new DataType.Multiset(setOf)),
			"setof setof"      => new Expression.Cast(one, new DataType.SetOf(setOf)),
			"typed literal"    => new LiteralValue.Typed(setOf, "1"),
			_                  => Table(Int(null, new ColumnGeneration.Identity(IdentityGeneration.Always, [new SequenceOption.DataTypeOption(setOf)]))),
		};

		var refusal = Assert.ThrowsAny<ArgumentException>(() => PostgreSqlWriter.Write(tree));

		Assert.Contains("SETOF", refusal.Message, StringComparison.Ordinal);
	}

	/// <summary>The other writers refuse SETOF, which only PostgreSQL reads.</summary>
	[Fact]
	public void The_other_writers_refuse_setof()
	{
		var tree = new Expression.Cast(new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger), new DataType.SetOf(new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }));

		Assert.ThrowsAny<ArgumentException>(() => SqlWriter.Write(tree));
		Assert.ThrowsAny<ArgumentException>(() => TransactSqlWriter.Write(tree));
		Assert.Equal("CAST(1 AS SETOF INT)", PostgreSqlWriter.Write(tree));
	}

	/// <summary>
	/// A typed table's column options hold a default with no name in the standard's slot and anything else in
	/// <c>Generation</c>: the writer refuses both at once, and an unnamed default in <c>Generation</c>, which would read back
	/// as the other; the other writers refuse <c>Generation</c>, which only PostgreSQL reads.
	/// </summary>
	[Theory]
	[InlineData("both")]
	[InlineData("unnamed default")]
	[InlineData("standard")]
	public void Column_options_hold_a_default_once(string what)
	{
		var one     = new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger);
		var options = what switch
		{
			"both"            => new ColumnOptionList(null, one, []) { Generation = new ColumnGeneration.Default(one) { Name = T } },
			"unnamed default" => new ColumnOptionList(null, null, []) { Generation = new ColumnGeneration.Default(one) },
			_                 => new ColumnOptionList(null, null, []) { Generation = new ColumnGeneration.Default(one) { Name = T } },
		};
		var tree = new Statement.CreateTable { Name = T, Contents = new TableContents.Typed(T, null, [new TableElement.ColumnOptions(A, options)]) };

		if (what == "standard")
		{
			Assert.ThrowsAny<ArgumentException>(() => SqlWriter.Write(tree));
			Assert.ThrowsAny<ArgumentException>(() => TransactSqlWriter.Write(tree));
			Assert.Equal("CREATE TABLE t OF t (a WITH OPTIONS CONSTRAINT t DEFAULT 1)", PostgreSqlWriter.Write(tree));
			return;
		}

		Assert.ThrowsAny<ArgumentException>(() => PostgreSqlWriter.Write(tree));
	}

	/// <summary>The other writers refuse a named generation and a typed column's collation, which only PostgreSQL reads.</summary>
	[Fact]
	public void The_other_writers_refuse_a_named_generation_and_a_typed_collation()
	{
		var named = Table(Int(null, new ColumnGeneration.Default(new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger)) { Name = T }));
		var typed = new Statement.CreateTable
		{
			Name     = T,
			Contents = new TableContents.Typed(T, null, [new TableElement.ColumnOptions(A, new ColumnOptionList(null, null, []) { Collation = new CollationName(T) })]),
		};

		foreach (var tree in new Statement[] { named, typed })
		{
			Assert.ThrowsAny<ArgumentException>(() => SqlWriter.Write(tree));
			Assert.ThrowsAny<ArgumentException>(() => TransactSqlWriter.Write(tree));
			Assert.True(PostgreSqlParser.TryParseStatement(PostgreSqlWriter.Write(tree)).IsSuccess);
		}
	}

	/// <summary>T-SQL's typed column, INSERT BULK's, refuses what only PostgreSQL reads on a column rather than dropping it.</summary>
	[Theory]
	[InlineData("storage")]
	[InlineData("compression")]
	[InlineData("no inherit")]
	[InlineData("not valid")]
	[InlineData("not null column")]
	public void T_SQLs_typed_column_refuses_what_only_PostgreSQL_reads(string what)
	{
		var notNull = new Constraint.NotNull();
		var column  = new ColumnDefinition(A, ((Statement.InsertBulk)TransactSqlParser.ParseStatement("INSERT BULK t (a INT)")).Columns[0].Type, null, [], null);

		column = what switch
		{
			"storage"         => column with { Storage = new Identifier("plain") },
			"compression"     => column with { Compression = new Identifier("lz4") },
			"no inherit"      => column with { Constraints = [notNull with { NoInherit = true }] },
			"not valid"       => column with { Constraints = [notNull with { NotValid = true }] },
			_                 => column with { Constraints = [notNull with { Column = A }] },
		};

		Assert.ThrowsAny<ArgumentException>(() => TransactSqlWriter.Write(new Statement.InsertBulk(T, [column], [])));
	}

	// ── SELECT INTO ────────────────────────────────────────────────────────────

	[Theory]
	[InlineData("SELECT a INTO x FROM t",                                 "plain")]
	[InlineData("SELECT INTO x",                                          "no targets")]
	[InlineData("SELECT DISTINCT a INTO TEMP TABLE s.x FROM t WHERE a > 0", "temp table")]
	[InlineData("SELECT a INTO LOCAL TEMPORARY x FROM t",                 "local temporary")]
	[InlineData("SELECT a INTO UNLOGGED TABLE x FROM t",                  "unlogged")]
	[InlineData("SELECT a INTO TABLE x FROM t",                           "table")]
	[InlineData("SELECT a INTO temp FROM t",                              "a table named temp")]
	[InlineData("SELECT 1 INTO unlogged",                                 "a table named unlogged")]
	[InlineData("WITH c AS (SELECT 1) SELECT * INTO x FROM c ORDER BY 1 LIMIT 1", "with and clauses")]
	[InlineData("SELECT 1 INTO x UNION SELECT 2",                         "the first of a union")]
	[InlineData("SELECT 1 INTO table FROM t",                             "refused: a table named table")]
	[InlineData("SELECT 1 INTO x, y",                                     "refused: two tables")]
	public void A_select_into_builds_its_record(string text, string expected)
	{
		if (expected.StartsWith("refused", StringComparison.Ordinal))
		{
			Assert.False(PostgreSqlParser.TryParseStatement(text).IsSuccess);
			return;
		}

		var made   = Holds(text);
		var select = ((Statement.Select)made).Query;
		var into   = (select as Query.Select)?.IntoTable;
		var holds  = expected switch
		{
			"plain"                  => into is { Table: [{ Text: "x" }], Scope: null, Unlogged: false, TableKeyword: false, FileGroup: null },
			"no targets"             => select is Query.Select { Columns.Count: 0, IntoTable: not null },
			"temp table"             => into is { Scope: TableScope.Temporary, TempWord: true, TableKeyword: true, Table.Count: 2 },
			"local temporary"        => into is { Scope: TableScope.LocalTemporary, TempWord: false },
			"unlogged"               => into is { Unlogged: true, TableKeyword: true },
			"table"                  => into is { TableKeyword: true, Scope: null },
			"a table named temp"     => into is { Table: [{ Text: "temp" }], Scope: null },
			"a table named unlogged" => into is { Table: [{ Text: "unlogged" }], Unlogged: false },
			"with and clauses"       => select is Query.Select { With: not null, IntoTable: not null, OrderBy: not null, Limit: not null },
			"the first of a union"   => into is not null && select.SetOperations.Count == 1,
			_                        => throw new ArgumentOutOfRangeException(nameof(expected), expected, null),
		};

		Assert.True(holds, $"{text}: {made}");
	}

	/// <summary>EXPLAIN explains a table made of a query, as gram.y's ExplainableStmt reads CreateAsStmt; any other CREATE TABLE it refuses.</summary>
	[Fact]
	public void Explain_explains_a_table_made_of_a_query()
	{
		Assert.True(Holds("EXPLAIN ANALYZE CREATE TABLE t AS SELECT 1") is Statement.Explain { Statement: Statement.CreateTable { Contents: TableContents.AsQuery } });
		Assert.False(PostgreSqlParser.TryParseStatement("EXPLAIN CREATE TABLE t (a int)").IsSuccess);
	}

	[Fact]
	public void A_select_into_T_SQL_reads_is_one_tree()
	{
		const string text = "SELECT a INTO x FROM t";

		Assert.Equal(TransactSqlParser.ParseStatement(text), PostgreSqlParser.ParseStatement(text));
	}

	/// <summary>
	/// The server's own refusals in analysis, of what a column says twice or says against itself, which the tree has one slot
	/// for: the grammar refuses them where the server does, and the oracle fixture records each with the server's verdict.
	/// </summary>
	[Theory]
	[InlineData("CREATE TABLE t (a int DEFAULT 1 DEFAULT 2)")]
	[InlineData("CREATE TABLE t (a int DEFAULT 1 GENERATED ALWAYS AS IDENTITY)")]
	[InlineData("CREATE TABLE t (a int GENERATED ALWAYS AS (1) STORED GENERATED ALWAYS AS (2) STORED)")]
	[InlineData("CREATE TABLE t (a int NULL NOT NULL)")]
	[InlineData("CREATE TABLE t (a int DEFERRABLE)")]
	[InlineData("CREATE TABLE t (a int NOT NULL DEFERRABLE)")]
	[InlineData("CREATE TABLE t (a int CHECK (a > 0) INITIALLY DEFERRED)")]
	[InlineData("CREATE TABLE t (a int UNIQUE ENFORCED)")]
	[InlineData("CREATE TABLE t (a int UNIQUE DEFERRABLE DEFERRABLE)")]
	[InlineData("CREATE TABLE t (a int REFERENCES u INITIALLY DEFERRED NOT DEFERRABLE)")]
	[InlineData("CREATE TABLE t (a int DEFAULT 1 DEFERRABLE)")]
	public void A_column_said_twice_or_against_itself_is_refused(string text)
	{
		Assert.False(PostgreSqlParser.TryParseStatement(text).IsSuccess, text);
	}

	// ── One tree with the standard's and T-SQL's readings ──────────────────────

	[Theory]
	[InlineData("CREATE TABLE t (a INT NOT NULL, b VARCHAR(10) DEFAULT 'x', PRIMARY KEY (a), CHECK (a > 0), FOREIGN KEY (b) REFERENCES u (c) ON DELETE CASCADE)")]
	[InlineData("CREATE GLOBAL TEMPORARY TABLE t (a INT) ON COMMIT PRESERVE ROWS")]
	[InlineData("CREATE LOCAL TEMPORARY TABLE t (a INT) ON COMMIT DELETE ROWS")]
	[InlineData("CREATE TABLE t (a INT CONSTRAINT k UNIQUE, b INT REFERENCES u MATCH SIMPLE ON UPDATE NO ACTION ON DELETE SET NULL)")]
	[InlineData("CREATE TABLE t (a INT, CONSTRAINT u UNIQUE NULLS NOT DISTINCT (a) DEFERRABLE INITIALLY DEFERRED)")]
	[InlineData("CREATE TABLE t (a INT, CONSTRAINT c CHECK (a > 0) INITIALLY IMMEDIATE NOT DEFERRABLE)")]
	[InlineData("CREATE TABLE t (a INT GENERATED ALWAYS AS IDENTITY (START WITH 1 INCREMENT BY 2 MAXVALUE 10 NO MINVALUE CYCLE), b INT GENERATED ALWAYS AS (a + 1))")]
	[InlineData("CREATE TABLE t (a INT, b INT, PRIMARY KEY (a, b WITHOUT OVERLAPS))")]
	[InlineData("CREATE TABLE t (a INT, b INT, FOREIGN KEY (a, PERIOD b) REFERENCES u (c, PERIOD d))")]
	[InlineData("CREATE TABLE t (a INT COLLATE \"C\", LIKE u INCLUDING DEFAULTS EXCLUDING IDENTITY)")]
	[InlineData("CREATE TABLE t OF typ")]
	public void A_table_the_standard_reads_is_one_tree(string text)
	{
		var standard   = Spellings.WithoutImpliedDefaults(SqlStandardParser.ParseStatement(text));
		var postgreSql = Spellings.WithoutImpliedDefaults(PostgreSqlParser.ParseStatement(text));

		Assert.True(standard.Equals(postgreSql), $"{text}:\n  the standard: {SqlWriter.Write(standard)}\n  PostgreSQL:   {PostgreSqlWriter.Write(postgreSql)}\n  {standard}\n  {postgreSql}");
	}

	/// <summary>
	/// Brackets around the whole of a table's query are the record's, as the standard's grammar requires them: a text the
	/// standard reads is one tree, and brackets the query has clauses after stay its own.
	/// </summary>
	[Theory]
	[InlineData("CREATE TABLE t (a, b) AS (SELECT c, d FROM u) WITH NO DATA",    false, false)]
	[InlineData("CREATE TABLE t AS ((SELECT c FROM u)) WITH DATA",               false, true)]
	[InlineData("CREATE TABLE t AS (SELECT c FROM u) UNION (SELECT d FROM v)",   true,  true)]
	[InlineData("CREATE TABLE t AS (SELECT c FROM u) ORDER BY 1",                true,  true)]
	[InlineData("CREATE TABLE t AS (SELECT c FROM u) LIMIT 1",                   true,  true)]
	[InlineData("CREATE TABLE t AS SELECT c FROM u",                             true,  false)]
	public void Brackets_around_a_tables_whole_query_are_the_records(string text, bool omitted, bool parenthesized)
	{
		var made  = (Statement.CreateTable)Holds(text);
		var query = (TableContents.AsQuery)made.Contents;

		Assert.Equal(omitted, query.BracketsOmitted);
		Assert.Equal(parenthesized, query.Query is Query.Parenthesized);

		if (!omitted && text.Contains("DATA", StringComparison.Ordinal))
			Assert.Equal(SqlStandardParser.ParseStatement(text), made);
	}

	[Theory]
	[InlineData("CREATE TABLE s.t (a INT, CHECK (a > 0), FOREIGN KEY (a) REFERENCES u (b))")]
	[InlineData("CREATE TABLE t (a INT, b INT, CONSTRAINT c CHECK (a > b))")]
	[InlineData("CREATE TABLE t (a, b) AS SELECT c, d FROM u")]
	[InlineData("CREATE TABLE t (a, b) AS (SELECT c, d FROM u)")]
	public void A_table_T_SQL_reads_is_one_tree(string text)
	{
		Assert.Equal(Spellings.WithoutImpliedDefaults(TransactSqlParser.ParseStatement(text)), Spellings.WithoutImpliedDefaults(PostgreSqlParser.ParseStatement(text)));
	}

	[Theory]
	[InlineData("CREATE TABLE t (a INT NOT NULL, b VARCHAR(10), CONSTRAINT k PRIMARY KEY (a))")]
	[InlineData("CREATE TABLE t (a INT DEFAULT 1, b INT UNIQUE)")]
	public void A_table_T_SQL_reads_is_another_tree(string text)
	{
		var transactSql = TransactSqlParser.ParseStatement(text);
		var postgreSql  = PostgreSqlParser.ParseStatement(text);

		// T-SQL keeps a column's qualifiers in its own Options, in the order written, and a key's columns as keys with their
		// directions; PostgreSQL builds the standard's slots, as the standard's parser does. The trees differ there, on
		// purpose, and the standard's is PostgreSQL's.
		Assert.NotEqual(transactSql, postgreSql);
		Assert.Equal(SqlStandardParser.ParseStatement(text), postgreSql);
	}

	// ── The writers ────────────────────────────────────────────────────────────

	static readonly QualifiedName T = new(new Identifier("t"));
	static readonly Identifier A = new("a");

	static Statement.CreateTable Table(TableElement element)
	{
		return new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([element]) };
	}

	static TableElement.Column Int(Constraint? constraint = null, ColumnGeneration? generation = null)
	{
		return new TableElement.Column(new ColumnDefinition(A, new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int }, generation, constraint is null ? [] : [constraint], null));
	}

	[Theory]
	[InlineData("unlogged")]
	[InlineData("temp word")]
	[InlineData("temporary scope")]
	[InlineData("on commit drop")]
	[InlineData("inherits")]
	[InlineData("partition of")]
	[InlineData("tablespace")]
	[InlineData("storage")]
	[InlineData("generation storage")]
	[InlineData("no inherit")]
	[InlineData("not valid")]
	[InlineData("null")]
	[InlineData("exclude")]
	[InlineData("include")]
	[InlineData("existing index")]
	[InlineData("delete columns")]
	[InlineData("like comments")]
	[InlineData("options without the words")]
	public void The_other_writers_refuse_what_only_PostgreSQL_reads(string kind)
	{
		Statement tree = kind switch
		{
			"unlogged"           => Table(Int()) with { Unlogged = true },
			"temp word"          => Table(Int()) with { Scope = TableScope.LocalTemporary, TempWord = true },
			"temporary scope"    => Table(Int()) with { Scope = TableScope.Temporary },
			"on commit drop"     => Table(Int()) with { Scope = TableScope.GlobalTemporary, OnCommit = TableCommitAction.Drop },
			"inherits"           => Table(Int()) with { Inherits = [T] },
			"partition of"       => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([]), PartitionOf = new PartitionParent(T, new PartitionBound.Default()) },
			"tablespace"         => Table(Int()) with { Tablespace = A },
			"storage"            => Table(new TableElement.Column(((TableElement.Column)Int()).Definition with { Storage = A })),
			"generation storage" => Table(Int(null, new ColumnGeneration.Generated(new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger)) { Storage = GenerationStorage.Stored })),
			"no inherit"         => Table(Int(new Constraint.NotNull { NoInherit = true })),
			"not valid"          => Table(new TableElement.TableConstraint(new Constraint.Check(new Expression.Reference(new QualifiedName(A))) { NotValid = true })),
			"null"               => Table(Int(new Constraint.Null())),
			"exclude"            => Table(new TableElement.TableConstraint(new Constraint.Exclude(null, [new ExclusionElement(new IndexElement(new Expression.Reference(new QualifiedName(A))), new QualifiedName(new Identifier("=")))]))),
			"include"            => Table(new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.Unique, null, [A]) { Include = [A] })),
			"existing index"     => Table(new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.Unique, null, []) { ExistingIndex = A })),
			"delete columns"     => Table(Int(new Constraint.ForeignKey([], null, new ReferencesSpecification(T, [], null, null, null, ReferentialAction.SetNull) { OnDeleteColumns = [A] }))),
			"like comments"      => Table(new TableElement.Like(T, [LikeOption.IncludingComments])),
			_                    => new Statement.CreateTable { Name = T, Contents = new TableContents.Typed(T, null, [new TableElement.ColumnOptions(A, new ColumnOptionList(null, null, [])) { WithOptionsOmitted = true }]) },
		};

		Assert.ThrowsAny<ArgumentException>(() => SqlWriter.Write(tree));
		Assert.ThrowsAny<ArgumentException>(() => TransactSqlWriter.Write(tree));

		var written = PostgreSqlWriter.Write(tree);

		Assert.True(PostgreSqlParser.TryParseStatement(written).IsSuccess, written);
	}

	[Theory]
	[InlineData("a deferrable check at the table")]
	[InlineData("a not valid column constraint")]
	[InlineData("a deferrable column check")]
	[InlineData("a key at the table with no columns")]
	[InlineData("a table not null with no column")]
	[InlineData("a column not null naming a column")]
	[InlineData("a partition of with a query")]
	[InlineData("a hash bound with one modulus")]
	[InlineData("T-SQL's kind")]
	[InlineData("a temp word with no scope")]
	[InlineData("unlogged and temporary")]
	[InlineData("delete columns after cascade")]
	public void The_PostgreSQL_writer_refuses_what_it_cannot_read_back(string kind)
	{
		var check = new Constraint.Check(new Expression.Reference(new QualifiedName(A)));
		Statement tree = kind switch
		{
			"a deferrable check at the table"   => Table(new TableElement.TableConstraint(check with { Characteristics = new ConstraintCharacteristics(null, true, null) })),
			"a not valid column constraint"     => Table(Int(check with { NotValid = true })),
			"a deferrable column check"         => Table(Int(check with { Characteristics = new ConstraintCharacteristics(null, true, null) })),
			"a key at the table with no columns" => Table(new TableElement.TableConstraint(new Constraint.Unique(UniqueKind.Unique, null, []))),
			"a table not null with no column"   => Table(new TableElement.TableConstraint(new Constraint.NotNull())),
			"a column not null naming a column" => Table(Int(new Constraint.NotNull { Column = A })),
			"a partition of with a query"       => new Statement.CreateTable { Name = T, Contents = new TableContents.AsQuery([], new Query.Select { Columns = [new SelectColumn.All()] }, null), PartitionOf = new PartitionParent(T, new PartitionBound.Default()) },
			"a hash bound with one modulus"     => new Statement.CreateTable { Name = T, Contents = new TableContents.Elements([]), PartitionOf = new PartitionParent(T, new PartitionBound.Hash([new Option(new Identifier("modulus"), new LiteralValue.Numeric("4", NumericLiteralKind.DecimalInteger), [])])) },
			"T-SQL's kind"                      => Table(Int()) with { Kind = TableKind.Node },
			"a temp word with no scope"         => Table(Int()) with { TempWord = true },
			"unlogged and temporary"            => Table(Int()) with { Unlogged = true, Scope = TableScope.Temporary },
			_                                   => Table(Int(new Constraint.ForeignKey([], null, new ReferencesSpecification(T, [], null, null, null, ReferentialAction.Cascade) { OnDeleteColumns = [A] }))),
		};

		Assert.ThrowsAny<ArgumentException>(() => PostgreSqlWriter.Write(tree));
	}
}
