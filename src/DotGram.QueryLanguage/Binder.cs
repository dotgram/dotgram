using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;

using DotGram.Grammar;
using DotGram.QueryLanguage.Syntax;

namespace DotGram.QueryLanguage;

/// <summary>
/// Resolves a text against the model. A name is a field of the entity, a <c>let</c> or a column of the last
/// <c>select</c>, and nothing else; a field is used only where its rights allow, and where they do not it is
/// reported exactly as a name that is not there.
/// </summary>
sealed partial class Binder
{
	Binder(ModelEntity entity, LambdaExpression? like, QueryOptions options, bool rows)
	{
		_entity  = entity;
		_like    = like;
		_options = options;
		_rows    = rows;
		_shape   = new Shape(ShapeKind.Entity, []);
	}

	readonly ModelEntity                    _entity;
	readonly LambdaExpression?              _like;
	readonly QueryOptions                      _options;

	/// <summary>Whether the text is a filter of the entity's own rows, which returns no columns of its own.</summary>
	readonly bool _rows;

	readonly Dictionary<string, Parameter>  _parameters = new(Names.Comparer);
	readonly List<Parameter>                _order      = [];
	readonly List<Column>                   _declared   = [];

	/// <summary>The name the entity's fields may be written after: the alias, or the entity's own name.</summary>
	string _qualifier = "";

	/// <summary>The row the next clause reads.</summary>
	Shape _shape;

	/// <summary>Where the last <c>select</c> stands, and so whether the entity's fields are still in scope.</summary>
	int? _selectAt;

	/// <summary>Binds <paramref name="query"/> to its entity in <paramref name="entities"/>, held to <paramref name="options"/>.</summary>
	/// <param name="query">The text as read.</param>
	/// <param name="entities">The model's entities by name.</param>
	/// <param name="like">The host's LIKE, <c>(s, p) =&gt; …</c>; null where the model declares none and <c>like</c> is refused.</param>
	/// <param name="options">The bounds of the query.</param>
	/// <param name="rows">
	/// Whether the text is a filter whose result is the entity's own rows, which the caller orders, pages and projects:
	/// an <c>order by</c>, a <c>skip</c>, a <c>take</c> or a <c>select</c> is refused before anything else, and the text
	/// returns no columns, so a <c>let</c> needs only what the <c>where</c>s that read it need, and the entity's fields with
	/// Select are neither required nor counted against <see cref="QueryOptions.MaxColumns"/>.
	/// </param>
	public static BoundQuery Bind(QuerySyntax query, IReadOnlyDictionary<string, ModelEntity> entities, LambdaExpression? like, QueryOptions options, bool rows)
	{
		if (rows)
		{
			foreach (var clause in query.Clauses)
			{
				var refused = clause switch
				{
					OrderClause               => "The caller orders the rows: `order by` is not taken here.",
					PageClause { Skip: true } => "The caller pages the rows: `skip` is not taken here.",
					PageClause                => "The caller pages the rows: `take` is not taken here.",
					SelectClause              => "The rows are the entity's own: `select` is not taken here.",
					_                         => null,
				};

				if (refused is not null)
					throw new QueryException(QueryErrorCode.Syntax, refused, clause.Position);
			}
		}

		if (!entities.TryGetValue(query.Root.Text, out var entity))
			throw new QueryException(QueryErrorCode.UnknownName, $"Unknown entity `{RefusalText.Quoted(query.Root.Text)}`.", query.Root.Position);

		return new Binder(entity, like, options, rows).BindQuery(query);
	}

	static QueryException Error(QueryErrorCode code, string message, int position)
	{
		return new QueryException(code, message, position);
	}

