using System;
using System.Collections.Generic;

using DotGram.Sql.Ast;
using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// A kind is one member whatever words name it, and the words are a spelling beside it: <c>VARCHAR</c> and
/// <c>CHARACTER VARYING</c> are one <see cref="CharacterTypeKind"/>, <c>SOME</c> and <c>ANY</c> one
/// <see cref="Quantifier"/>. Every spelling a dialect reads writes back as it was written and reads back into an equal
/// tree; two spellings of one kind are unequal trees, and equal ones to <see cref="SqlComparer.Semantic"/>.
/// </summary>
public sealed class KindSpellingTests
{
	static readonly Expression A = new Expression.Reference(new QualifiedName(new Identifier("a")));
	static readonly Expression B = new Expression.Reference(new QualifiedName(new Identifier("b")));

	/// <summary>Every reading the round trips run through: its parser, and the writer of its dialect.</summary>
	static readonly Dictionary<string, (Func<string, ISqlNode> Read, Func<ISqlNode, string> Write)> Dialects = new()
	{
		["standard"]   = (static text => SqlStandardParser.ParseStatement(text), static node => SqlWriter.Write(node)),
		["sql92"]      = (static text => Sql92Parser.ParseSelect(text),          static node => SqlWriter.Write(node)),
		["postgresql"] = (static text => PostgreSqlParser.ParseStatement(text),  static node => PostgreSqlWriter.Write(node)),
		["tsql"]       = (static text => TransactSqlParser.ParseStatement(text), static node => TransactSqlWriter.Write(node)),
	};

