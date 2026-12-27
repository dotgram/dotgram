using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Sql.Ast;

using Xunit;

using Ast = DotGram.Sql.Ast;

namespace DotGram.Sql.Tests;

/// <summary>
/// The defaults a dialect's own reference names, set by that dialect's parser where the word was left out, with the flag
/// that says so; and the places where the reference names none, where the property stays null. The rows are those of
/// <c>docs/sql-implied-defaults.md</c>.
/// </summary>
/// <remarks>
/// Each implied row is two texts that mean the same: the word left out and the word written. The two trees hold the same
/// value, are unequal under record equality, which compares the flag, and equal under <see cref="SqlComparer.Semantic"/>,
/// which leaves it out. Each is written back to its own text by its dialect's writer; beside any other value the flag is
/// passed over and the value written, so a parsed tree whose value is changed, and nothing else, prints the new value.
/// </remarks>
[Trait("Stack", "small")]
public sealed class ImpliedDefaultTests
{
	/// <summary>One implied default: the dialect, the text without the word and with it, and where the value is held.</summary>
	sealed record Implied(string Dialect, string Omitted, string Written, Type Node, string Property, object Default, object Other);

	/// <summary>One place whose reference names no default: the text, and the property that stays null there.</summary>
	sealed record Silent(string Dialect, string Text, Type Node, string Property);