	BoundQuery BindQuery(QuerySyntax query)
	{
		_qualifier = query.Alias?.Text ?? _entity.Name;
		_needs     = RightsPlan.Of(query, _qualifier, name => _entity.Find(name) is not null, _entity.Fields.Where(f => (f.Use & QueryUse.Select) != 0).Select(f => f.Name), !_rows, out _star);

		var clauses = new List<BoundClause>();
		var nodes   = 1L;

		foreach (var clause in query.Clauses)
		{
			clauses.Add(BindClause(clause));

			// The size of the text with each name counted as what it names, at every use: a chain of `let`s that
			// each name the one before twice is small to write and doubles at every step once the names are replaced.
			nodes += clause.Size;

			if (Saturated(nodes + _expansion) > _options.MaxNodes)
				throw Error(QueryErrorCode.Limit, $"The query has more than {_options.MaxNodes} parts, counting each name at every use as what it names.", clause.Position);
		}

		CheckSkips(query.Clauses);

		var (output, names) = Output(query);

		foreach (var value in output)
			Use(value, QueryUse.Select);

		var warnings = _declared
			.Where(c => !c.Used)
			.OrderBy(c => c.Position)
			.Select(c => new QueryWarning(QueryWarningCode.UnusedName, $"`{RefusalText.Quoted(c.Name)}` is never used.", c.Position))
			.ToArray();

		foreach (var parameter in _order)
			if (parameter.Type is null)
				throw Error(QueryErrorCode.Type, $"The type of `@{RefusalText.Quoted(parameter.Name)}` is not known: compare it with a field.", parameter.Position);

		return new BoundQuery(_entity, query.Root, [.. clauses], _shape, output, names, [.. _order], warnings);
	}

	/// <summary>
	/// The columns a row returns: the row as the last clause that made one leaves it, as <c>select *</c> would give it — the
	/// columns of the last <c>select</c>, or the entity's fields with <see cref="QueryUse.Select"/>, and the <c>let</c>s after it.
	/// None where the text is a filter of the entity's rows, which returns the rows themselves.
	/// </summary>
	(BoundExpr[] Output, string[] Names) Output(QuerySyntax query)
	{
		if (_rows)
			return ([], []);

		var output = new List<BoundExpr>();
		var names  = new List<string>();

		if (_selectAt is null)
		{
			var fields = _entity.Fields.Where(f => (f.Use & QueryUse.Select) != 0 && !_shape.Columns.Any(c => Names.Comparer.Equals(c.Name, f.Name))).ToArray();

			if (fields.Length + _shape.Columns.Length == 0)
				throw Error(QueryErrorCode.Type, $"`{_entity.Name}` has no fields to return.", query.Root.Position);

			if (fields.Length + _shape.Columns.Length > _options.MaxColumns)
				throw Error(QueryErrorCode.Limit, $"`{_entity.Name}` has more than {_options.MaxColumns} fields to return: list them in `select`.", query.Root.Position);

			foreach (var field in fields)
			{
				output.Add(new BoundField(field, field.Name, query.Root.Position, null));
				names.Add(field.Name);
			}
		}

		foreach (var column in _shape.Columns)
		{
			output.Add(new BoundColumn(column, column.Position));
			names.Add(column.Name);
		}

		return ([.. output], [.. names]);
	}

	/// <summary>What naming columns has added to the size of the text so far: each use of a name, its column's size less one.</summary>
	long _expansion;

	static long Saturated(long value)
	{
		return Math.Min(value, int.MaxValue);
	}

	BoundClause BindClause(ClauseSyntax clause)
	{
		switch (clause)
		{
			case WhereClause where:
			{
				var condition = BindValue(where.Condition, null);

				if (condition.Type.Type != QueryValueType.Bool)
					throw Error(QueryErrorCode.Type, $"`where` takes a condition, and this is a {condition.Type.Name}.", where.Condition.Position);

				Use(condition, QueryUse.Filter);

				return new BoundWhere(_shape, condition, where.Position);
			}

			case LetClause let:
				return BindLet(let);

			case OrderClause order:
			{
				var keys = new BoundOrderKey[order.Items.Length];

				for (var i = 0; i < keys.Length; i++)
				{
					var item = order.Items[i];
					var key  = BindValue(item.Key, null);

					Use(key, QueryUse.Sort);

					keys[i] = new BoundOrderKey(key, item.Descending, item.NullsFirst);
				}

				return new BoundOrder(_shape, keys, order.Position);
			}

			case SelectClause select:
				return BindSelect(select);

			case PageClause page:
				return new BoundPage(_shape, page.Skip, BindCount(page), page.Position);

			default:
				throw new InvalidOperationException(clause.GetType().Name);
		}
	}