	public static TheoryData<string, string> Spellings()
	{
		var data = new TheoryData<string, string>();

		void Each(string[] dialects, string format, params string[] spellings)
		{
			foreach (var dialect in dialects)
			{
				foreach (var spelling in spellings)
					data.Add(dialect, string.Format(format, spelling));
			}
		}

		string[] standard   = ["standard"];
		string[] postgreSql = ["postgresql"];
		string[] transact   = ["tsql"];

		// The character string types: the standard reads them all, PostgreSQL and T-SQL no large object, T-SQL NVARCHAR.
		Each(standard, "SELECT CAST(a AS {0}) FROM t",
			"CHARACTER", "CHAR", "CHARACTER VARYING(5)", "CHAR VARYING(5)", "VARCHAR(5)", "CHARACTER LARGE OBJECT", "CHAR LARGE OBJECT", "CLOB",
			"NATIONAL CHARACTER", "NATIONAL CHAR", "NCHAR", "NATIONAL CHARACTER VARYING(5)", "NATIONAL CHAR VARYING(5)", "NCHAR VARYING(5)",
			"NATIONAL CHARACTER LARGE OBJECT", "NCHAR LARGE OBJECT", "NCLOB");
		Each([.. postgreSql, .. transact], "SELECT CAST(a AS {0})",
			"CHARACTER", "CHAR", "CHARACTER VARYING(5)", "CHAR VARYING(5)", "VARCHAR(5)",
			"NATIONAL CHARACTER", "NATIONAL CHAR", "NCHAR", "NATIONAL CHARACTER VARYING(5)", "NATIONAL CHAR VARYING(5)", "NCHAR VARYING(5)");
		Each(transact, "SELECT CAST(a AS {0})", "NVARCHAR(5)", "NVARCHAR(MAX)", "VARCHAR(MAX)");

		// The binary string types.
		Each(standard, "SELECT CAST(a AS {0}) FROM t", "BINARY", "BINARY VARYING(5)", "VARBINARY(5)", "BINARY LARGE OBJECT", "BLOB");
		Each(transact, "SELECT CAST(a AS {0})", "BINARY", "BINARY VARYING(5)", "VARBINARY(5)", "VARBINARY(MAX)");

		// The numeric types, PostgreSQL's names of the integers and the floats among them.
		Each(standard, "SELECT CAST(a AS {0}) FROM t",
			"NUMERIC(5, 2)", "DECIMAL(5, 2)", "DEC(5, 2)", "SMALLINT", "INTEGER", "INT", "BIGINT", "FLOAT", "REAL", "DOUBLE PRECISION", "DECFLOAT");
		Each(postgreSql, "SELECT CAST(a AS {0})",
			"NUMERIC(5, 2)", "DECIMAL(5, 2)", "DEC(5, 2)", "SMALLINT", "INT2", "INTEGER", "INT", "INT4", "BIGINT", "INT8", "FLOAT",
			"REAL", "FLOAT4", "DOUBLE PRECISION", "FLOAT8");
		Each(transact, "SELECT CAST(a AS {0})",
			"NUMERIC(5, 2)", "DECIMAL(5, 2)", "DEC(5, 2)", "SMALLINT", "INTEGER", "INT", "BIGINT", "FLOAT", "REAL", "DOUBLE PRECISION");

		// SQL-92's own grammar reads the types it has.
		Each(["sql92"], "SELECT CAST(a AS {0}) FROM t", "CHARACTER", "CHAR", "CHARACTER VARYING(5)", "CHAR VARYING(5)", "VARCHAR(5)", "DECIMAL", "DEC", "INTEGER", "INT");

		// The quantifiers, over a subquery and, PostgreSQL's, over an array; T-SQL's before IS DISTINCT FROM's subquery.
		Each(standard, "SELECT a FROM t WHERE a = {0} (SELECT b FROM u)", "ANY", "SOME", "ALL");
		Each([.. postgreSql, .. transact], "SELECT a FROM t WHERE a = {0} (SELECT b FROM u)", "ANY", "SOME", "ALL");
		Each(postgreSql, "SELECT a = {0}(b)", "ANY", "SOME", "ALL");
		Each(transact, "SELECT a FROM t WHERE a IS DISTINCT FROM {0} (SELECT b FROM u)", "ANY", "SOME", "ALL");

		// The length functions.
		Each(standard, "SELECT {0}(a) FROM t", "CHARACTER_LENGTH", "CHAR_LENGTH", "OCTET_LENGTH");
		Each(["sql92"], "SELECT {0}(a) FROM t", "CHARACTER_LENGTH", "CHAR_LENGTH", "OCTET_LENGTH");

		// A key uniqueness constraint with and without its KEYS, in each construct that takes one.
		Each(standard, "SELECT a IS JSON {0} FROM t", "WITH UNIQUE KEYS", "WITH UNIQUE", "WITHOUT UNIQUE KEYS", "WITHOUT UNIQUE");
		Each(standard, "SELECT JSON_OBJECT('a' : 1 {0}) FROM t", "WITH UNIQUE KEYS", "WITH UNIQUE");
		Each(standard, "SELECT JSON_OBJECTAGG('a' : b {0}) FROM t", "WITHOUT UNIQUE KEYS", "WITHOUT UNIQUE");
		Each(standard, "SELECT JSON(a {0}) FROM t", "WITH UNIQUE KEYS", "WITH UNIQUE");

		// A JSON path's comparisons, both spellings of not equal among them.
		Each(standard, "SELECT a[$ ? ($ {0} LAST)] FROM t", "==", "<>", "!=", "<", ">", "<=", ">=");

		// A wrapper behavior with and without its ARRAY, in JSON_QUERY and in a JSON table's column; T-SQL's one form.
		Each(standard, "SELECT JSON_QUERY(a, '$.x' {0} WRAPPER) FROM t",
			"WITHOUT ARRAY", "WITHOUT", "WITH ARRAY", "WITH", "WITH CONDITIONAL ARRAY", "WITH CONDITIONAL", "WITH UNCONDITIONAL ARRAY", "WITH UNCONDITIONAL");
		Each(standard, "SELECT * FROM JSON_TABLE(a, '$' COLUMNS (c VARCHAR(5) FORMAT JSON PATH '$.c' {0} WRAPPER)) AS j", "WITH ARRAY", "WITH");
		Each(transact, "SELECT JSON_QUERY(a, '$.x' {0} WRAPPER)", "WITH ARRAY");

		// PostgreSQL's bare FORWARD and BACKWARD are NEXT and PRIOR spelled so; with a count or ALL they are directions.
		Each(postgreSql, "FETCH {0} FROM c", "NEXT", "FORWARD", "PRIOR", "BACKWARD", "FORWARD 2", "FORWARD ALL", "BACKWARD 2", "BACKWARD ALL");
		Each(postgreSql, "MOVE {0} IN c", "FORWARD", "BACKWARD");

		return data;
	}

