using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Sql;
using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Ast = DotGram.Sql.Ast;

namespace DotGram.Benchmarks;

// The public door beside the internal readings: SqlParser's TryParseStatement of each dialect against the generated
// entry it wraps, on one accepted statement and one refused late, so that what the gateway adds to a reading is on the
// record — the struct it answers with, the instance it reads through, and the refusal's message left unbuilt. The
// generated entry is the base; the two must agree on the tree, written out, where both accept, and on the position and
// the message where both refuse.
static partial class Stand
{
	/// <summary>A SELECT of twenty columns from one table with one predicate, with the semicolon T-SQL and the standard read.</summary>
	static readonly string FacadeSelect20 = "SELECT " + string.Join(", ", Enumerable.Range(0, 20).Select(static i => "a" + i)) + " FROM t WHERE a0 = 1;";

	/// <summary>A select refused near its end, after a long accepted prefix.</summary>
	const string FacadeRefusedLate = "SELECT a, b, c FROM t WHERE a = 1 AND b = 2 AND c = ;";

	static IEnumerable<Workload> FacadeWorkloads()
	{
		var standard    = SqlParser.StandardSql();
		var sql92       = SqlParser.StandardSql(StandardSqlVersion.Sql92);
		var transactSql = SqlParser.TransactSql();
		var postgreSql  = SqlParser.PostgreSql();

		var sql92Select20 = Sql92Columns(20);
		var sql92Refused  = "SELECT a, b, c FROM t WHERE a = 1 AND b = 2 AND c = ";

		foreach (var (name, text) in new[] { ("select20", FacadeSelect20), ("refused-late", FacadeRefusedLate) })
		{
			yield return Facade(
				"standard-" + name, text,
				static one => SqlStandardParser.TryParseStatement(one).IsSuccess,
				one => standard.TryParseStatement(one).IsSuccess,
				one =>
				{
					var read = SqlStandardParser.TryParseStatement(one);
					var said = standard.TryParseStatement(one);

					return FacadeAgreement(read.IsSuccess, read.Position, read.Error, read.IsSuccess ? Ast.SqlWriter.Write(read.Value) : null,
						said.IsSuccess, said.Position, said.Error, said.IsSuccess ? Ast.SqlWriter.Write(said.Value) : null);
				});

			yield return Facade(
				"tsql-" + name, text,
				static one => TransactSqlParser.TryParseStatement(one).IsSuccess,
				one => transactSql.TryParseStatement(one).IsSuccess,
				one =>
				{
					var read = TransactSqlParser.TryParseStatement(one);
					var said = transactSql.TryParseStatement(one);

					return FacadeAgreement(read.IsSuccess, read.Position, read.Error, read.IsSuccess ? Ast.TransactSqlWriter.Write(read.Value) : null,
						said.IsSuccess, said.Position, said.Error, said.IsSuccess ? Ast.TransactSqlWriter.Write(said.Value) : null);
				});

			yield return Facade(
				"pgsql-" + name, text,
				static one => PostgreSqlParser.TryParseStatement(one).IsSuccess,
				one => postgreSql.TryParseStatement(one).IsSuccess,
				one =>
				{
					var read = PostgreSqlParser.TryParseStatement(one);
					var said = postgreSql.TryParseStatement(one);

					return FacadeAgreement(read.IsSuccess, read.Position, read.Error, read.IsSuccess ? Ast.PostgreSqlWriter.Write(read.Value) : null,
						said.IsSuccess, said.Position, said.Error, said.IsSuccess ? Ast.PostgreSqlWriter.Write(said.Value) : null);
				});
		}

		foreach (var (name, text) in new[] { ("select20", sql92Select20), ("refused-late", sql92Refused) })
		{
			yield return Facade(
				"sql92-" + name, text,
				static one => Sql92Parser.TryParseSelect(one).IsSuccess,
				one => sql92.TryParseStatement(one).IsSuccess,
				one =>
				{
					var read = Sql92Parser.TryParseSelect(one);
					var said = sql92.TryParseStatement(one);

					return FacadeAgreement(read.IsSuccess, read.Position, read.Error, read.IsSuccess ? Ast.SqlWriter.Write(read.Value) : null,
						said.IsSuccess, said.Position, said.Error, said.IsSuccess ? Ast.SqlWriter.Write(said.Value) : null);
				});
		}
	}

	/// <summary>One text read by a generated entry and by the gateway that wraps it; the generated entry is the base.</summary>
	static Workload Facade(string name, string text, Func<string, bool> generated, Func<string, bool> facade, Func<string, string?> disagreement)
	{
		return new Workload(
			"facade",
			name,
			[
				new Reading("generated", () => generated(text) ? 1 : 0),
				new Reading("facade",    () => facade(text) ? 1 : 0),
			],
			() => disagreement(text));
	}

	/// <summary>What differs between a generated reading and the gateway's, or null where they agree.</summary>
	static string? FacadeAgreement(
		bool generatedRead, long generatedPosition, string? generatedError, string? generatedWritten,
		bool facadeRead, long facadePosition, string? facadeError, string? facadeWritten)
	{
		if (generatedRead != facadeRead)
			return $"  generated {(generatedRead ? "accepted" : "refused")}, facade {(facadeRead ? "accepted" : "refused")}";

		if (!generatedRead)
		{
			return generatedPosition == facadePosition && generatedError == facadeError
				? null
				: $"  generated refused at {generatedPosition}: {generatedError}\n  facade    refused at {facadePosition}: {facadeError}";
		}

		return generatedWritten == facadeWritten ? null : $"  generated {generatedWritten}\n  facade    {facadeWritten}";
	}
}