	BoundClause BindLet(LetClause let)
	{
		var name = let.Name.Text;

		if (Find(name) is { } existing)
			throw Error(QueryErrorCode.Syntax, $"`{RefusalText.Quoted(existing.Name)}` is already a name here: call the `let` something else.", let.Name.Position);

		var mark   = _expansion;
		var value  = BindValue(let.Value, null);
		var column = new Column(name, let.Name.Position, value) { Expanded = Saturated(let.Value.Size + _expansion - mark) };
		var before = _shape;

		CheckSlots([.. before.Columns, column], let.Name.Position);

		_declared.Add(column);
		_shape = new Shape(before.Kind == ShapeKind.Scalars ? ShapeKind.Scalars : ShapeKind.EntityRow, [.. before.Columns, column]);

		return new BoundLet(before, _shape, column, let.Position);
	}

	BoundClause BindSelect(SelectClause select)
	{
		var before = _shape;
		var items  = select.Items ?? [new SelectItemSyntax(new StarExpr(select.Position), null)];
		var names  = new HashSet<string>(Names.Comparer);
		var slots  = new List<Column>?[items.Length];
		var star   = -1;
		var spread = new HashSet<Column>();

		for (var i = 0; i < items.Length; i++)
		{
			if (items[i].Value is not StarExpr)
				continue;

			if (star >= 0)
				throw Error(QueryErrorCode.Syntax, "`*` stands once in a `select`.", items[i].Value.Position);

			star = i;
		}

		var aggregates = items.Count(i => i.Value is CallExpr call && Aggregates.Is(call.Name.Text));

		if (aggregates > 0 && star >= 0)
			throw Error(QueryErrorCode.Type, "`*` is not aggregated: with an aggregate, every column of a `select` is one (group by comes later).", items[star].Value.Position);

		if (aggregates > 0 && aggregates < items.Length)
		{
			var plain = items.First(i => !(i.Value is CallExpr call && Aggregates.Is(call.Name.Text)));

			throw Error(QueryErrorCode.Type, $"`{Describe(plain.Value)}` is not aggregated: with an aggregate, every column of a `select` is one (group by comes later).", plain.Value.Position);
		}

		for (var i = 0; i < items.Length; i++)
		{
			var item = items[i];

			if (i == star)
				continue;

			var mark  = _expansion;
			var value = aggregates > 0 ? BindAggregate((CallExpr)item.Value) : BindValue(item.Value, null);
			var name  = item.Alias?.Text ?? DefaultName(item.Value);

			if (name is null)
				throw Error(QueryErrorCode.Syntax, $"Name this column: `{Describe(item.Value)} as x`.", Start(item.Value));

			if (!names.Add(name))
				throw Error(QueryErrorCode.Syntax, $"`{RefusalText.Quoted(name)}` names two columns of this `select`: rename one with `as`.", item.Alias?.Position ?? Start(item.Value));

			slots[i] = [new Column(name, item.Alias?.Position ?? Start(item.Value), value) { Expanded = Saturated(item.Value.Size + _expansion - mark) }];
		}

		if (star >= 0)
		{
			// `*`: the columns of the row as it stands, the projection of the last clause that made one — the fields
			// with Select before any `select`, then the `let`s and the columns of the last `select`. A name a column
			// of the list already has is left out here: the column written stays where it is written.
			var at       = items[star].Value.Position;
			var expanded = new List<Column>();

			if (_selectAt is null)
			{
				// A field the rest of the text uses without its right is left out, so that naming it later fails as a
				// name the `*` never gave: as a field the model does not have would.
				foreach (var field in _entity.Fields)
					if ((field.Use & QueryUse.Select) != 0 && (!_star.TryGetValue((select, field.Name), out var needs) || (field.Use & needs) == needs))
						expanded.Add(new Column(field.Name, at, new BoundField(field, field.Name, at, null)));
			}

			foreach (var column in _shape.Columns)
			{
				// A `let` of a field's name hides the field, as everywhere else.
				expanded.RemoveAll(c => Names.Comparer.Equals(c.Name, column.Name));
				expanded.Add(new Column(column.Name, at, new BoundColumn(column, at)) { Expanded = column.Expanded });
			}

			expanded.RemoveAll(c => names.Contains(c.Name));

			foreach (var column in expanded)
			{
				names.Add(column.Name);

				if (column.Value is BoundColumn)
					_expansion = Saturated(_expansion + column.Expanded);
			}

			if (expanded.Count == 0 && items.Length == 1)
				throw Error(QueryErrorCode.Type, $"`{_entity.Name}` has no fields to return.", at);

			slots[star] = expanded;
			spread.UnionWith(expanded);

			if (slots.Sum(s => s?.Count ?? 0) > _options.MaxColumns)
				throw Error(QueryErrorCode.Limit, $"`*` names more than {_options.MaxColumns} columns: list them.", at);
		}

		var columns = slots.SelectMany(s => s ?? []).ToList();

		CheckSlots(columns, select.Position);

		// A column `*` spread is a copy of one declared already, which is what warns where nothing reads it.
		foreach (var column in columns)
			if (!spread.Contains(column))
				_declared.Add(column);

		_selectAt     = select.Position;
		_shape        = new Shape(ShapeKind.Scalars, [.. columns]);

		return new BoundSelect(before, _shape, select.Items is not null && select.Items.Length > 0 && select.Items[0].Value is CallExpr first && Aggregates.Is(first.Name.Text), select.Position);
	}