	/// <summary>
	/// A spelling a dialect reads is written back as it was written, and the written text reads back into a tree equal
	/// to the first by <see cref="object.Equals(object)"/>, the spelling kept.
	/// </summary>
	[Theory]
	[MemberData(nameof(Spellings))]
	public void A_spelling_writes_back_as_written_and_reads_back_equal(string dialect, string text)
	{
		var (read, write) = Dialects[dialect];
		var made          = read(text);
		var written       = write(made);
		var back          = read(written);

		Assert.Equal(text, written);
		Assert.True(made.Equals(back), $"{text}: written as {written}, which reads back as {back}");
		Assert.Equal(written, write(back));
	}

	public static TheoryData<string, string, string> Pairs()
	{
		return new TheoryData<string, string, string>
		{
			{ "standard",   "SELECT CAST(a AS CHARACTER) FROM t",                               "SELECT CAST(a AS CHAR) FROM t" },
			{ "standard",   "SELECT CAST(a AS CHARACTER VARYING(5)) FROM t",                    "SELECT CAST(a AS VARCHAR(5)) FROM t" },
			{ "standard",   "SELECT CAST(a AS CHAR VARYING(5)) FROM t",                         "SELECT CAST(a AS VARCHAR(5)) FROM t" },
			{ "standard",   "SELECT CAST(a AS CHARACTER LARGE OBJECT) FROM t",                  "SELECT CAST(a AS CLOB) FROM t" },
			{ "standard",   "SELECT CAST(a AS NATIONAL CHARACTER) FROM t",                      "SELECT CAST(a AS NCHAR) FROM t" },
			{ "standard",   "SELECT CAST(a AS NATIONAL CHAR VARYING(5)) FROM t",                "SELECT CAST(a AS NCHAR VARYING(5)) FROM t" },
			{ "standard",   "SELECT CAST(a AS NATIONAL CHARACTER LARGE OBJECT) FROM t",         "SELECT CAST(a AS NCLOB) FROM t" },
			{ "standard",   "SELECT CAST(a AS NCHAR LARGE OBJECT) FROM t",                      "SELECT CAST(a AS NCLOB) FROM t" },
			{ "tsql",       "SELECT CAST(a AS NATIONAL CHARACTER VARYING(5))",                  "SELECT CAST(a AS NVARCHAR(5))" },
			{ "standard",   "SELECT CAST(a AS BINARY VARYING(5)) FROM t",                       "SELECT CAST(a AS VARBINARY(5)) FROM t" },
			{ "standard",   "SELECT CAST(a AS BINARY LARGE OBJECT) FROM t",                     "SELECT CAST(a AS BLOB) FROM t" },
			{ "standard",   "SELECT CAST(a AS INTEGER) FROM t",                                 "SELECT CAST(a AS INT) FROM t" },
			{ "standard",   "SELECT CAST(a AS DECIMAL(5, 2)) FROM t",                           "SELECT CAST(a AS DEC(5, 2)) FROM t" },
			{ "postgresql", "SELECT CAST(a AS INTEGER)",                                        "SELECT CAST(a AS INT4)" },
			{ "postgresql", "SELECT CAST(a AS SMALLINT)",                                       "SELECT CAST(a AS INT2)" },
			{ "postgresql", "SELECT CAST(a AS BIGINT)",                                         "SELECT CAST(a AS INT8)" },
			{ "postgresql", "SELECT CAST(a AS REAL)",                                           "SELECT CAST(a AS FLOAT4)" },
			{ "postgresql", "SELECT CAST(a AS DOUBLE PRECISION)",                               "SELECT CAST(a AS FLOAT8)" },
			{ "standard",   "SELECT a FROM t WHERE a = ANY (SELECT b FROM u)",                  "SELECT a FROM t WHERE a = SOME (SELECT b FROM u)" },
			{ "postgresql", "SELECT a = ANY(b)",                                                "SELECT a = SOME(b)" },
			{ "tsql",       "SELECT a FROM t WHERE a IS DISTINCT FROM ANY (SELECT b FROM u)",   "SELECT a FROM t WHERE a IS DISTINCT FROM SOME (SELECT b FROM u)" },
			{ "standard",   "SELECT CHARACTER_LENGTH(a) FROM t",                                "SELECT CHAR_LENGTH(a) FROM t" },
			{ "standard",   "SELECT a IS JSON WITH UNIQUE KEYS FROM t",                         "SELECT a IS JSON WITH UNIQUE FROM t" },
			{ "standard",   "SELECT JSON_OBJECT('a' : 1 WITHOUT UNIQUE KEYS) FROM t",           "SELECT JSON_OBJECT('a' : 1 WITHOUT UNIQUE) FROM t" },
			{ "standard",   "SELECT JSON_OBJECTAGG('a' : b WITH UNIQUE KEYS) FROM t",           "SELECT JSON_OBJECTAGG('a' : b WITH UNIQUE) FROM t" },
			{ "standard",   "SELECT JSON(a WITH UNIQUE KEYS) FROM t",                           "SELECT JSON(a WITH UNIQUE) FROM t" },
			{ "standard",   "SELECT a[$ ? ($ <> LAST)] FROM t",                                    "SELECT a[$ ? ($ != LAST)] FROM t" },
			{ "standard",   "SELECT JSON_QUERY(a, '$.x' WITH ARRAY WRAPPER) FROM t",            "SELECT JSON_QUERY(a, '$.x' WITH WRAPPER) FROM t" },
			{ "standard",   "SELECT JSON_QUERY(a, '$.x' WITHOUT ARRAY WRAPPER) FROM t",         "SELECT JSON_QUERY(a, '$.x' WITHOUT WRAPPER) FROM t" },
			{ "standard",   "SELECT JSON_QUERY(a, '$.x' WITH CONDITIONAL ARRAY WRAPPER) FROM t", "SELECT JSON_QUERY(a, '$.x' WITH CONDITIONAL WRAPPER) FROM t" },
			{ "standard",   "SELECT * FROM JSON_TABLE(a, '$' COLUMNS (c VARCHAR(5) FORMAT JSON PATH '$.c' WITH ARRAY WRAPPER)) AS j",
			                "SELECT * FROM JSON_TABLE(a, '$' COLUMNS (c VARCHAR(5) FORMAT JSON PATH '$.c' WITH WRAPPER)) AS j" },
			{ "postgresql", "FETCH NEXT FROM c",                                                "FETCH FORWARD FROM c" },
			{ "postgresql", "FETCH PRIOR FROM c",                                               "FETCH BACKWARD FROM c" },
		};
	}

