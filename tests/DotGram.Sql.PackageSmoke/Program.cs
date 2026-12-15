using System;
using System.Runtime.InteropServices;

using DotGram.Sql;

var transactSql = SqlParser.TransactSql();
var select = transactSql.ParseStatement("select name from Users where id > @id");
if (select is not DotGram.Sql.Ast.Statement.Select { Query: DotGram.Sql.Ast.Query.Select })
	throw new Exception("Expected a T-SQL select.");
var written = DotGram.Sql.Ast.TransactSqlWriter.Write(select);
if (DotGram.Sql.Ast.TransactSqlWriter.Write(transactSql.ParseStatement(written)) != written)
	throw new Exception("T-SQL did not survive a writer round trip.");
var standardSql = SqlParser.StandardSql();
var standard = standardSql.ParseStatement("SELECT a FROM t WHERE a > 1");
var standardText = DotGram.Sql.Ast.SqlWriter.Write(standard);
if (DotGram.Sql.Ast.SqlWriter.Write(standardSql.ParseStatement(standardText)) != standardText)
	throw new Exception("SQL:2023 did not survive a writer round trip.");
if (SqlParser.StandardSql(StandardSqlVersion.Sql92).ParseExpression("1 + 2") is null)
	throw new Exception("Expected a SQL-92 expression.");
var postgreSql = SqlParser.PostgreSql().ParseStatement("SELECT a FROM t WHERE a > 1");
if (postgreSql is not DotGram.Sql.Ast.Statement.Select)
	throw new Exception("Expected a PostgreSQL select.");
Console.WriteLine($"DotGram.Sql package smoke: four dialects parsed ({RuntimeInformation.FrameworkDescription}).");
