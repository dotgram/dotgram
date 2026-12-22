using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using DotGram.Tests;

using Xunit;

using Ast = DotGram.Sql.Ast;

namespace DotGram.Sql.Tests;

/// <summary>
/// The code the package's own pages show, run rather than read.
/// </summary>
/// <remarks>
/// Copied from the fences of <c>README.md</c> and <c>SKILL.md</c> as they stand, call for call,
/// rather than written again to the same meaning: a page that leaves out what its example needs
/// reads as if it works, and only a literal copy finds that out. Where a copy does not run, the
/// page is what is wrong.
/// </remarks>
public sealed class ShippedExampleTests
{
	/// <summary>The README's opening example, to its last line.</summary>
	[Fact]
	public void The_readme_example_runs()
	{
		var parser = SqlParser.TransactSql();          // or StandardSql(), or PostgreSql()
		var match  = parser.TryParseStatement("select name from Users where id > @id");

		var select = (Ast.Statement.Select)match.Value;
		var query  = (Ast.Query.Select)select.Query;

		var from = (Ast.TableSource.Named)query.From!.Sources[0];   // from.Name.Last.Text is "Users"

		Assert.Equal("Users", from.Name.Last.Text);
	}

	/// <summary>
	/// The README's script example: the reading, the batches read one at a time, and where the one
	/// that is refused was written.
	/// </summary>
	[Fact]
	public void The_readme_script_example_runs()
	{
		var said = new List<string>();

		var text   = "CREATE TABLE $(db).dbo.t (a int)\nGO\nSELECT FROM t\n";
		var script = SqlScript.Read(text, new ScriptOptions
		{
			Profile        = ScriptProfile.SqlCmd(),                               // or ScriptProfile.Ssms(): GO lines only
			Variables      = new Dictionary<string, string> { ["db"] = "Sales" }, // sqlcmd's -v
			ResolveInclude = include => File.Exists(include.Path) ? new ScriptSource(include.Path, File.ReadAllText(include.Path)) : null,
			SourceName     = "deploy.sql",
		});

		var parser = SqlParser.TransactSql(TransactSqlVersion.Sql2019, new SqlParserOptions { Locations = true });

		foreach (var batch in script.Batches)
		{
			var match = parser.TryParseSql(batch);

			if (!match.IsSuccess)
			{
				var where = batch.Locate(match.Position, 0);

				said.Add($"{where.Source}({where.Span.At})");   // deploy.sql(43): …
			}
		}

		Assert.Equal(2, script.Batches.Count);
		Assert.Equal("CREATE TABLE Sales.dbo.t (a int)\n", script.Batches[0].ToString());
		Assert.Equal(["deploy.sql(43)"], said);
	}

	/// <summary>The SKILL's first example: the match, the writer, and the walk that collects tables.</summary>
	[Fact]
	public void The_skill_example_runs()
	{
		var match = SqlParser.TransactSql().TryParseStatement("select name from Users where id > @id");

		Assert.True(match.IsSuccess);                       // the page returns here instead

		var select = (Ast.Statement.Select)match.Value;
		string text = Ast.TransactSqlWriter.Write(select);  // SELECT name FROM Users WHERE id > @id

		var tables = new List<string>();
		SqlWalker.Walk(select, node =>
		{
			if (node is Ast.TableSource.Named named)
				tables.Add(named.Name.Last.Text);           // Users
			return true;                                    // false stops the walk
		});

		Assert.Equal("SELECT name FROM Users WHERE id > @id", text);
		Assert.Equal(["Users"], tables);
	}

	/// <summary>The SKILL's names: a qualified name joined from its parts, and a CTE told from a table.</summary>
	[Fact]
	public void The_skill_names_example_runs()
	{
		var sql   = "with recent as (select id from sales.Orders) select * from recent join dbo.Users u on u.id = recent.id";
		var ctes  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var names = new List<string>();

		SqlWalker.Walk(SqlParser.TransactSql().ParseStatement(sql), node =>
		{
			if (node is Ast.CommonTableExpression cte)
				ctes.Add(cte.Name.Text);
			else if (node is Ast.TableSource.Named { Name: var name } && !(name.Count == 1 && ctes.Contains(name.Last.Text)))
				names.Add(string.Join(".", name.Parts.Select(part => part.Text)));   // sales.Orders, dbo.Users
			return true;
		});

		Assert.Equal(["recent"], ctes);
		Assert.Equal(["sales.Orders", "dbo.Users"], names);
	}

	/// <summary>The SKILL's refusal shown to a user: a line, a column and a word, not the list.</summary>
	[Fact]
	public void The_skill_refusal_example_runs()
	{
		var said = new List<string>();

		var text    = "select name\nfrom Users where";
		var refused = SqlParser.TransactSql().TryParseStatement(text);

		if (!refused.IsSuccess)
		{
			var before = text.Substring(0, refused.Position);
			var line   = before.Split('\n').Length;
			var column = before.Length - before.LastIndexOf('\n');
			var near   = refused.Position == text.Length ? "the end of the text" : "'" + text.Substring(refused.Position).Split(' ', '\n')[0] + "'";

			said.Add($"Syntax error at {line}:{column}, near {near}.");   // Syntax error at 2:17, near the end of the text.
		}

		Assert.Equal(["Syntax error at 2:17, near the end of the text."], said);
	}

	/// <summary>
	/// And every block of both pages compiles as the page writes it: on its own, with the usings it
	/// and the blocks before it name, and no implicit ones — which is what a consumer aiming at
	/// netstandard2.0 has (D56).
	/// </summary>
	[Theory]
	[MemberData(nameof(Pages))]
	public void Every_block_of_a_page_compiles_as_it_is_written(string page, int block)
	{
		var blocks = ShippedPages.Blocks(page);
		var code   = ShippedPages.Inherited(blocks, block) + blocks[block];

		var said = ShippedPages.Compiles(code);

		Assert.True(said is null, said + Environment.NewLine + "----" + Environment.NewLine + code);
	}

	public static TheoryData<string, int> Pages => ShippedPages.Every(
		ShippedPages.PageOf(typeof(Ast.SqlWriter), "README.md"),
		ShippedPages.PageOf(typeof(Ast.SqlWriter), "SKILL.md"));

	/// <summary>The SKILL's second example: the standard's own parser, its writer, and what it refuses.</summary>
	[Fact]
	public void The_skill_standard_example_runs()
	{
		var standard = SqlParser.StandardSql();

		Ast.Expression e = standard.ParseExpression("a + b * 2");
		string again     = Ast.SqlWriter.Write(e);     // a + b * 2

		Assert.Equal("a + b * 2", again);

		bool readsTop = standard.TryParseStatement("SELECT TOP 1 a FROM t").IsSuccess;  // false

		Assert.False(readsTop);

		// A statement's kind is the type of its node.
		if (standard.ParseStatement("SELECT a FROM t;") is Ast.Statement.Select { Query.Locking.Count: 0 } query)
			again = Ast.SqlWriter.Write(query);         // SELECT a FROM t

		Ast.Statement[] all = standard.ParseSql("INSERT INTO t VALUES (1); DELETE FROM t");  // two

		Assert.Equal("SELECT a FROM t", again);
		Assert.Equal(2, all.Length);
	}
}
