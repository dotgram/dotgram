using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

using DotGram.Sql.Ast;
using DotGram.Sql.PostgreSql;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// A node's equality and hash compare every detail but the span, how a construct was spelled included: a property marked
/// <c>[Spelling]</c> takes part. <see cref="SqlComparer.Semantic"/> compares what a construct means and leaves those
/// properties out, and the writer prints the spelling each node holds either way.
/// </summary>
/// <remarks>
/// The flags are found by the attribute, so a spelling added later is held to the rule by being marked, and a flag that
/// says what a construct means is not marked and stays in both comparisons.
/// </remarks>
[Trait("Stack", "small")]
public sealed class SpellingEqualityTests
{
	static readonly Expression A = new Expression.Reference(new QualifiedName(new Identifier("a")));
	static readonly Expression B = new Expression.Reference(new QualifiedName(new Identifier("b")));
	static readonly Expression One = new LiteralValue.Numeric("1", NumericLiteralKind.DecimalInteger);

	/// <summary>
	/// Every property marked <c>[Spelling]</c>, on every record that has it: two nodes that differ in it alone are unequal,
	/// equal under the semantic comparer and hashing alike there, and each still holds its own value.
	/// </summary>
	[Fact]
	public void Every_spelling_takes_part_in_equality_and_the_semantic_comparer_leaves_it_out()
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
			Assert.False(first.Equals(second), name + " is left out of equality");
			Assert.True(SqlComparer.Semantic.Equals(first, second), name + " takes part in the semantic comparison: hold it in a SqlSpelling slot");
			Assert.Equal(SqlComparer.Semantic.GetHashCode(first), SqlComparer.Semantic.GetHashCode(second));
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
		Assert.NotEqual(row, rows);
		Assert.False(SqlComparer.Semantic.Equals(none, row));
		Assert.True(SqlComparer.Semantic.Equals(row, rows));
		Assert.True(SqlComparer.Semantic.Equals(new Limit { Count = One, LimitKeyword = true }, new Limit { Count = One, FetchRowWord = RowWord.Rows }));
		Assert.Equal(SqlComparer.Semantic.GetHashCode(row), SqlComparer.Semantic.GetHashCode(rows));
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
		Assert.NotEqual(@out, output);
		Assert.False(SqlComparer.Semantic.Equals(none, @out));
		Assert.True(SqlComparer.Semantic.Equals(@out, output));
		Assert.Equal(SqlComparer.Semantic.GetHashCode(@out), SqlComparer.Semantic.GetHashCode(output));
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

		var off = Made(type, property, property.PropertyType == typeof(bool?) ? null : false);
		var on  = Made(type, property, true);