	/// <summary>A column named by what it reads: a name, or a field after the alias. Anything else is given its name.</summary>
	string? DefaultName(ExprSyntax value)
	{
		return value switch
		{
			NameExpr name                                                                  => name.Name.Text,
			MemberExpr { Target: NameExpr, Arguments: null } member when IsQualifier(member) => member.Name.Text,
			CallExpr call when Aggregates.Is(call.Name.Text)                               => Aggregates.Name(call.Name.Text),
			_                                                                              => null,
		};
	}

	/// <summary>Where an expression starts in the text: its first operand's start, where its own position is its operator's.</summary>
	static int Start(ExprSyntax value)
	{
		if (!WalkStack.Enough())
			return WalkStack.Deeper(value, static state => Start(state));

		return value switch
		{
			BinaryExpr binary     => Start(binary.Left),
			MemberExpr member     => Start(member.Target),
			LogicalExpr logical   => Start(logical.Items[0]),
			IsNullExpr isNull     => Start(isNull.Operand),
			InExpr @in            => Start(@in.Operand),
			BetweenExpr between   => Start(between.Operand),
			LikeExpr like         => Start(like.Operand),
			_                     => value.Position,
		};
	}

	/// <summary>The text of a short expression, for a message; a long one is shortened.</summary>
	static string Describe(ExprSyntax value)
	{
		return RefusalText.Quoted(value switch
		{
			NameExpr name                                  => name.Name.Text,
			MemberExpr { Target: NameExpr target } member  => target.Name.Text + "." + member.Name.Text + (member.Arguments is null ? "" : "(…)"),
			CallExpr call                                  => call.Name.Text + "(…)",
			_                                              => "…",
		});
	}