	/// <summary>
	/// Two spellings of one kind read as trees that <see cref="object.Equals(object)"/> tells apart, and that
	/// <see cref="SqlComparer.Semantic"/> takes for equal and hashes alike.
	/// </summary>
	[Theory]
	[MemberData(nameof(Pairs))]
	public void Two_spellings_of_one_kind_are_unequal_and_semantically_equal(string dialect, string one, string other)
	{
		var read   = Dialects[dialect].Read;
		var first  = read(one);
		var second = read(other);

		Assert.False(first.Equals(second), $"{one} and {other} are equal trees");
		Assert.True(SqlComparer.Semantic.Equals(first, second), $"{one} and {other} differ beyond their spelling");
		Assert.Equal(SqlComparer.Semantic.GetHashCode(first), SqlComparer.Semantic.GetHashCode(second));
	}

	/// <summary>The kind and the spelling each reading builds, for one word of each enum.</summary>
	[Fact]
	public void A_synonym_is_the_kind_and_its_spelling()
	{
		static T Cast<T>(ISqlNode statement)
			where T : DataType
		{
			var query = (Query.Select)((Statement.Select)statement).Query;

			return (T)((Expression.Cast)((SelectColumn.ExpressionItem)query.Columns[0]).Expression).Target;
		}

		Assert.Equal((CharacterTypeKind.CharacterVarying, CharacterTypeSpelling.Varchar), Pair(Cast<DataType.Character>(PostgreSqlParser.ParseStatement("SELECT CAST(a AS VARCHAR(5))"))));
		Assert.Equal((CharacterTypeKind.NationalCharacterVarying, CharacterTypeSpelling.Nvarchar), Pair(Cast<DataType.Character>(TransactSqlParser.ParseStatement("SELECT CAST(a AS NVARCHAR(5))"))));
		Assert.Equal((CharacterTypeKind.NationalCharacter, CharacterTypeSpelling.Nchar), Pair(Cast<DataType.Character>(SqlStandardParser.ParseStatement("SELECT CAST(a AS NCHAR) FROM t"))));
		Assert.Equal((BinaryTypeKind.BinaryLargeObject, BinaryTypeSpelling.Blob), Pair(Cast<DataType.Binary>(SqlStandardParser.ParseStatement("SELECT CAST(a AS BLOB) FROM t"))));
		Assert.Equal((NumericTypeKind.Integer, NumericTypeSpelling.Int4), Pair(Cast<DataType.Numeric>(PostgreSqlParser.ParseStatement("SELECT CAST(a AS INT4)"))));
		Assert.Equal((NumericTypeKind.DoublePrecision, NumericTypeSpelling.Float8), Pair(Cast<DataType.Numeric>(PostgreSqlParser.ParseStatement("SELECT CAST(a AS FLOAT8)"))));
		Assert.Equal((NumericTypeKind.Decimal, NumericTypeSpelling.Dec), Pair(Cast<DataType.Numeric>(TransactSqlParser.ParseStatement("SELECT CAST(a AS DEC(5, 2))"))));

		var fetch = (Statement.FetchCursor)PostgreSqlParser.ParseStatement("FETCH BACKWARD FROM c");

		Assert.Equal((FetchOrientationKind.Prior, FetchOrientationSpelling.Direction), (fetch.Orientation!.Kind, fetch.Orientation.KindSpelling));

		var counted = (Statement.FetchCursor)PostgreSqlParser.ParseStatement("FETCH BACKWARD 2 FROM c");

		Assert.Equal((FetchOrientationKind.Backward, FetchOrientationSpelling.Name), (counted.Orientation!.Kind, counted.Orientation.KindSpelling));
	}

