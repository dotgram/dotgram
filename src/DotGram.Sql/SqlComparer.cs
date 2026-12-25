using System;
using System.Collections.Generic;

using DotGram.Sql.Ast;

namespace DotGram.Sql;

/// <summary>
/// Comparisons of trees other than a node's own equality.
/// </summary>
/// <remarks>
/// <para>
/// A node's <c>Equals</c> and <c>GetHashCode</c> compare every detail of the tree but where it was written: two trees
/// that differ only in how something was spelled — <c>a != b</c> and <c>a &lt;&gt; b</c>, <c>DROP PROC p</c> and
/// <c>DROP PROCEDURE p</c>, <c>'a'</c> and PostgreSQL's <c>E'a'</c> — are unequal, as their text is.
/// </para>
/// </remarks>
public static class SqlComparer
{
	/// <summary>
	/// Compares trees as a node's own equality does, but leaves out how a construct was spelled where the reference gives
	/// two spellings one meaning: <c>!=</c> and <c>&lt;&gt;</c>, <c>PROC</c> and <c>PROCEDURE</c>, <c>TRAN</c> and
	/// <c>TRANSACTION</c>, a constant written as <c>'a'</c>, <c>E'a'</c> or <c>$$a$$</c>, <c>LIMIT 5</c> and
	/// <c>FETCH FIRST 5 ROWS ONLY</c>. Such trees are equal and hash alike.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What it leaves out is every property the tree marks as a spelling, and nothing else. It does not normalise:
	/// </para>
	/// <list type="bullet">
	/// <item><description>
	/// how an identifier is quoted: <c>a</c>, <c>[a]</c> and <c>"a"</c> are three names, as the tree reads them;
	/// </description></item>
	/// <item><description>
	/// a default written or left out where the dialect's reference names none: T-SQL's <c>INDEX i (a)</c> and
	/// <c>INDEX i (a ASC)</c> in a <c>CREATE TABLE</c> are unequal. Where it names one, the parser sets the default and
	/// marks it as left out with a spelling, so <c>ORDER BY a</c> and <c>ORDER BY a ASC</c> are equal under this comparer;
	/// </description></item>
	/// <item><description>
	/// a constant's kind: <c>'a'</c> and <c>N'a'</c> are two constants, under this comparer as under equality.
	/// </description></item>
	/// </list>
	/// <para>
	/// The comparison runs on the calling thread, in the nodes' own <c>Equals</c> and <c>GetHashCode</c>: for the length
	/// of the call the thread is marked to leave spellings out, and the mark is taken off however the call ends. So a
	/// set or a dictionary made with this comparer, and one made without it, can be used side by side and from any
	/// number of threads. The nodes of this library run no code of anybody else's while they compare; a node type
	/// defined outside it — an <see cref="ISqlNode"/> of your own, or a record derived from one of the tree's abstract
	/// records, which C# lets any assembly do — runs its own <c>Equals</c> and <c>GetHashCode</c> inside the call, and
	/// any tree it compares there leaves spellings out as well.
	/// </para>
	/// </remarks>
	public static IEqualityComparer<ISqlNode> Semantic { get; } = new SemanticComparer();

	/// <summary>How many semantic comparisons are under way on this thread, one inside another.</summary>
	[ThreadStatic] static int semanticDepth;

	/// <summary>Whether a spelling slot compares as equal and hashes as nothing: inside <see cref="Semantic"/>.</summary>
	internal static bool LeavesOutSpellings
	{
		get
		{
			return semanticDepth > 0;
		}
	}

	sealed class SemanticComparer : IEqualityComparer<ISqlNode>
	{
		public bool Equals(ISqlNode? x, ISqlNode? y)
		{
			if (ReferenceEquals(x, y))
				return true;

			if (x is null || y is null)
				return false;

			semanticDepth++;

			try
			{
				return x.Equals(y);
			}
			finally
			{
				semanticDepth--;
			}
		}

		public int GetHashCode(ISqlNode obj)
		{
			if (obj is null)
				return 0;

			semanticDepth++;

			try
			{
				return obj.GetHashCode();
			}
			finally
			{
				semanticDepth--;
			}
		}
	}
}
