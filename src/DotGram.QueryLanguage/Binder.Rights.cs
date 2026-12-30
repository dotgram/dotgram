using System;
using System.Collections.Generic;

using DotGram.QueryLanguage.Syntax;

namespace DotGram.QueryLanguage;

/// <summary>
/// The rights each field a text names will need where it stands, worked out from the text alone before it is bound:
/// a field in a <c>where</c> needs <see cref="QueryUse.Filter"/>, in an <c>order by</c> <see cref="QueryUse.Sort"/>, in the
/// result <see cref="QueryUse.Select"/>, and in a <c>let</c> or a <c>select</c> column whatever the places that read that
/// column need. The binder checks them where it resolves the field, so a field without its right fails exactly where
/// and as a field the model does not have would — before any error of type the rest of the text might hold.
/// </summary>
/// <remarks>
/// It reads names as the binder does — a <c>let</c> or a column in scope before a field, the alias before a
/// <c>select</c> only — and needs nothing else: a name it cannot place is the binder's to refuse.
/// </remarks>
static class RightsPlan
{
	/// <summary>A <c>let</c> or a <c>select</c> column: the rights the places reading it need, and the columns it reads.</summary>
	sealed class Declared
	{
		public QueryUse                Needs;
		public readonly List<Declared> Reads = [];
	}

	/// <summary>Where a field stands: a place that needs a right of its own, or a column, which needs what its readers need.</summary>
	readonly struct Place(QueryUse right, Declared? column)
	{
		public QueryUse     Right  { get; } = right;
		public Declared? Column { get; } = column;
	}