	static (CharacterTypeKind, CharacterTypeSpelling) Pair(DataType.Character type)
	{
		return (type.Kind, type.KindSpelling);
	}

	static (BinaryTypeKind, BinaryTypeSpelling) Pair(DataType.Binary type)
	{
		return (type.Kind, type.KindSpelling);
	}

	static (NumericTypeKind, NumericTypeSpelling) Pair(DataType.Numeric type)
	{
		return (type.Kind, type.KindSpelling);
	}

	/// <summary>A tree built without a spelling writes the kind's full name, the standard's.</summary>
	[Fact]
	public void A_kind_built_without_a_spelling_writes_its_full_name()
	{
		Assert.Equal("CHARACTER VARYING(5)", SqlWriter.Write(new DataType.Character(CharacterTypeKind.CharacterVarying, 5)));
		Assert.Equal("NATIONAL CHARACTER LARGE OBJECT", SqlWriter.Write(new DataType.Character(CharacterTypeKind.NationalCharacterLargeObject)));
		Assert.Equal("BINARY LARGE OBJECT", SqlWriter.Write(new DataType.Binary(BinaryTypeKind.BinaryLargeObject)));
		Assert.Equal("INTEGER", SqlWriter.Write(new DataType.Numeric(NumericTypeKind.Integer)));
		Assert.Equal("CHARACTER_LENGTH(a)", SqlWriter.Write(new Expression.Length(LengthFunction.CharacterLength, A, null)));
		Assert.Equal("a IS JSON WITH UNIQUE KEYS", SqlWriter.Write(new Expression.JsonPredicate(A, null, false, null, JsonKeyUniqueness.WithUniqueKeys)));
	}

