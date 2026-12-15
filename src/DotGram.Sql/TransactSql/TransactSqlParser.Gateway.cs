using System;

using Ast = DotGram.Sql.Ast;

namespace DotGram.Sql.TransactSql;

// What the dialect-neutral parser (SqlParser.TransactSql) reads this class through: the common tree taken out of the
// records the rules read it into, and a script cut and read batch by batch, as the static entries do both.
internal abstract partial class TransactSqlParser
{
	/// <summary>A statement read, on the common tree, as the static entries hand it back.</summary>
	internal static Match<Ast.Statement> Carried(Match<Build.Statement> read, bool locate)
	{
		return Entries.Carry(read, locate);
	}

	/// <summary>An expression read, on the common tree, as the static entries hand it back.</summary>
	internal static Match<Ast.Expression> Carried(Match<Ast.Expression> read, bool locate)
	{
		return Entries.Carry(read, locate);
	}

	/// <summary>The statements read, on the common tree, as the static entries hand them back.</summary>
	internal static Match<Ast.Statement[]> Carried(Match<Build.Statement[]> read, bool locate)
	{
		return Entries.Carry(read, locate);
	}

	/// <summary>A statement read, on the common tree, answering only whether it is read.</summary>
	internal static bool Carried(bool read, Build.Statement old, bool locate, out Ast.Statement value)
	{
		return Entries.Carry(read, old, locate, out value);
	}

	/// <summary>An expression read, on the common tree, answering only whether it is read.</summary>
	internal static bool Carried(bool read, Ast.Expression old, bool locate, out Ast.Expression value)
	{
		return Entries.Carry(read, old, locate, out value);
	}

	/// <summary>The statements read, on the common tree, answering only whether they are read.</summary>
	internal static bool Carried(bool read, Build.Statement[] old, bool locate, out Ast.Statement[] value)
	{
		return Entries.Carry(read, old, locate, out value);
	}

	/// <summary>
	/// A window of a text cut as a script, as sqlcmd cuts it, given what the script is given, and each batch read by
	/// <paramref name="read"/>; every position the text's.
	/// </summary>
	internal static Match<Ast.Batch[]> Script(
		string input, int at, int length, ScriptOptions? options, Func<ScriptBatch, Match<Ast.Statement[]>> read)
	{
		return SqlScriptReading.Script(input, at, length, options, read);
	}

	/// <summary>One batch of a script, read whole through a window of its text or refused where the reading stops short.</summary>
	internal static Match<Ast.Statement[]> Batch(
		ScriptBatch batch, Func<string, int, int, Match<Ast.Statement[]>> window, Func<string, Match<Ast.Statement[]>> whole)
	{
		return SqlScriptReading.Read(batch, window, whole);
	}
}
