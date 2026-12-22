using System;

using DotGram.Sql.Ast;

namespace DotGram.Sql;

// Inside the namespace, where they are asked before DotGram.Sql's own Expression and Query — the tree T-SQL builds.
using Expression = DotGram.Sql.Ast.Expression;
using Query = DotGram.Sql.Ast.Query;

/// <summary>
/// The factories more than one dialect's grammar calls: the nodes of the common tree that they build alike, from the
/// same words. A factory a dialect reads its own way stays in that dialect's own class.
/// </summary>
internal static class SqlNodes
{
	/// <summary>ALL or DISTINCT by its word; null where none was written.</summary>
	public static SetQuantifier? SetQuantifierOf(string? word)
	{
		return word is null ? null : (word[0] | 0x20) == 'a' ? SetQuantifier.All : SetQuantifier.Distinct;
	}

	/// <summary>A sort key, and the direction and the place of nulls by their words, where they were written.</summary>
	public static SortItem Sorted(Expression key, string? direction, string? nulls)
	{
		return new SortItem(
			key,
			direction is null ? null : (direction[0] | 0x20) == 'a' ? SortDirection.Asc : SortDirection.Desc,
			nulls is null ? null : (nulls[0] | 0x20) == 'f' ? NullOrdering.First : NullOrdering.Last);
	}

	/// <summary>What a window frame's <c>EXCLUDE</c> leaves out, by the words after it.</summary>
	public static WindowFrameExclusion Exclusion(string words)
	{
		return (words.TrimStart()[0] | 0x20) switch
		{
			'c' => WindowFrameExclusion.CurrentRow,
			'g' => WindowFrameExclusion.Group,
			't' => WindowFrameExclusion.Ties,
			_   => WindowFrameExclusion.NoOthers,
		};
	}

	/// <summary>
	/// One <c>UNION</c>, <c>EXCEPT</c> or <c>INTERSECT</c>, its quantifier, its correspondence where the dialect reads
	/// one, and the operand after it.
	/// </summary>
	public static SetOperation Operation(string word, string? quantifier, CorrespondingClause? corresponding, Query operand)
	{
		var all  = SetQuantifierOf(quantifier) == SetQuantifier.All;
		var kind = (word[0] | 0x20) switch
		{
			'u' => all ? SetOperator.UnionAll : SetOperator.Union,
			'e' => all ? SetOperator.ExceptAll : SetOperator.Except,
			_   => all ? SetOperator.IntersectAll : SetOperator.Intersect,
		};

		return new SetOperation(kind, operand) { Distinct = quantifier is not null && !all, Corresponding = corresponding };
	}

	/// <summary>
	/// An operand and the operations after it, appended to the operations it has: the list is a left fold, so
	/// <c>A INTERSECT B UNION C</c> is one list. An operand in brackets has none outside them, so what is inside is never
	/// added to.
	/// </summary>
	public static Query Combined(Query first, SetOperation[]? rest)
	{
		if (rest is not { Length: > 0 })
			return first;

		if (first.SetOperations.Count == 0)
			return first with { SetOperations = SqlList.Own(rest) };

		var operations = first.SetOperations;

		// Appended, not copied: the fold hands every step the list of the one before (SqlList.Appended).
		foreach (var operation in rest)
			operations = operations.Appended(operation);

		return first with { SetOperations = operations };
	}
}