		Assert.False(property.IsDefined(typeof(SpellingAttribute), true));
		Assert.NotEqual(off, on);
		Assert.False(SqlComparer.Semantic.Equals(off, on));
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
			(new DataType.Character(CharacterTypeKind.CharacterVarying) { KindSpelling = CharacterTypeSpelling.Varchar }, new DataType.Character(CharacterTypeKind.CharacterVarying, Max: true) { KindSpelling = CharacterTypeSpelling.Varchar }, TransactSqlWriter.Write),
			(new DataType.Binary(BinaryTypeKind.BinaryVarying) { KindSpelling = BinaryTypeSpelling.Varbinary }, new DataType.Binary(BinaryTypeKind.BinaryVarying, Max: true) { KindSpelling = BinaryTypeSpelling.Varbinary }, TransactSqlWriter.Write),
			// The same body read as hexits or as bits: X'10' is eight bits, B'10' two.
			(new LiteralValue.BitString("10"), new LiteralValue.BitString("10") { Hexadecimal = true }, PostgreSqlWriter.Write),
		];

		foreach (var (one, other, write) in pairs)
		{
			Assert.NotEqual(one, other);
			Assert.False(SqlComparer.Semantic.Equals(one, other));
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

	/// <summary>
	/// Two readings of one meaning written two ways are unequal trees, equal under the semantic comparer, and the writers
	/// give each its own text back.
	/// </summary>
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

		Assert.NotEqual(first, second);
		Assert.True(SqlComparer.Semantic.Equals(first, second));
		Assert.Equal(SqlComparer.Semantic.GetHashCode(first), SqlComparer.Semantic.GetHashCode(second));
		Assert.Single(new HashSet<Statement>(SqlComparer.Semantic) { first, second });
		Assert.Equal(2, new HashSet<Statement> { first, second }.Count);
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

		Assert.NotEqual(first, second);
		Assert.True(SqlComparer.Semantic.Equals(first, second));
		Assert.Equal(SqlComparer.Semantic.GetHashCode(first), SqlComparer.Semantic.GetHashCode(second));
		Assert.NotEqual(PostgreSqlWriter.Write(first), PostgreSqlWriter.Write(second));
	}

	/// <summary>A tree equals its own reparse, spelled alike, located or not.</summary>
	[Fact]
	public void A_tree_equals_its_reparse()
	{
		const string text = "SELECT a FROM t WHERE a != b AND DATEADD(dd, 1, a) > 0";

		var first  = TransactSql.TransactSqlParser.ParseStatement(text);
		var second = TransactSql.TransactSqlParser.Located.ParseStatement(TransactSqlWriter.Write(first));

		Assert.Equal(first, second);
		Assert.Equal(first.GetHashCode(), second.GetHashCode());
	}

	/// <summary>
	/// What the semantic comparer does not normalise, as its documentation lists it: how a name is quoted, a default
	/// written or left out where the dialect's reference names none, and a constant's kind. Two names of one type,
	/// <c>INT</c> and <c>INTEGER</c>, are one kind spelled two ways, which it leaves out (<see cref="KindSpellingTests"/>),
	/// and so is a default the reference names (<see cref="ImpliedDefaultTests"/>).
	/// </summary>
	[Theory]
	[InlineData("SELECT a FROM t", "SELECT [a] FROM t")]
	[InlineData("CREATE TABLE t (a int, INDEX i (a))", "CREATE TABLE t (a int, INDEX i (a ASC))")]
	[InlineData("SELECT 'a'", "SELECT N'a'")]
	public void The_semantic_comparer_keeps_apart_what_it_does_not_normalise(string one, string other)
	{
		var first  = TransactSql.TransactSqlParser.ParseStatement(one);
		var second = TransactSql.TransactSqlParser.ParseStatement(other);

		Assert.NotEqual(first, second);
		Assert.False(SqlComparer.Semantic.Equals(first, second));
	}

	/// <summary>The semantic comparer takes null as the default comparer does.</summary>
	[Fact]
	public void The_semantic_comparer_takes_null_as_the_default_comparer_does()
	{
		Assert.True(SqlComparer.Semantic.Equals(null, null));
		Assert.False(SqlComparer.Semantic.Equals(A, null));
		Assert.False(SqlComparer.Semantic.Equals(null, A));
		Assert.Equal(EqualityComparer<ISqlNode>.Default.GetHashCode(null!), SqlComparer.Semantic.GetHashCode(null!));
		Assert.True(SqlComparer.Semantic.Equals(A, A));
		Assert.False(SqlComparer.Semantic.Equals(A, B));
	}

	/// <summary>
	/// No node keeps a hash it worked out once: the same two nodes, hashed by turns under each comparison, give each
	/// comparison's own answer every time. A node that cached its hash would give the first answer to both.
	/// </summary>
	[Fact]
	public void A_node_does_not_keep_its_hash()
	{
		var plain   = TransactSql.TransactSqlParser.ParseStatement("SELECT a FROM t WHERE a <> b");
		var spelled = TransactSql.TransactSqlParser.ParseStatement("SELECT a FROM t WHERE a != b");

		for (var round = 0; round < 3; round++)
		{
			Assert.Equal(SqlComparer.Semantic.GetHashCode(plain), SqlComparer.Semantic.GetHashCode(spelled));
			Assert.NotEqual(plain.GetHashCode(), spelled.GetHashCode());
			Assert.False(plain.Equals(spelled));
			Assert.True(SqlComparer.Semantic.Equals(plain, spelled));
		}

		var fresh = TransactSql.TransactSqlParser.ParseStatement("SELECT a FROM t WHERE a != b");

		Assert.Equal(fresh.GetHashCode(), spelled.GetHashCode());
		Assert.Equal(SqlComparer.Semantic.GetHashCode(fresh), SqlComparer.Semantic.GetHashCode(spelled));
	}

	/// <summary>
	/// A semantic comparison ended by an exception — a tree too deep to compare on this stack — leaves the thread
	/// comparing spellings again.
	/// </summary>
	/// <remarks>
	/// The chain goes through <c>Left</c> of an operation, which a record compares before what follows it: a chain
	/// through the last member a record compares, a <c>Unary</c>'s operand, may be compared in a tail call once the
	/// JIT has optimized its Equals, and then it answers in constant stack instead of throwing (TreeEqualityTests).
	/// </remarks>
	[Fact]
	public void A_semantic_comparison_that_throws_leaves_the_thread_as_it_was()
	{
		var plain   = TransactSql.TransactSqlParser.ParseStatement("SELECT a FROM t WHERE a <> b");
		var spelled = TransactSql.TransactSqlParser.ParseStatement("SELECT a FROM t WHERE a != b");
		var deep    = One;
		var other   = One;

		for (var depth = 0; depth < 200_000; depth++)
		{
			deep  = new Expression.Binary(deep, BinaryOperator.Add, One);
			other = new Expression.Binary(other, BinaryOperator.Add, One);
		}

		Exception? byEquals  = null;
		Exception? byHash    = null;
		var        afterward = (Equal: true, SameHash: true);

		// The thread the comparison runs on: small enough that the chain runs out of it on every platform.
		var thread = new Thread(() =>
		{
			try
			{
				SqlComparer.Semantic.Equals(deep, other);
			}
			catch (Exception exception)
			{
				byEquals = exception;
			}

			try
			{
				SqlComparer.Semantic.GetHashCode(deep);
			}
			catch (Exception exception)
			{
				byHash = exception;
			}

			afterward = (plain.Equals(spelled), plain.GetHashCode() == spelled.GetHashCode());
		}, 1024 * 1024);

		thread.Start();
		thread.Join();

		Assert.IsType<InsufficientExecutionStackException>(byEquals);
		Assert.IsType<InsufficientExecutionStackException>(byHash);
		Assert.Equal((false, false), afterward);
	}

	/// <summary>
	/// Two threads on the same trees, one comparing semantically and one by equality, each get their own answer every
	/// time: the comparison a thread is in is that thread's alone.
	/// </summary>
	[Fact]
	public void Two_threads_comparing_the_same_trees_each_way_do_not_cross()
	{
		const int rounds = 100_000;

		var plain   = TransactSql.TransactSqlParser.ParseStatement("SELECT a FROM t WHERE a <> b");
		var spelled = TransactSql.TransactSqlParser.ParseStatement("SELECT a FROM t WHERE a != b");
		var start   = new Barrier(2);
		var wrong   = new int[2];

		var semantic = new Thread(() =>
		{
			start.SignalAndWait();

			for (var round = 0; round < rounds; round++)
			{
				if (!SqlComparer.Semantic.Equals(plain, spelled) || SqlComparer.Semantic.GetHashCode(plain) != SqlComparer.Semantic.GetHashCode(spelled))
					wrong[0]++;
			}
		});

		var byEquality = new Thread(() =>
		{
			start.SignalAndWait();

			for (var round = 0; round < rounds; round++)
			{
				if (plain.Equals(spelled) || plain.GetHashCode() == spelled.GetHashCode())
					wrong[1]++;
			}
		});

		semantic.Start();
		byEquality.Start();
		semantic.Join();
		byEquality.Join();

		Assert.Equal([0, 0], wrong);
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
	static ISqlNode Made(Type type, PropertyInfo property, object? value)
	{
		var node = (ISqlNode)RuntimeHelpers.GetUninitializedObject(type);

		property.SetValue(node, value);

		return node;
	}

	static Statement Selected(Limit limit)
	{
		return new Statement.Select { Query = new Query.Select { Columns = [new SelectColumn.All()], From = new FromClause([new TableSource.Named(new QualifiedName(new Identifier("t")))]), Limit = limit } };
	}
}
