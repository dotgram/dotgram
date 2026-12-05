using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

using DotGram.Sql.Ast;
using DotGram.Sql.PostgreSql;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// A node's equality and hash compare what a construct means and leave out how it was spelled: a property marked
/// <c>[Spelling]</c> takes no part, as the span does not, and the writer still prints the spelling each node holds.
/// </summary>
/// <remarks>
/// The flags are found by the attribute, so a spelling added later is held to the rule by being marked, and a flag that
/// says what a construct means is not marked and stays in equality.
/// </remarks>
public sealed class SpellingEqualityTests
{
	static readonly Expression A = new Expression.Reference(new QualifiedName(new Identifier("a")));
	static readonly Expression B = new Expression.Reference(new QualifiedName(new Identifier("b")));
	static readonly Expression One = new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger);

	/// <summary>
	/// Every property marked <c>[Spelling]</c>, on every record that has it: two nodes that differ in it alone are equal
	/// and hash alike, and each still holds its own value.
	/// </summary>
	[Fact]
	public void Every_spelling_is_left_out_of_equality_and_the_hash()
	{
		var marked = Marked();

		Assert.True(marked.Count >= 187, $"{marked.Count} spellings found");

		foreach (var (type, property) in marked)
		{
			var (one, other) = TwoValues(property);

			var first        = Made(type, property, one);
			var second       = Made(type, property, other);
			var name         = property.DeclaringType!.Name + "." + property.Name;

			Assert.Equal(one, property.GetValue(first));
			Assert.Equal(other, property.GetValue(second));
			Assert.True(first.Equals(second), name + " takes part in equality: hold it in a SqlSpelling slot");
			Assert.Equal(first.GetHashCode(), second.GetHashCode());
		}
	}

	/// <summary>
	/// A FETCH written with no count, <c>FETCH FIRST ROW ONLY</c>, returns one row, and a limit without a FETCH
	/// returns all of them: whether the word is there is meaning, though which word it is is not.
	/// </summary>
	[Fact]
	public void A_fetch_written_without_a_count_is_not_a_limit_without_one()
	{
		var none = new Limit { Offset = A };
		var row  = new Limit { Offset = A, FetchRowWord = RowWord.Row };
		var rows = new Limit { Offset = A, FetchRowWord = RowWord.Rows };

		Assert.NotEqual(none, row);
		Assert.Equal(row, rows);
		Assert.Equal(new Limit { Count = One, LimitKeyword = true }, new Limit { Count = One, FetchRowWord = RowWord.Rows });
		Assert.Equal(row.GetHashCode(), rows.GetHashCode());
		Assert.NotEqual(SqlWriter.Write(Selected(row)), SqlWriter.Write(Selected(rows)));
	}

	/// <summary>
	/// OUT and OUTPUT pass a variable back alike; an argument with neither does not pass it back: whether the word is
	/// there is meaning, though which word it is is not.
	/// </summary>
	[Fact]
	public void An_argument_passed_back_is_not_one_passed_in()
	{
		var value  = new Expression.Variable(new Identifier("@a"));
		var none   = new ExecuteArgument(value);
		var @out   = new ExecuteArgument(value) { Output = OutputKeyword.Out };
		var output = new ExecuteArgument(value) { Output = OutputKeyword.Output };

		Assert.NotEqual(none, @out);
		Assert.Equal(@out, output);
		Assert.Equal(@out.GetHashCode(), output.GetHashCode());
	}

	/// <summary>
	/// Flags that read like a word written or left out and say what the statement does, as the census found them: two
	/// nodes that differ in one alone stay unequal.
	/// </summary>
	[Theory]
	[InlineData(typeof(GroupByClause), nameof(GroupByClause.AllKeyword))]
	[InlineData(typeof(TableSource.Subquery), nameof(TableSource.Subquery.Lateral))]
	[InlineData(typeof(Statement.Return), nameof(Statement.Return.NullKeyword))]
	[InlineData(typeof(GroupingElement.Ordinary), nameof(GroupingElement.Ordinary.Parenthesized))]
	[InlineData(typeof(Assignment), nameof(Assignment.Parenthesized))]
	[InlineData(typeof(Expression.Invocation), nameof(Expression.Invocation.WithoutParentheses))]
	[InlineData(typeof(Expression.Match), nameof(Expression.Match.UniqueKeyword))]
	[InlineData(typeof(ObjectReference.OnTable), nameof(ObjectReference.OnTable.DomainWord))]
	[InlineData(typeof(RoutineDesignator), nameof(RoutineDesignator.SpecificKeyword))]
	[InlineData(typeof(JsonTableDefinition), nameof(JsonTableDefinition.Primitive))]
	[InlineData(typeof(CorrespondingClause), nameof(CorrespondingClause.By))]
	[InlineData(typeof(TableSource.Named), nameof(TableSource.Named.Only))]
	[InlineData(typeof(TableSource.Join), nameof(TableSource.Join.Natural))]
	[InlineData(typeof(AlterTableAction.Rebuild), nameof(AlterTableAction.Rebuild.All))]
	[InlineData(typeof(Statement.Commit), nameof(Statement.Commit.DelayedDurability))]
	public void A_flag_that_reads_like_a_word_and_is_meaning_keeps_its_nodes_apart(Type type, string name)
	{
		var property = type.GetProperty(name)!;

		Assert.False(property.IsDefined(typeof(SpellingAttribute), true));
		Assert.NotEqual(Made(type, property, property.PropertyType == typeof(bool?) ? null : false), Made(type, property, true));
	}

	/// <summary>
	/// The flags that look like spellings and are meaning: two nodes that differ in one are unequal, and are written
	/// differently.
	/// </summary>
	[Fact]
	public void A_flag_that_changes_the_meaning_keeps_its_nodes_apart()
	{
		(ISqlNode One, ISqlNode Other, Func<ISqlNode, string> Write)[] pairs =
		[
			// varchar(MAX) is a large object, varchar with no length one character.
			(new DataType.Character(CharacterTypeKind.Varchar), new DataType.Character(CharacterTypeKind.Varchar, Max: true), TransactSqlWriter.Write),
			(new DataType.Binary(BinaryTypeKind.Varbinary), new DataType.Binary(BinaryTypeKind.Varbinary, Max: true), TransactSqlWriter.Write),
			// The same body read as hexits or as bits: X'10' is eight bits, B'10' two.
			(new LiteralValue.BitString("10"), new LiteralValue.BitString("10") { Hexadecimal = true }, PostgreSqlWriter.Write),
		];

		foreach (var (one, other, write) in pairs)
		{
			Assert.NotEqual(one, other);
			Assert.NotEqual(write(one), write(other));
		}

		var names = Marked().Select(static one => one.Property.DeclaringType!.Name + "." + one.Property.Name).ToHashSet(StringComparer.Ordinal);

		Assert.DoesNotContain("Character.Max", names);
		Assert.DoesNotContain("Binary.Max", names);
		Assert.DoesNotContain("BitString.Hexadecimal", names);
	}

	/// <summary>
	/// Two records the writer asks whether a node is exactly the plain one, by comparing it with a new one: a spelling on
	/// either would pass that check and be dropped, so neither may have one.
	/// </summary>
	[Theory]
	[InlineData(typeof(Expression.Invocation))]
	[InlineData(typeof(Query.Parenthesized))]
	public void A_record_the_writer_compares_with_a_plain_one_has_no_spelling(Type type)
	{
		var spelled = type.GetProperties().Where(static one => one.IsDefined(typeof(SpellingAttribute), true)).Select(static one => one.Name).ToList();

		Assert.True(
			spelled.Count == 0,
			$"{type.Name} has [Spelling] on {string.Join(", ", spelled)}; the writer compares it with a new {type.Name} to see that "
				+ "nothing else is set, which a spelling would pass. Change that check before marking the property.");
	}

	/// <summary>Two readings of one meaning written two ways are equal trees, and the writers give each its own text back.</summary>
	[Theory]
	[InlineData("SELECT a FROM t WHERE a != b", "SELECT a FROM t WHERE a <> b")]
	[InlineData("DROP PROC p", "DROP PROCEDURE p")]
	[InlineData("BEGIN TRAN", "BEGIN TRANSACTION")]
	[InlineData("DELETE t", "DELETE FROM t")]
	[InlineData("SELECT x = a FROM t", "SELECT a x FROM t")]
	[InlineData("SELECT DATEADD(dd, 1, a)", "SELECT DATEADD(day, 1, a)")]
	[InlineData("SELECT CAST(a AS [int])", "SELECT CAST(a AS int)")]
	[InlineData("ALTER DATABASE d MODIFY FILEGROUP fg READONLY", "ALTER DATABASE d MODIFY FILEGROUP fg READ_ONLY")]
	public void Two_spellings_of_one_TSQL_statement_are_equal(string one, string other)
	{
		var first  = TransactSql.TransactSqlParser.ParseStatement(one);
		var second = TransactSql.TransactSqlParser.ParseStatement(other);

		Assert.Equal(first, second);
		Assert.Equal(first.GetHashCode(), second.GetHashCode());
		Assert.False(Spellings.Same(first, second));
		Assert.Single(new HashSet<Statement> { first, second });
		Assert.NotEqual(TransactSqlWriter.Write(first), TransactSqlWriter.Write(second));
	}

	/// <summary>The same of PostgreSQL's spellings.</summary>
	[Theory]
	[InlineData("SELECT a::int", "SELECT CAST(a AS int)")]
	[InlineData("SELECT a ISNULL", "SELECT a IS NULL")]
	[InlineData("CREATE TEMP TABLE t (a int)", "CREATE TEMPORARY TABLE t (a int)")]
	[InlineData("SELECT a FROM t LIMIT 5", "SELECT a FROM t FETCH FIRST 5 ROWS ONLY")]
	[InlineData("SELECT a FROM t FETCH FIRST 5 ROW ONLY", "SELECT a FROM t FETCH NEXT 5 ROWS ONLY")]
	[InlineData("SELECT CAST(a AS timestamptz)", "SELECT CAST(a AS timestamp with time zone)")]
	[InlineData("ANALYSE t", "ANALYZE t")]
	[InlineData("SHOW TIME ZONE", "SHOW timezone")]
	public void Two_spellings_of_one_PostgreSQL_statement_are_equal(string one, string other)
	{
		var first  = PostgreSqlParser.ParseStatement(one);
		var second = PostgreSqlParser.ParseStatement(other);

		Assert.Equal(first, second);
		Assert.Equal(first.GetHashCode(), second.GetHashCode());
		Assert.False(Spellings.Same(first, second));
		Assert.NotEqual(PostgreSqlWriter.Write(first), PostgreSqlWriter.Write(second));
	}

	/// <summary>The spelling-aware comparison a round trip is held to passes a tree and its own reparse.</summary>
	[Fact]
	public void The_spelling_aware_comparison_passes_a_tree_and_its_reparse()
	{
		const string text = "SELECT a FROM t WHERE a != b AND DATEADD(dd, 1, a) > 0";

		var first  = TransactSql.TransactSqlParser.ParseStatement(text);
		var second = TransactSql.TransactSqlParser.Located.ParseStatement(TransactSqlWriter.Write(first));

		Spellings.Equal(first, second);
	}

	/// <summary>
	/// Each property marked <c>[Spelling]</c>, once, with a record that has it: its own, or the first concrete one of the
	/// family whose base declares it.
	/// </summary>
	static List<(Type Type, PropertyInfo Property)> Marked()
	{
		var types = typeof(Statement).Assembly.GetTypes();

		return
		[
			.. from type in types
			   where typeof(ISqlNode).IsAssignableFrom(type)
			   from property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
			   where property.IsDefined(typeof(SpellingAttribute), true)
			   select (type.IsAbstract ? types.First(one => !one.IsAbstract && type.IsAssignableFrom(one)) : type, property),
		];
	}

	/// <summary>Two values of a spelling: off and on, two words, or none and a name.</summary>
	static (object? One, object? Other) TwoValues(PropertyInfo property)
	{
		var type = property.PropertyType;
		var bare = Nullable.GetUnderlyingType(type) ?? type;

		if (bare == typeof(bool))
			return (false, true);

		if (bare.IsEnum)
		{
			var values = Enum.GetValues(bare);

			return values.Length > 1 ? (values.GetValue(0), values.GetValue(1)) : (null, values.GetValue(0));
		}

		if (bare == typeof(QualifiedName))
			return (null, new QualifiedName(new Identifier("int")));

		if (bare == typeof(LiteralSpelling))
			return (null, new LiteralSpelling("E'a'"));

		throw new InvalidOperationException($"{property.DeclaringType!.Name}.{property.Name} is a {type.Name}; give it two values here");
	}

	/// <summary>A node of the type with nothing set but the spelling: equality reads its fields, not its meaning.</summary>
	static object Made(Type type, PropertyInfo property, object? value)
	{
		var node = RuntimeHelpers.GetUninitializedObject(type);

		property.SetValue(node, value);

		return node;
	}

	static Statement Selected(Limit limit)
	{
		return new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([new TableSource.Named(new QualifiedName(new Identifier("t")))]), Limit = limit } };
	}
}