	/// <summary>A row holds at most so many values of one kind: the carriers have that many slots of each.</summary>
	void CheckSlots(IEnumerable<Column> columns, int position)
	{
		var full = columns.GroupBy(c => Slots.KindOf(c.Type)).FirstOrDefault(g => g.Count() > Slots.PerKind);

		if (full is not null)
			throw Error(QueryErrorCode.Limit, $"More than {Slots.PerKind} values of one type are in a row here.", position);
	}

	BoundExpr BindCount(PageClause page)
	{
		var word = page.Skip ? "skip" : "take";

		switch (page.Count)
		{
			case LiteralExpr literal:
			{
				// A whole number however written, `2.0` and `2e0` as `2`, as a number takes an int field's type.
				if (Numbers.Convert(literal.Text, QueryValueType.Int) is int count)
					return new BoundLiteral(count, ScalarType.Of(QueryValueType.Int, false), literal.Position);

				if (!Numbers.IsWhole(literal.Text))
					throw Error(QueryErrorCode.Type, $"`{word}` takes a whole number of rows, and `{RefusalText.Quoted(literal.Text)}` is not one.", literal.Position);

				throw Error(QueryErrorCode.Limit, $"`{word}` takes a count up to {int.MaxValue}.", literal.Position);
			}

			case ParameterExpr parameter:
			{
				var bound = Parameter(parameter, ScalarType.Of(QueryValueType.Int, false), nullable: false);

				bound.Parameter.IsCount = true;

				return bound;
			}

			default:
				throw new InvalidOperationException();
		}
	}

	/// <summary>The skips the text writes, counted now against <see cref="QueryOptions.MaxSkip"/>; with a parameter's the call counts them again.</summary>
	void CheckSkips(ClauseSyntax[] clauses)
	{
		var skipped = 0L;

		foreach (var clause in clauses)
		{
			if (clause is PageClause { Skip: true, Count: LiteralExpr literal } page)
			{
				skipped += (int)Numbers.Convert(literal.Text, QueryValueType.Int)!;

				if (skipped > _options.MaxSkip)
					throw Error(QueryErrorCode.Limit, $"The query skips more than {_options.MaxSkip} rows.", page.Position);
			}
		}
	}

	// ── Names ───────────────────────────────────────────────────────────────

	/// <summary>A <c>let</c> or a column in scope by that name.</summary>
	Column? Find(string name)
	{
		var columns = _shape.Columns;

		for (var i = columns.Length - 1; i >= 0; i--)
			if (Names.Comparer.Equals(columns[i].Name, name))
				return columns[i];

		return null;
	}

	/// <summary>
	/// Whether <paramref name="member"/> is a field written after the alias, by SQL's rule. A name written alone is a
	/// value first — a <c>let</c>, a column or a field — and the alias only where it is none of them; <c>alias.x</c> is
	/// the field <c>x</c> where <c>x</c> is a field, and otherwise a member of the value the alias also names, if it
	/// names one. Before any <c>select</c> only: after it the fields are out of scope.
	/// </summary>
	bool IsQualifier(MemberExpr member)
	{
		if (member.Target is not NameExpr target || _selectAt is not null || !Names.Comparer.Equals(target.Name.Text, _qualifier))
			return false;

		var value = Find(target.Name.Text) is not null || _entity.Find(target.Name.Text) is not null;

		return !value || member.Arguments is null && _entity.Find(member.Name.Text) is not null;
	}

	BoundExpr ResolveName(NameSyntax name)
	{
		if (Find(name.Text) is { } column)
		{
			_expansion = Saturated(_expansion + column.Expanded - 1);

			return new BoundColumn(column, name.Position);
		}

		if (_selectAt is { } at)
			throw Error(QueryErrorCode.UnknownName, $"`{RefusalText.Quoted(name.Text)}` is not in the `select` at {at}.", name.Position);

		if (_entity.Find(name.Text) is { } field)
		{
			if (Allowed(field, name))
				return new BoundField(field, name.Text, name.Position, null);
		}
		else if (Names.Comparer.Equals(name.Text, _qualifier))
		{
			throw Error(QueryErrorCode.Type, $"`{RefusalText.Quoted(name.Text)}` is the entity: use one of its fields, `{RefusalText.Quoted(name.Text)}.name`.", name.Position);
		}

		throw Unknown(name.Text, name.Position, null);
	}

