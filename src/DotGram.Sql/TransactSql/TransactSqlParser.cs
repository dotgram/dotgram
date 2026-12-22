using System;

using DotGram;
using DotGram.Sql.Standard;

namespace DotGram.Sql.TransactSql;

/// <summary>
/// SQL Server's T-SQL, as the engine reads it: a batch, a script of batches, or one statement or
/// expression, and a batch, a script or a statement also at a named compatibility level from 100 to
/// 170 (<c>ParseSql130</c>, <c>ParseScript130</c>, <c>ParseStatement130</c>, ...). Written as a grammar
/// that stands on its own: it includes no other grammar, and the rules it shares in shape with
/// ISO/IEC 9075:1992 are restated in it.
/// </summary>
/// <remarks>
/// <para>
/// It reads at the standard's levels, with <see cref="SqlStandardParser"/>'s names and the same tree
/// (<c>DotGram.Sql.Ast</c>): <c>ParseExpression</c>, <c>ParseSearchCondition</c>, <c>ParseStatement</c>
/// and <c>ParseSql</c>, and a query statement alone, <c>ParseSelect</c>, which refuses any other
/// statement. A query is the <c>Statement.Select</c> that holds it.
/// </para>
/// <para>
/// <c>ParseSql</c> reads what a program sends the server in one call, and reads it as the server
/// does — so a <c>GO</c> there is a word, and <c>SELECT 1</c> and then a line <c>GO</c> is a column
/// called <c>GO</c>. Text from a file or an editor is a script, whose <c>GO</c> lines and sqlcmd
/// commands are the client tool's: read it with <c>ParseScript</c>, or cut it with
/// <see cref="SqlScript.Read"/> and read each batch with <c>TryParseSql(ScriptBatch)</c>.
/// <see cref="SqlScript.HasClientSyntax"/> says whether text of unknown origin is a script.
/// </para>
/// </remarks>
// One parser, read through two doors: the methods below, and the same methods in `Located`,
// which ask the same reading to tell every value where it was written and where the text in
// front of it began. Locations are not free for a recognizer, so whoever needs them asks for
// them by name, `TransactSqlParser.Located.TryParseStatement`. The grammar is compiled once: one
// reader, which asks once a record whether to keep where the record stands, and a walk that builds
// the values generic over whether the reading locates, which the runtime compiles once for each.
// Carried immediately, by name: every construction runs the moment its alternative is read,
// rather than being recorded on the tape and replayed after the parse is accepted. The gates
// `Auto` asks would keep this grammar on the tape (about half of its building rules are read for
// derivations the parse may give up), and that is what the request costs: a construction runs for
// a reading that is then abandoned, and an exception thrown there escapes the publication. Here
// none can. The builders (TransactSql/Building) make the common tree's nodes from what they are
// given, and a part with no place there yet is a gap they hold rather than an exception they let
// out; what else they read — the reading's text and whether it publishes locations — is set before
// the reading starts and does not change during it. The dialect's version is a binding fixed at
// compile time and whether a reading locates is a flag of the call, so a discarded derivation
// leaves nothing behind that a later one could read. The entries hand back the common tree, and a
// construct with no place there yet as an Extension node.
// Held to the tape by an agreement run over the ScriptDom corpus, each statement whole and cut,
// every string of the tests, every accepted text cut at each word boundary and given a stray
// token, through the plain and the located door: the same trees, the same messages, nothing thrown.
// What it buys is the time the tape spent recording and replaying — about half of every T-SQL
// row of the stand — for more bytes allocated on a reading that is abandoned part-way.
[Gram("TransactSql.gram", Lexical = true, Carrier = GramCarrier.Immediate)]
[GramParserVariant("Located", LocationType = typeof(ISqlLocatable), UsePerCallLocations = true)]
internal abstract partial class TransactSqlParser
{
	// Every entry is static and nothing is made of the class, so nothing outside derives from it either.
	TransactSqlParser()
	{
	}
}