	/// <summary>
	/// The rights each field occurrence of <paramref name="query"/> needs, by its name in the text; and in
	/// <paramref name="star"/> those each field a <c>*</c> before any <c>select</c> takes needs, by the <c>select</c> and
	/// the field's name. <paramref name="selectable"/> are the names of the entity's fields with Select, which that
	/// <c>*</c> takes. <paramref name="returnsRow"/> is false where the text returns no columns of its own, and so its
	/// row's <c>let</c>s need no Select.
	/// </summary>
	public static Dictionary<NameSyntax, QueryUse> Of(QuerySyntax query, string qualifier, Func<string, bool> isField, IEnumerable<string> selectable, bool returnsRow, out Dictionary<(SelectClause, string), QueryUse> star)
	{
		var stars    = new List<(SelectClause Select, string Field, Declared Column)>();
		var fields   = new List<(NameSyntax Name, Place Place)>();
		var declared = new List<Declared>();
		var scope    = new Dictionary<string, Declared>(Names.Comparer);
		var selected = false;

		List<Declared>? last = null;

		var row = new List<Declared>();

		void Walk(ExprSyntax node, Place place, Declared? into)
		{
			if (!WalkStack.Enough())
			{
				WalkStack.Deeper(node, (place, into), (syntax, at) => Walk(syntax, at.place, at.into));

				return;
			}

			switch (node)
			{
				case NameExpr name:
					// A column named in a column passes on what that one needs; named at a place, it needs the place's right.
					if (scope.TryGetValue(name.Name.Text, out var column))
					{
						if (into is not null)
							into.Reads.Add(column);
						else
							column.Needs |= place.Right;
					}
					else if (!selected && (isField(name.Name.Text) || !Names.Comparer.Equals(name.Name.Text, qualifier)))
						fields.Add((name.Name, place));

					return;

				case MemberExpr { Target: NameExpr } member when Qualified(member, qualifier, selected, scope, isField):
					if (member.Arguments is null)
						fields.Add((member.Name, place));

					return;

				case MemberExpr member:
					Walk(member.Target, place, into);

					foreach (var argument in member.Arguments ?? [])
						Walk(argument, place, into);

					return;

				case CallExpr call:
					foreach (var argument in call.Arguments)
						Walk(argument, place, into);

					return;

				case ParenthesizedExpr parenthesized:
					Walk(parenthesized.Inner, place, into);
					return;

				case UnaryExpr unary:
					Walk(unary.Operand, place, into);
					return;

				case BinaryExpr binary:
					Walk(binary.Left,  place, into);
					Walk(binary.Right, place, into);
					return;

				case LogicalExpr logical:
					foreach (var item in logical.Items)
						Walk(item, place, into);

					return;

				case IsNullExpr isNull:
					Walk(isNull.Operand, place, into);
					return;

				case BetweenExpr between:
					Walk(between.Operand, place, into);
					Walk(between.Low,     place, into);
					Walk(between.High,    place, into);
					return;

				case LikeExpr like:
					Walk(like.Operand, place, into);
					Walk(like.Pattern, place, into);
					return;

				case InExpr @in:
					Walk(@in.Operand, place, into);

					foreach (var item in @in.Items ?? [])
						Walk(item, place, into);

					return;
			}
		}

		Declared Declare(ExprSyntax value)
		{
			var column = new Declared();

			declared.Add(column);
			Walk(value, new Place(0, column), column);

			return column;
		}

		foreach (var clause in query.Clauses)
		{
			switch (clause)
			{
				case WhereClause where:
					Walk(where.Condition, new Place(QueryUse.Filter, null), null);
					break;

				case OrderClause order:
					foreach (var item in order.Items)
						Walk(item.Key, new Place(QueryUse.Sort, null), null);

					break;

				case LetClause let:
				{
					var column = Declare(let.Value);

					if (!scope.ContainsKey(let.Name.Text))
						scope[let.Name.Text] = column;

					row.Add(column);

					break;
				}

				case SelectClause select:
				{
					var columns = new Dictionary<string, Declared>(Names.Comparer);

					last = [];

					var starAt = -1;

					for (var i = 0; i < (select.Items?.Length ?? 1); i++)
					{
						if (select.Items is null || select.Items[i].Value is StarExpr)
						{
							starAt = i;
							break;
						}
					}

					var explicitItems = select.Items ?? [];

					foreach (var item in explicitItems)
					{
						if (item.Value is StarExpr)
							continue;

						var column = Declare(item.Value);

						last.Add(column);

						if ((item.Alias?.Text ?? DefaultName(item.Value, qualifier, selected, scope, isField)) is { } name && !columns.ContainsKey(name))
							columns[name] = column;
					}

					if (starAt >= 0)
					{
						// `*`: the fields with Select before any `select`, each a column whose needs say whether the binder
						// may take it, then the `let`s and columns in scope, each a column reading the one it copies. A name
						// the list gives itself is not taken from the `*`.
						var taken = new Dictionary<string, Declared>(Names.Comparer);

						if (!selected)
						{
							foreach (var field in selectable)
							{
								var column = new Declared();

								declared.Add(column);
								stars.Add((select, field, column));
								taken[field] = column;
							}
						}

						foreach (var previous in scope)
						{
							var copy = new Declared();

							copy.Reads.Add(previous.Value);
							declared.Add(copy);
							taken[previous.Key] = copy;
						}

						// Only a column the list does not replace is returned, so only it needs Select.
						foreach (var pair in taken)
						{
							if (!columns.ContainsKey(pair.Key))
							{
								columns[pair.Key] = pair.Value;
								last.Add(pair.Value);
							}
						}
					}

					scope    = columns;
					selected = true;

					row.Clear();
					break;
				}
			}
		}

		foreach (var column in last ?? [])
			column.Needs |= QueryUse.Select;

		// The row is returned with the `let`s made since the last `select`, as `*` would spread it.
		if (returnsRow)
			foreach (var column in row)
				column.Needs |= QueryUse.Select;

		// A column reads only columns declared before it: from the last back, each passes on what it needs.
		for (var i = declared.Count - 1; i >= 0; i--)
			foreach (var read in declared[i].Reads)
				read.Needs |= declared[i].Needs;

		var needs = new Dictionary<NameSyntax, QueryUse>();

		foreach (var (name, place) in fields)
			needs[name] = place.Column?.Needs ?? place.Right;

		star = [];

		foreach (var (select, field, column) in stars)
			star[(select, field)] = column.Needs;

		return needs;
	}

	/// <summary>Whether <paramref name="member"/> is a field written after the alias, as the binder reads it (<c>Binder.IsQualifier</c>).</summary>
	static bool Qualified(MemberExpr member, string qualifier, bool selected, Dictionary<string, Declared> scope, Func<string, bool> isField)
	{
		if (member.Target is not NameExpr target || selected || !Names.Comparer.Equals(target.Name.Text, qualifier))
			return false;

		var value = scope.ContainsKey(target.Name.Text) || isField(target.Name.Text);

		return !value || member.Arguments is null && isField(member.Name.Text);
	}

	/// <summary>The name a <c>select</c> gives a column the text does not name, as the binder gives it.</summary>
	static string? DefaultName(ExprSyntax value, string qualifier, bool selected, Dictionary<string, Declared> scope, Func<string, bool> isField)
	{
		return value switch
		{
			NameExpr name => name.Name.Text,
			MemberExpr { Target: NameExpr, Arguments: null } member when Qualified(member, qualifier, selected, scope, isField) => member.Name.Text,
			CallExpr call when Aggregates.Is(call.Name.Text) => Aggregates.Name(call.Name.Text),
			_ => null,
		};
	}
}