	/// <summary>
	/// A spelling beside a kind it is no word for has no text: the writer refuses it, as it refuses a spelling with no
	/// kind to spell, and the words a dialect reads as a type of the user's.
	/// </summary>
	[Theory]
	[InlineData("VARCHAR on CHARACTER")]
	[InlineData("CHAR on NATIONAL CHARACTER LARGE OBJECT")]
	[InlineData("NCHAR on CHARACTER")]
	[InlineData("VARBINARY on BINARY")]
	[InlineData("INT4 on BIGINT")]
	[InlineData("DEC on NUMERIC")]
	[InlineData("SOME on ALL")]
	[InlineData("CHAR_LENGTH on OCTET_LENGTH")]
	[InlineData("!= on <")]
	[InlineData("a uniqueness spelling with no uniqueness")]
	[InlineData("a wrapper spelling with no wrapper")]
	[InlineData("an IS DISTINCT FROM spelling with no quantifier")]
	[InlineData("a spelling of no member")]
	public void A_spelling_beside_another_kind_is_refused(string which)
	{
		ISqlNode node = which switch
		{
			"VARCHAR on CHARACTER"                    => new DataType.Character(CharacterTypeKind.Character) { KindSpelling = CharacterTypeSpelling.Varchar },
			"CHAR on NATIONAL CHARACTER LARGE OBJECT" => new DataType.Character(CharacterTypeKind.NationalCharacterLargeObject) { KindSpelling = CharacterTypeSpelling.Char },
			"NCHAR on CHARACTER"                      => new DataType.Character(CharacterTypeKind.Character) { KindSpelling = CharacterTypeSpelling.Nchar },
			"VARBINARY on BINARY"                     => new DataType.Binary(BinaryTypeKind.Binary) { KindSpelling = BinaryTypeSpelling.Varbinary },
			"INT4 on BIGINT"                          => new DataType.Numeric(NumericTypeKind.BigInt) { KindSpelling = NumericTypeSpelling.Int4 },
			"DEC on NUMERIC"                          => new DataType.Numeric(NumericTypeKind.Numeric) { KindSpelling = NumericTypeSpelling.Dec },
			"SOME on ALL"                             => new Expression.QuantifiedComparison(A, ComparisonOperator.Equal, Quantifier.All, Subquery()) { QuantifierSpelling = QuantifierSpelling.Some },
			"CHAR_LENGTH on OCTET_LENGTH"             => new Expression.Length(LengthFunction.OctetLength, A, null) { FunctionSpelling = LengthFunctionSpelling.CharLength },
			"!= on <"                                 => Filtered(JsonPathComparisonOperator.Less, JsonPathComparisonOperatorSpelling.Exclamation),
			"a uniqueness spelling with no uniqueness" => new Expression.JsonParse(A, null, null) { UniquenessSpelling = JsonKeyUniquenessSpelling.KeysOmitted },
			"a wrapper spelling with no wrapper"      => new Expression.JsonQuery(new JsonApiCommon(A, new LiteralValue.String("$"), null, []), null, null, null, null, null) { WrapperSpelling = JsonWrapperBehaviorSpelling.ArrayOmitted },
			"an IS DISTINCT FROM spelling with no quantifier" => new Expression.IsDistinct(A, false, B) { QuantifierSpelling = QuantifierSpelling.Some },
			"a spelling of no member"                 => new DataType.Character(CharacterTypeKind.Character) { KindSpelling = (CharacterTypeSpelling)99 },
			_                                         => throw new ArgumentOutOfRangeException(nameof(which), which, null),
		};

		var refused = Record.Exception(() => SqlWriter.Write(node));

		Assert.True(refused is ArgumentException, $"{which}: {refused?.GetType().Name ?? "written as " + SqlWriter.Write(node)}");
		Assert.Throws(refused!.GetType(), () => TransactSqlWriter.Write(node));
		Assert.Throws(refused.GetType(), () => PostgreSqlWriter.Write(node));
	}

	/// <summary>
	/// NVARCHAR is T-SQL's alone: the standard and PostgreSQL read it as a type of the user's, so their writers refuse it, as
	/// T-SQL's refuses CLOB, NCLOB and BLOB, and the writers but PostgreSQL's its INT4.
	/// </summary>
	[Fact]
	public void A_spelling_a_dialect_does_not_read_as_the_type_is_refused_there()
	{
		var nvarchar = new DataType.Character(CharacterTypeKind.NationalCharacterVarying, 5) { KindSpelling = CharacterTypeSpelling.Nvarchar };
		var clob     = new DataType.Character(CharacterTypeKind.CharacterLargeObject) { KindSpelling = CharacterTypeSpelling.Clob };
		var blob     = new DataType.Binary(BinaryTypeKind.BinaryLargeObject) { KindSpelling = BinaryTypeSpelling.Blob };
		var int4     = new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int4 };