	static readonly Dictionary<string, Implied> ImpliedRows = new(StringComparer.Ordinal)
	{
		// PostgreSQL 18: each DROP page that reads CASCADE and RESTRICT names RESTRICT the default.
		["PostgreSQL DROP TABLE"]              = new("PostgreSQL", "DROP TABLE t", "DROP TABLE t RESTRICT", typeof(Statement.DropTable), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP VIEW"]               = new("PostgreSQL", "DROP VIEW v", "DROP VIEW v RESTRICT", typeof(Statement.DropView), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP MATERIALIZED VIEW"]  = new("PostgreSQL", "DROP MATERIALIZED VIEW v", "DROP MATERIALIZED VIEW v RESTRICT", typeof(Statement.DropView), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP SCHEMA"]             = new("PostgreSQL", "DROP SCHEMA s", "DROP SCHEMA s RESTRICT", typeof(Statement.DropSchema), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP SEQUENCE"]           = new("PostgreSQL", "DROP SEQUENCE s", "DROP SEQUENCE s RESTRICT", typeof(Statement.DropSequence), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP COLLATION"]          = new("PostgreSQL", "DROP COLLATION c", "DROP COLLATION c RESTRICT", typeof(Statement.DropCollation), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP DOMAIN"]             = new("PostgreSQL", "DROP DOMAIN d", "DROP DOMAIN d RESTRICT", typeof(Statement.DropDomain), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP TYPE"]               = new("PostgreSQL", "DROP TYPE t", "DROP TYPE t RESTRICT", typeof(Statement.DropType), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP FUNCTION"]           = new("PostgreSQL", "DROP FUNCTION f", "DROP FUNCTION f RESTRICT", typeof(Statement.DropRoutine), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP TRIGGER"]            = new("PostgreSQL", "DROP TRIGGER g ON t", "DROP TRIGGER g ON t RESTRICT", typeof(Statement.DropTrigger), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP INDEX"]              = new("PostgreSQL", "DROP INDEX i", "DROP INDEX i RESTRICT", typeof(Statement.DropObject), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP EXTENSION"]          = new("PostgreSQL", "DROP EXTENSION e", "DROP EXTENSION e RESTRICT", typeof(Statement.DropObject), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL DROP RULE"]               = new("PostgreSQL", "DROP RULE r ON t", "DROP RULE r ON t RESTRICT", typeof(Statement.DropObject), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL TRUNCATE behavior"]       = new("PostgreSQL", "TRUNCATE t", "TRUNCATE t RESTRICT", typeof(Statement.TruncateTable), "Behavior", DropBehavior.Restrict, DropBehavior.Cascade),
		["PostgreSQL TRUNCATE identity"]       = new("PostgreSQL", "TRUNCATE t", "TRUNCATE t CONTINUE IDENTITY", typeof(Statement.TruncateTable), "Identity", IdentityRestart.Continue, IdentityRestart.Restart),

		// PostgreSQL 18: the sort direction, in a query's ORDER BY and where the pages send the reader to it.
		["PostgreSQL ORDER BY"]                = new("PostgreSQL", "SELECT a FROM t ORDER BY a", "SELECT a FROM t ORDER BY a ASC", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["PostgreSQL aggregate ORDER BY"]      = new("PostgreSQL", "SELECT string_agg(a, ',' ORDER BY a) FROM t", "SELECT string_agg(a, ',' ORDER BY a ASC) FROM t", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["PostgreSQL WITHIN GROUP"]            = new("PostgreSQL", "SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY a) FROM t", "SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY a ASC) FROM t", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["PostgreSQL window ORDER BY"]         = new("PostgreSQL", "SELECT sum(a) OVER (ORDER BY a) FROM t", "SELECT sum(a) OVER (ORDER BY a ASC) FROM t", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["PostgreSQL EXCLUDE element"]         = new("PostgreSQL", "CREATE TABLE t (a int, EXCLUDE USING gist (a WITH =))", "CREATE TABLE t (a int, EXCLUDE USING gist (a ASC WITH =))", typeof(IndexElement), "Direction", SortDirection.Asc, SortDirection.Desc),

		// PostgreSQL 18: the other defaults its pages name.
		["PostgreSQL SELECT"]                  = new("PostgreSQL", "SELECT a FROM t", "SELECT ALL a FROM t", typeof(Query.Select), "Quantifier", SetQuantifier.All, SetQuantifier.Distinct),
		["PostgreSQL SET"]                     = new("PostgreSQL", "SET a TO 1", "SET SESSION a TO 1", typeof(Statement.SetParameter), "Scope", SetScope.Session, SetScope.Local),
		["PostgreSQL SET TIME ZONE"]           = new("PostgreSQL", "SET TIME ZONE 'UTC'", "SET SESSION TIME ZONE 'UTC'", typeof(Statement.SetTimeZone), "Scope", SetScope.Session, SetScope.Local),
		["PostgreSQL SET ROLE"]                = new("PostgreSQL", "SET ROLE r", "SET SESSION ROLE r", typeof(Statement.SetRole), "Scope", SetScope.Session, SetScope.Local),
		["PostgreSQL SET SESSION AUTHORIZATION"] = new("PostgreSQL", "SET SESSION AUTHORIZATION u", "SET SESSION SESSION AUTHORIZATION u", typeof(Statement.SetSessionAuthorization), "Scope", SetScope.Session, SetScope.Local),
		["PostgreSQL frame exclusion"]         = new("PostgreSQL", "SELECT sum(a) OVER (ROWS UNBOUNDED PRECEDING) FROM t", "SELECT sum(a) OVER (ROWS UNBOUNDED PRECEDING EXCLUDE NO OTHERS) FROM t", typeof(WindowFrame), "Exclusion", WindowFrameExclusion.NoOthers, WindowFrameExclusion.Ties),
		["PostgreSQL ON DELETE"]               = new("PostgreSQL", "CREATE TABLE t (a int REFERENCES u)", "CREATE TABLE t (a int REFERENCES u ON DELETE NO ACTION)", typeof(ReferencesSpecification), "OnDelete", ReferentialAction.NoAction, ReferentialAction.Cascade),
		["PostgreSQL ON UPDATE"]               = new("PostgreSQL", "CREATE TABLE t (a int REFERENCES u)", "CREATE TABLE t (a int REFERENCES u ON UPDATE NO ACTION)", typeof(ReferencesSpecification), "OnUpdate", ReferentialAction.NoAction, ReferentialAction.Cascade),
		["PostgreSQL MATCH"]                   = new("PostgreSQL", "CREATE TABLE t (a int REFERENCES u)", "CREATE TABLE t (a int REFERENCES u MATCH SIMPLE)", typeof(ReferencesSpecification), "Match", Ast.MatchType.Simple, Ast.MatchType.Full),
		["PostgreSQL ENFORCED"]                = new("PostgreSQL", "CREATE TABLE t (a int REFERENCES u DEFERRABLE)", "CREATE TABLE t (a int REFERENCES u DEFERRABLE ENFORCED)", typeof(ConstraintCharacteristics), "Enforced", true, false),
		["PostgreSQL ENFORCED bare"]           = new("PostgreSQL", "CREATE TABLE t (a int REFERENCES u)", "CREATE TABLE t (a int REFERENCES u ENFORCED)", typeof(ConstraintCharacteristics), "Enforced", true, false),
		["PostgreSQL ENFORCED CHECK"]          = new("PostgreSQL", "CREATE TABLE t (a int CHECK (a > 0))", "CREATE TABLE t (a int CHECK (a > 0) ENFORCED)", typeof(ConstraintCharacteristics), "Enforced", true, false),
		["PostgreSQL ENFORCED table key"]      = new("PostgreSQL", "CREATE TABLE t (a int, FOREIGN KEY (a) REFERENCES u)", "CREATE TABLE t (a int, FOREIGN KEY (a) REFERENCES u ENFORCED)", typeof(ConstraintCharacteristics), "Enforced", true, false),
		["PostgreSQL ENFORCED table CHECK"]    = new("PostgreSQL", "CREATE TABLE t (a int, CONSTRAINT c CHECK (a > 0))", "CREATE TABLE t (a int, CONSTRAINT c CHECK (a > 0) ENFORCED)", typeof(ConstraintCharacteristics), "Enforced", true, false),
		["PostgreSQL COMMIT"]                  = new("PostgreSQL", "COMMIT", "COMMIT AND NO CHAIN", typeof(Statement.Commit), "Chain", ChainMode.NoChain, ChainMode.Chain),
		["PostgreSQL END"]                     = new("PostgreSQL", "END", "END AND NO CHAIN", typeof(Statement.Commit), "Chain", ChainMode.NoChain, ChainMode.Chain),
		["PostgreSQL ROLLBACK"]                = new("PostgreSQL", "ROLLBACK", "ROLLBACK AND NO CHAIN", typeof(Statement.Rollback), "Chain", ChainMode.NoChain, ChainMode.Chain),
		["PostgreSQL ABORT"]                   = new("PostgreSQL", "ABORT", "ABORT AND NO CHAIN", typeof(Statement.Rollback), "Chain", ChainMode.NoChain, ChainMode.Chain),
		["PostgreSQL DECLARE"]                 = new("PostgreSQL", "DECLARE c CURSOR FOR SELECT 1", "DECLARE c CURSOR WITHOUT HOLD FOR SELECT 1", typeof(CursorProperties), "Holdability", CursorHoldability.WithoutHold, CursorHoldability.WithHold),
		["PostgreSQL trim"]                    = new("PostgreSQL", "SELECT trim('x' FROM a)", "SELECT trim(BOTH 'x' FROM a)", typeof(Expression.Trim), "Specification", TrimSpecification.Both, TrimSpecification.Leading),
		["PostgreSQL argument mode"]           = new("PostgreSQL", "DROP FUNCTION f(int)", "DROP FUNCTION f(IN int)", typeof(ParameterDefinition), "Mode", ParameterMode.In, ParameterMode.Variadic),
		["PostgreSQL CREATE TABLE AS"]         = new("PostgreSQL", "CREATE TABLE t AS SELECT 1", "CREATE TABLE t AS SELECT 1 WITH DATA", typeof(TableContents.AsQuery), "Data", WithDataMode.WithData, WithDataMode.WithNoData),
		["PostgreSQL FETCH FIRST"]             = new("PostgreSQL", "SELECT a FROM t FETCH FIRST ROW ONLY", "SELECT a FROM t FETCH FIRST 1 ROW ONLY", typeof(Limit), "Count", new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger), new LiteralValue.Numeric("2", NumericLiteralKind.DecimalInteger)),
		["PostgreSQL timestamp"]               = new("PostgreSQL", "SELECT CAST(a AS timestamp)", "SELECT CAST(a AS timestamp WITHOUT TIME ZONE)", typeof(DataType.DateTime), "TimeZone", TimeZoneMode.Without, TimeZoneMode.With),
		["PostgreSQL time"]                    = new("PostgreSQL", "SELECT CAST(a AS time)", "SELECT CAST(a AS time WITHOUT TIME ZONE)", typeof(DataType.DateTime), "TimeZone", TimeZoneMode.Without, TimeZoneMode.With),
		["PostgreSQL FETCH count"]             = new("PostgreSQL", "FETCH 5 FROM c", "FETCH FORWARD 5 FROM c", typeof(FetchOrientation), "Kind", FetchOrientationKind.Forward, FetchOrientationKind.Backward),

		// Transact-SQL, the reference at sql-docs.
		["T-SQL ORDER BY"]                     = new("T-SQL", "SELECT a FROM t ORDER BY a", "SELECT a FROM t ORDER BY a ASC", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["T-SQL OVER"]                         = new("T-SQL", "SELECT ROW_NUMBER() OVER (ORDER BY a) FROM t", "SELECT ROW_NUMBER() OVER (ORDER BY a ASC) FROM t", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["T-SQL WITHIN GROUP"]                 = new("T-SQL", "SELECT STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a) FROM t", "SELECT STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a ASC) FROM t", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["T-SQL table key"]                    = new("T-SQL", "CREATE TABLE t (a int, CONSTRAINT k PRIMARY KEY (a))", "CREATE TABLE t (a int, CONSTRAINT k PRIMARY KEY (a ASC))", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["T-SQL CREATE INDEX"]                 = new("T-SQL", "CREATE INDEX i ON t (a)", "CREATE INDEX i ON t (a ASC)", typeof(IndexElement), "Direction", SortDirection.Asc, SortDirection.Desc),
		["T-SQL SELECT"]                       = new("T-SQL", "SELECT a FROM t", "SELECT ALL a FROM t", typeof(Query.Select), "Quantifier", SetQuantifier.All, SetQuantifier.Distinct),
		["T-SQL JSON_OBJECT"]                  = new("T-SQL", "SELECT JSON_OBJECT('a': 1)", "SELECT JSON_OBJECT('a': 1 NULL ON NULL)", typeof(Expression.JsonObject), "Nulls", JsonNullHandling.NullOnNull, JsonNullHandling.AbsentOnNull),
		["T-SQL JSON_ARRAY"]                   = new("T-SQL", "SELECT JSON_ARRAY(1)", "SELECT JSON_ARRAY(1 ABSENT ON NULL)", typeof(Expression.JsonArray), "Nulls", JsonNullHandling.AbsentOnNull, JsonNullHandling.NullOnNull),
		["T-SQL JSON_OBJECTAGG"]               = new("T-SQL", "SELECT JSON_OBJECTAGG('a': b) FROM t", "SELECT JSON_OBJECTAGG('a': b NULL ON NULL) FROM t", typeof(Expression.JsonObjectAggregate), "Nulls", JsonNullHandling.NullOnNull, JsonNullHandling.AbsentOnNull),
		["T-SQL JSON_ARRAYAGG"]                = new("T-SQL", "SELECT JSON_ARRAYAGG(b) FROM t", "SELECT JSON_ARRAYAGG(b ABSENT ON NULL) FROM t", typeof(Expression.JsonArrayAggregate), "Nulls", JsonNullHandling.AbsentOnNull, JsonNullHandling.NullOnNull),
		["T-SQL ON DELETE"]                    = new("T-SQL", "CREATE TABLE t (a int REFERENCES u)", "CREATE TABLE t (a int REFERENCES u ON DELETE NO ACTION)", typeof(ReferencesSpecification), "OnDelete", ReferentialAction.NoAction, ReferentialAction.Cascade),
		["T-SQL ON UPDATE"]                    = new("T-SQL", "CREATE TABLE t (a int REFERENCES u)", "CREATE TABLE t (a int REFERENCES u ON UPDATE NO ACTION)", typeof(ReferencesSpecification), "OnUpdate", ReferentialAction.NoAction, ReferentialAction.Cascade),
		["T-SQL TRIM"]                         = new("T-SQL", "SELECT TRIM('x' FROM a)", "SELECT TRIM(BOTH 'x' FROM a)", typeof(Expression.Trim), "Specification", TrimSpecification.Both, TrimSpecification.Leading),
		["T-SQL CREATE CERTIFICATE"]           = new("T-SQL", "CREATE CERTIFICATE c FROM FILE = 'x'", "CREATE CERTIFICATE c FROM FILE = 'x' ACTIVE FOR BEGIN_DIALOG = ON", typeof(Statement.CreateCertificate), "ActiveForBeginDialog", true, false),

		// The standard, by the 1992 text: SQL:2023 and SQL-92 alike where both read the construct.
		["SQL:2023 ORDER BY"]                  = new("SQL:2023", "SELECT a FROM t ORDER BY a", "SELECT a FROM t ORDER BY a ASC", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["SQL:2023 SELECT"]                    = new("SQL:2023", "SELECT a FROM t", "SELECT ALL a FROM t", typeof(Query.Select), "Quantifier", SetQuantifier.All, SetQuantifier.Distinct),
		["SQL:2023 ON DELETE"]                 = new("SQL:2023", "CREATE TABLE t (a INT REFERENCES u)", "CREATE TABLE t (a INT REFERENCES u ON DELETE NO ACTION)", typeof(ReferencesSpecification), "OnDelete", ReferentialAction.NoAction, ReferentialAction.Cascade),
		["SQL:2023 ON UPDATE"]                 = new("SQL:2023", "CREATE TABLE t (a INT REFERENCES u)", "CREATE TABLE t (a INT REFERENCES u ON UPDATE NO ACTION)", typeof(ReferencesSpecification), "OnUpdate", ReferentialAction.NoAction, ReferentialAction.Cascade),
		["SQL:2023 TRIM"]                      = new("SQL:2023", "SELECT TRIM(FROM a) FROM t", "SELECT TRIM(BOTH FROM a) FROM t", typeof(Expression.Trim), "Specification", TrimSpecification.Both, TrimSpecification.Leading),
		["SQL:2023 temporary table"]           = new("SQL:2023", "DECLARE LOCAL TEMPORARY TABLE t (a INT)", "DECLARE LOCAL TEMPORARY TABLE t (a INT) ON COMMIT DELETE ROWS", typeof(Statement.DeclareLocalTemporaryTable), "OnCommit", TableCommitAction.Delete, TableCommitAction.Preserve),
		["SQL:2023 CHECK OPTION"]              = new("SQL:2023", "CREATE VIEW v AS SELECT a FROM t WITH CHECK OPTION", "CREATE VIEW v AS SELECT a FROM t WITH CASCADED CHECK OPTION", typeof(Statement.CreateView), "CheckOption", CheckOption.Cascaded, CheckOption.Local),
		["SQL-92 ORDER BY"]                    = new("SQL-92", "SELECT a FROM t ORDER BY a", "SELECT a FROM t ORDER BY a ASC", typeof(SortItem), "Direction", SortDirection.Asc, SortDirection.Desc),
		["SQL-92 SELECT"]                      = new("SQL-92", "SELECT a FROM t", "SELECT ALL a FROM t", typeof(Query.Select), "Quantifier", SetQuantifier.All, SetQuantifier.Distinct),
		["SQL-92 TRIM"]                        = new("SQL-92", "SELECT TRIM(FROM a) FROM t", "SELECT TRIM(BOTH FROM a) FROM t", typeof(Expression.Trim), "Specification", TrimSpecification.Both, TrimSpecification.Leading),
	};

	static readonly Dictionary<string, Silent> SilentRows = new(StringComparer.Ordinal)
	{
		// PostgreSQL 18: pages that say only that CASCADE and RESTRICT have no effect.
		["PostgreSQL DROP CONVERSION"]         = new("PostgreSQL", "DROP CONVERSION c", typeof(Statement.DropObject), "Behavior"),
		["PostgreSQL DROP STATISTICS"]         = new("PostgreSQL", "DROP STATISTICS s", typeof(Statement.DropObject), "Behavior"),
		["PostgreSQL DROP PUBLICATION"]        = new("PostgreSQL", "DROP PUBLICATION p", typeof(Statement.DropObject), "Behavior"),
		["PostgreSQL DROP POLICY"]             = new("PostgreSQL", "DROP POLICY p ON t", typeof(Statement.DropObject), "Behavior"),
		["PostgreSQL DROP SUBSCRIPTION"]       = new("PostgreSQL", "DROP SUBSCRIPTION s", typeof(Statement.DropObject), "Behavior"),
		["PostgreSQL DROP CAST"]               = new("PostgreSQL", "DROP CAST (int AS text)", typeof(Statement.DropCast), "Behavior"),

		// PostgreSQL 18: forms its pages describe only as aliases, or not at all, or without a direction.
		["PostgreSQL SET SCHEMA"]              = new("PostgreSQL", "SET SCHEMA 's'", typeof(Statement.SetSchema), "Scope"),
		["PostgreSQL SET NAMES"]               = new("PostgreSQL", "SET NAMES 'UTF8'", typeof(Statement.SetNames), "Scope"),
		["PostgreSQL SET XML OPTION"]          = new("PostgreSQL", "SET XML OPTION DOCUMENT", typeof(Statement.SetParameter), "Scope"),
		["PostgreSQL trim without FROM"]       = new("PostgreSQL", "SELECT trim(a)", typeof(Expression.Trim), "Specification"),
		["PostgreSQL ON CONFLICT"]             = new("PostgreSQL", "INSERT INTO t VALUES (1) ON CONFLICT (a) DO NOTHING", typeof(IndexElement), "Direction"),
		["PostgreSQL null ordering"]           = new("PostgreSQL", "SELECT a FROM t ORDER BY a", typeof(SortItem), "NullOrdering"),
		["PostgreSQL UNIQUE ENFORCED"]         = new("PostgreSQL", "CREATE TABLE t (a int UNIQUE DEFERRABLE)", typeof(ConstraintCharacteristics), "Enforced"),
		["PostgreSQL temporary table"]         = new("PostgreSQL", "CREATE TEMPORARY TABLE t (a int)", typeof(Statement.CreateTable), "OnCommit"),

		// Transact-SQL: an inline index's key has no default sentence on its page.
		["T-SQL inline index"]                 = new("T-SQL", "CREATE TABLE t (a int, INDEX i (a))", typeof(IndexElement), "Direction"),

		// The standard: the orders of a window and an aggregate are outside the rule for a query's, null ordering and a
		// unique constraint's null treatment are implementation-defined, and SQL-92 has no MATCH SIMPLE.
		["SQL:2023 window ORDER BY"]           = new("SQL:2023", "SELECT SUM(a) OVER (ORDER BY a) FROM t", typeof(SortItem), "Direction"),
		["SQL:2023 null ordering"]             = new("SQL:2023", "SELECT a FROM t ORDER BY a", typeof(SortItem), "NullOrdering"),
		["SQL:2023 unique nulls"]              = new("SQL:2023", "CREATE TABLE t (a INT UNIQUE)", typeof(Constraint.Unique), "Nulls"),
		["SQL:2023 MATCH"]                     = new("SQL:2023", "CREATE TABLE t (a INT REFERENCES u)", typeof(ReferencesSpecification), "Match"),
		["SQL:2023 temporary table"]           = new("SQL:2023", "CREATE GLOBAL TEMPORARY TABLE t (a INT)", typeof(Statement.CreateTable), "OnCommit"),
	};

	public static TheoryData<string> ImpliedNames()
	{
		return new TheoryData<string>(ImpliedRows.Keys);
	}

	public static TheoryData<string> SilentNames()
	{
		return new TheoryData<string>(SilentRows.Keys);
	}

	[Theory]
	[MemberData(nameof(ImpliedNames))]
	public void The_parser_sets_the_default_and_says_it_was_left_out(string name)
	{
		var row     = ImpliedRows[name];
		var omitted = Parse(row.Dialect, row.Omitted);
		var written = Parse(row.Dialect, row.Written);
		var value   = Property(row.Node, row.Property);
		var flag    = Property(row.Node, row.Property + "Omitted");

		var left  = Find(omitted, row.Node);
		var right = Find(written, row.Node);

		Assert.Equal(row.Default, value.GetValue(left));
		Assert.True((bool)flag.GetValue(left)!, name + ": the flag is not set where the word was left out");
		Assert.Equal(row.Default, value.GetValue(right));
		Assert.False((bool)flag.GetValue(right)!, name + ": the flag is set where the word was written");

		Assert.NotEqual<ISqlNode>(omitted, written);
		Assert.True(SqlComparer.Semantic.Equals(omitted, written), name + ": the two texts are unequal under SqlComparer.Semantic");
		Assert.Equal(SqlComparer.Semantic.GetHashCode(omitted), SqlComparer.Semantic.GetHashCode(written));
	}

	[Theory]
	[MemberData(nameof(ImpliedNames))]
	public void The_writer_leaves_the_word_out_again(string name)
	{
		var row     = ImpliedRows[name];
		var omitted = Parse(row.Dialect, row.Omitted);
		var written = Parse(row.Dialect, row.Written);

		Assert.Equal<ISqlNode>(omitted, Parse(row.Dialect, Write(row.Dialect, omitted)));
		Assert.Equal<ISqlNode>(written, Parse(row.Dialect, Write(row.Dialect, written)));
		Assert.NotEqual(Write(row.Dialect, omitted), Write(row.Dialect, written));
	}

	[Theory]
	[MemberData(nameof(ImpliedNames))]
	public void The_flag_beside_another_value_writes_that_value(string name)
	{
		var row      = ImpliedRows[name];
		var property = Property(row.Node, row.Property);
		var omitted  = Spellings.With(Parse(row.Dialect, row.Omitted), property, row.Other, out var found);
		var written  = Spellings.With(Parse(row.Dialect, row.Written), property, row.Other, out _);

		Assert.True(found, name + ": the property is held nowhere in the tree");

		var text = Write(row.Dialect, omitted);
		var back = Find(Parse(row.Dialect, text), row.Node);

		Assert.Equal(Write(row.Dialect, written), text);
		Assert.Equal(row.Other, property.GetValue(back));
		Assert.False((bool)Property(row.Node, row.Property + "Omitted").GetValue(back)!, name + ": the value written reads back as left out");
	}

	/// <summary>
	/// Two flags no row of the table edits the way a rewrite would: T-SQL's TABLESAMPLE with its SYSTEM left out, given
	/// another method and written by a writer that reads it, and the count of a LIMIT flagged as left out. Each writes
	/// what the tree writes with the flag cleared.
	/// </summary>
	[Theory]
	[InlineData("T-SQL", "SELECT a FROM t TABLESAMPLE (10 PERCENT)", "SampleClause", "Method", "Bernoulli", "SQL:2023")]
	[InlineData("T-SQL", "SELECT a FROM t TABLESAMPLE (10 PERCENT)", "SampleClause", "Method", "Bernoulli", "PostgreSQL")]
	[InlineData("PostgreSQL", "SELECT a FROM t LIMIT 5", "Limit", "Count", null, "PostgreSQL")]
	public void A_flag_beside_another_value_is_passed_over(string dialect, string text, string node, string property, string? other, string writer)
	{
		var type   = typeof(SqlComparer).Assembly.GetTypes().Single(one => one.Name == node && one.Namespace == "DotGram.Sql.Ast");
		var tree   = Parse(dialect, text);
		var value  = Property(type, property);
		var edited = other is null ? tree : Spellings.With(tree, value, Enum.Parse(Nullable.GetUnderlyingType(value.PropertyType) ?? value.PropertyType, other), out _);
		var flag   = Property(type, property + "Omitted");
		var kept   = Spellings.With(edited, flag, true, out var found);
		var plain  = Spellings.With(edited, flag, false, out _);

		Assert.True(found, text + ": no " + node + " in the tree");
		Assert.Equal(Write(writer, plain), Write(writer, kept));
	}

	/// <summary>The test helper that clears the implied defaults keeps every clause: the tree it gives is written as the text was.</summary>
	[Theory]
	[InlineData("SQL:2023", "CREATE VIEW v AS SELECT a FROM t WITH CHECK OPTION")]
	[InlineData("PostgreSQL", "CREATE TABLE t (a int REFERENCES u)")]
	[InlineData("PostgreSQL", "CREATE TABLE t (a int CHECK (a > 0))")]
	public void A_tree_without_its_implied_defaults_still_writes_its_text(string dialect, string text)
	{
		var parsed  = Parse(dialect, text);
		var cleared = Spellings.WithoutImpliedDefaults(parsed);

		Assert.Equal(Write(dialect, parsed), Write(dialect, cleared));
	}

	[Theory]
	[MemberData(nameof(SilentNames))]
	public void Where_the_reference_names_no_default_the_property_stays_null(string name)
	{
		var row  = SilentRows[name];
		var node = Find(Parse(row.Dialect, row.Text), row.Node);

		Assert.Null(Property(row.Node, row.Property).GetValue(node));

		if (row.Node.GetProperty(row.Property + "Omitted") is { } flag)
			Assert.False((bool)flag.GetValue(node)!, name + ": the flag is set where the reference names no default");
	}

	static ISqlNode Parse(string dialect, string text)
	{
		return dialect switch
		{
			"PostgreSQL" => SqlParser.PostgreSql().ParseStatement(text),
			"T-SQL"      => SqlParser.TransactSql().ParseStatement(text),
			"SQL:2023"   => SqlParser.StandardSql(StandardSqlVersion.Latest).ParseStatement(text),
			"SQL-92"     => SqlParser.StandardSql(StandardSqlVersion.Sql92).ParseStatement(text),
			_            => throw new ArgumentOutOfRangeException(nameof(dialect), dialect, "no such dialect in the table"),
		};
	}

	static string Write(string dialect, ISqlNode node)
	{
		return dialect switch
		{
			"PostgreSQL" => PostgreSqlWriter.Write(node),
			"T-SQL"      => TransactSqlWriter.Write(node),
			_            => SqlWriter.Write(node),
		};
	}

	static PropertyInfo Property(Type node, string name)
	{
		return node.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) ?? throw new InvalidOperationException($"{node.Name} has no property {name}");
	}

	/// <summary>The first node of the type in the tree, in the order the walker visits them.</summary>
	static object Find(ISqlNode tree, Type type)
	{
		object? found = null;

		SqlWalker.Walk(tree, node =>
		{
			if (found is null && type.IsInstanceOfType(node))
				found = node;

			return found is null;
		});

		return found ?? throw new InvalidOperationException($"no {type.Name} in {tree}");
	}
}