	/// <summary>The rights each field the text names needs where it stands, known before anything is bound.</summary>
	Dictionary<NameSyntax, QueryUse> _needs = [];

	/// <summary>The rights each field a <c>*</c> before any <c>select</c> takes will need, by that <c>select</c> and the field.</summary>
	Dictionary<(SelectClause, string), QueryUse> _star = [];

	/// <summary>
	/// Whether <paramref name="field"/> has every right the text needs of it at <paramref name="name"/>. Asked where
	/// the field is resolved, so that a field without its right fails there, as a field the model lacks would.
	/// </summary>
	bool Allowed(ModelField field, NameSyntax name)
	{
		return !_needs.TryGetValue(name, out var needs) || (field.Use & needs) == needs;
	}

	/// <summary>
	/// The error for a name that is not there — and, word for word and at the same place, for a field used where
	/// its rights do not reach, so that the error never tells which.
	/// </summary>
	QueryException Unknown(string name, int position, string? qualifier)
	{
		return qualifier is null
			? Error(QueryErrorCode.UnknownName, $"Unknown name `{RefusalText.Quoted(name)}`.", position)
			: Error(QueryErrorCode.UnknownName, $"`{RefusalText.Quoted(qualifier)}` has no field `{RefusalText.Quoted(name)}`.", position);
	}

	/// <summary>Checks that every field <paramref name="value"/> reads may be used for <paramref name="right"/>, and marks the columns it reads used.</summary>
	void Use(BoundExpr value, QueryUse right)
	{
		if (!WalkStack.Enough())
		{
			WalkStack.Deeper(this, (value, right), static (binder, state) => binder.Use(state.value, state.right));

			return;
		}

		switch (value)
		{
			case BoundField field:
				if ((field.Field.Use & right) == 0)
					throw Unknown(field.Written, field.Position, field.Qualifier);

				return;

			case BoundColumn column:
				column.Column.Used = true;

				if ((column.Column.Checked & right) != right)
				{
					column.Column.Checked |= right;

					Use(column.Column.Value, right);
				}

				return;

			case BoundParameter { Parameter.IsList: true }:
				return;
		}

		foreach (var child in Reads.Children(value))
			Use(child, right);
	}

	// ── Parameters ──────────────────────────────────────────────────────────

	/// <summary>A parameter where a value of <paramref name="type"/> stands; one name stands where one type does, every time.</summary>
	BoundParameter Parameter(ParameterExpr syntax, ScalarType type, bool nullable, bool list = false)
	{
		if (!_parameters.TryGetValue(syntax.Name, out var parameter))
		{
			parameter = new Parameter(syntax.Name, syntax.Position, _order.Count);

			_parameters.Add(syntax.Name, parameter);
			_order.Add(parameter);
		}

		if (parameter.Type is { } known)
		{
			if (known.Type != type.Type || known.Core != type.Core || parameter.IsList != list)
				throw Error(QueryErrorCode.Type, $"`@{RefusalText.Quoted(syntax.Name)}` stands for {Kind(known, parameter.IsList)} and for {Kind(type, list)}.", syntax.Position);
		}
		else
		{
			parameter.Type   = type.WithNullable(false);
			parameter.IsList = list;
		}

		parameter.Nullable &= nullable;

		// A value that may be null is typed as one where it stands, whatever the other side is: `id == @p` with a null
		// compares as C# compares an `int` with an `int?` that is null, false, rather than failing to read the null.
		return new BoundParameter(parameter, type.WithNullable(nullable), syntax.Position);

		static string Kind(ScalarType type, bool list)
		{
			return list ? $"a list of {type.Name}" : $"a {type.Name}";
		}
	}
}