		Assert.Equal("NVARCHAR(5)", TransactSqlWriter.Write(nvarchar));
		Assert.Throws<ArgumentException>(() => SqlWriter.Write(nvarchar));
		Assert.Throws<ArgumentException>(() => PostgreSqlWriter.Write(nvarchar));
		Assert.Throws<ArgumentException>(() => TransactSqlWriter.Write(clob));
		Assert.Throws<ArgumentException>(() => TransactSqlWriter.Write(blob));
		Assert.Equal("INT4", PostgreSqlWriter.Write(int4));
		Assert.Throws<ArgumentException>(() => SqlWriter.Write(int4));
		Assert.Throws<ArgumentException>(() => TransactSqlWriter.Write(int4));
	}

	/// <summary>
	/// A bare FORWARD is NEXT spelled so: a Forward with neither a count nor ALL would be a second tree for the same text, and
	/// the writer refuses it; FORWARD and BACKWARD spell NEXT and PRIOR alone, and only PostgreSQL reads them.
	/// </summary>
	[Fact]
	public void A_bare_direction_is_next_or_prior_spelled_so()
	{
		static ISqlNode Fetch(FetchOrientation orientation)
		{
			return new Statement.FetchCursor { Cursor = new CursorReference(new QualifiedName(new Identifier("c"))), Orientation = orientation };
		}

		Assert.Equal("FETCH FORWARD c", PostgreSqlWriter.Write(Fetch(new FetchOrientation(FetchOrientationKind.Next) { KindSpelling = FetchOrientationSpelling.Direction })));
		Assert.Equal("FETCH BACKWARD c", PostgreSqlWriter.Write(Fetch(new FetchOrientation(FetchOrientationKind.Prior) { KindSpelling = FetchOrientationSpelling.Direction })));
		Assert.Throws<ArgumentException>(() => PostgreSqlWriter.Write(Fetch(new FetchOrientation(FetchOrientationKind.Forward))));
		Assert.Throws<ArgumentException>(() => PostgreSqlWriter.Write(Fetch(new FetchOrientation(FetchOrientationKind.Backward))));
		Assert.Throws<ArgumentException>(() => PostgreSqlWriter.Write(Fetch(new FetchOrientation(FetchOrientationKind.First) { KindSpelling = FetchOrientationSpelling.Direction })));
		Assert.Throws<ArgumentException>(() => SqlWriter.Write(Fetch(new FetchOrientation(FetchOrientationKind.Next) { KindSpelling = FetchOrientationSpelling.Direction })));
	}

	/// <summary>
	/// Every operator of the standard's JSON comp op reads as its kind, <c>!=</c> as not equal spelled so.
	/// </summary>
	[Theory]
	[InlineData("==", JsonPathComparisonOperator.Equal,          JsonPathComparisonOperatorSpelling.LessGreater)]
	[InlineData("<>", JsonPathComparisonOperator.NotEqual,       JsonPathComparisonOperatorSpelling.LessGreater)]
	[InlineData("!=", JsonPathComparisonOperator.NotEqual,       JsonPathComparisonOperatorSpelling.Exclamation)]
	[InlineData("<",  JsonPathComparisonOperator.Less,           JsonPathComparisonOperatorSpelling.LessGreater)]
	[InlineData(">",  JsonPathComparisonOperator.Greater,        JsonPathComparisonOperatorSpelling.LessGreater)]
	[InlineData("<=", JsonPathComparisonOperator.LessOrEqual,    JsonPathComparisonOperatorSpelling.LessGreater)]
	[InlineData(">=", JsonPathComparisonOperator.GreaterOrEqual, JsonPathComparisonOperatorSpelling.LessGreater)]
	public void A_json_path_comparison_reads_as_its_operator(string op, JsonPathComparisonOperator kind, JsonPathComparisonOperatorSpelling spelling)
	{
		var statement  = (Statement.Select)SqlStandardParser.ParseStatement($"SELECT a[$ ? ($ {op} LAST)] FROM t");
		var query      = (Query.Select)statement.Query;
		var accessor   = (Expression.JsonAccessor)((SelectColumn.ExpressionItem)query.Columns[0]).Expression;
		var subscript  = ((JsonPathAccessor.Array)accessor.Accessor).Subscripts[0];
		var filter     = (JsonPathAccessor.Filter)((JsonPathExpression.Access)subscript.From).Accessor;
		var comparison = Assert.IsType<JsonPathPredicate.Comparison>(filter.Predicate);

		Assert.Equal((kind, spelling), (comparison.Operator, comparison.OperatorSpelling));
	}

	static Query Subquery()
	{
		return new Query.Select { Columns = [new SelectColumn.ExpressionItem(B)], From = new FromClause([new TableSource.Named(new QualifiedName(new Identifier("u")))]) };
	}

	static ISqlNode Filtered(JsonPathComparisonOperator op, JsonPathComparisonOperatorSpelling spelling)
	{
		var context = new JsonPathExpression.Variable(JsonPathVariableKind.Context);
		var last    = new JsonPathExpression.Variable(JsonPathVariableKind.Last);
		var filter  = new JsonPathAccessor.Filter(new JsonPathPredicate.Comparison(context, op, last) { OperatorSpelling = spelling });

		return new Expression.JsonAccessor(A, new JsonPathAccessor.Array([new JsonSubscript(new JsonPathExpression.Access(context, filter), null)]));
	}
}
