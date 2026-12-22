using System;

using DotGram;

namespace DotGram.Sql.Standard;

/// <summary>
/// SQL-92 as ISO/IEC 9075:1992 writes it: a <c>SELECT</c>, a query expression, a search condition and a
/// value expression, each read into the tree of <c>DotGram.Sql.Ast</c>.
/// </summary>
/// <remarks>
/// <para>
/// The parser for a text held to SQL-92, the compact core every later edition and most engines start
/// from. What that edition does not have is refused, with two exceptions: a <c>/* … */</c> comment,
/// which SQL:1999 added, is read as trivia beside SQL-92's <c>--</c>, and a sign may stand before a
/// value that is itself signed (<c>- -1</c>), where §6.12 gives a factor one sign. It also reads what
/// later editions removed: a bit string literal (<c>B'0101'</c>), <c>BIT</c> and <c>BIT VARYING</c>,
/// and <c>UNION JOIN</c>. <see cref="SqlStandardParser"/> reads SQL:2023, which keeps most of the
/// earlier editions' syntax but refuses those removed constructs; both build the same tree.
/// </para>
/// <para>
/// <b>The rule names are the standard's, production for production.</b>
/// <c>SearchCondition</c>, <c>BooleanTerm</c>, <c>BooleanFactor</c>, <c>BooleanTest</c>,
/// <c>BooleanPrimary</c>, <c>Predicate</c>, <c>RowValueConstructor</c>,
/// <c>ValueExpression</c>, <c>Term</c>, <c>Factor</c>, <c>ValueExpressionPrimary</c> —
/// so that a reader with the standard open can follow one against the other, and so that
/// a disagreement about what something should do is settled by a section number rather
/// than by taste. Where a name would have come from an implementation's object model
/// instead, it did not.
/// </para>
/// <para>
/// The standard's edition is 1992, which is the compact core the later ones extend, and
/// what is taken from later editions is marked where it is taken.
/// </para>
/// <para>
/// <b>One divergence, and it is written where it happens.</b> §6.11 gives four value
/// towers — numeric, string, datetime, interval — that share a bottom, so
/// <c>a + b</c> belongs to two of them at once and only the types of <c>a</c> and
/// <c>b</c> say which. That is not a defect in the standard: §6.11 describes syntax
/// modulo type resolution, and a parser has no types. The four are one untyped ladder
/// here, which is what every implementation does.
/// </para>
/// <para>
/// <b>What it reads it builds as the tree of <c>DotGram.Sql.Ast</c></b>, the one
/// <see cref="SqlStandardParser"/> builds, and in the shape that parser gives the same text: the same
/// records, members, list order, identifier styles, folds and brackets, so a text both read is one
/// tree, and <c>SqlWriter</c> prints it back. <c>ParseSelect</c> gives a <c>Statement.Select</c>,
/// <c>ParseQuery</c> a <c>Query</c>, and <c>ParseSearchCondition</c> and <c>ParseValueExpression</c> an
/// <c>Expression</c>. What SQL-92 has and SQL:2003 took out — a bit string literal, <c>BIT</c> and
/// <c>BIT VARYING</c>, a union join — is SQL-92's own in that tree (<c>Ast/SqlAst.Sql92.cs</c>). An interval
/// qualifier is read as §10.1 writes it, and a length, precision or scale the tree holds as an <c>int</c> is
/// no larger than one (a <c>CURRENT_TIME</c> precision is a literal, and keeps its digits): what SQL-92 does
/// not say is refused, and nothing it reads is left without a record. Its reserved words are §5.2's, all
/// of them, so a field's word after a value is an interval primary (§6.15) and never a name.
/// </para>
/// <para>
/// <b>It is carried immediately, by name.</b> A node is built the moment its rule has been read, and
/// nothing is recorded on a tape and replayed once the parse is accepted. Most of its building rules
/// are read for derivations the parse may give up — an ordered choice tries the longer alternative
/// first — and that is what the request costs: a construction runs for a reading that is then
/// abandoned, and an exception thrown there would escape the publication. None is: the records'
/// constructors and the helpers of <c>Nodes</c> it calls build from what they are given, throw on
/// nothing the grammar hands them and read no host state, so a derivation given up leaves nothing a
/// later one could read. Held to
/// the deferred carrier by an agreement run over the ScriptDom corpus, each statement whole and cut, every string
/// of the tests, every accepted text cut at each word boundary and given a stray token, through all
/// four entries: the same trees, the same messages, nothing thrown; the benchmarks compile the same
/// grammar carried deferred (<c>TapeSql</c>) and hold the two carriers to each other. What it buys is
/// the time the deferred carrier spent recording and replaying, for more bytes allocated where a reading is abandoned
/// part-way — and, on a text refused late, after a long accepted prefix, the time those constructions
/// took.
/// </para>
/// </remarks>
[Gram("SqlStandard92.gram", Lexical = true, Carrier = GramCarrier.Immediate)]
internal abstract partial class Sql92Parser
{
	// Every entry is static and nothing is made of the class, so nothing outside derives from it either.
	Sql92Parser()
	{
	}
}
