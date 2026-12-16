using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace DotGram.QueryLanguage;

/// <summary>
/// Declares what a query text may name — the entities, the fields of each and where each field may be
/// used — and is built once into an immutable <see cref="QlModel{TContext}"/>. Not thread-safe.
/// </summary>
/// <typeparam name="TContext">
/// What the host hands every query: its connection, and whatever the entities' sources read from it, such as
/// the tenant of the request.
/// </typeparam>
public sealed class QlModelBuilder<TContext>
{
	/// <summary>Starts an empty model.</summary>
	public QlModelBuilder()
	{
	}

	readonly List<EntityDeclaration>  _entities = [];
	readonly Dictionary<Type, Delegate> _formats  = [];

	Expression<Func<string?, string?, bool>>? _like;

	/// <summary>
	/// Exposes the rows of the context member <paramref name="source"/> names, <c>db =&gt; db.Orders</c>,
	/// under that member's name, <c>Orders</c>.
	/// </summary>
	/// <param name="source">A lambda whose body is a member of its parameter and nothing else.</param>
	/// <exception cref="ArgumentException">
	/// The body is anything else — a filter, a call: an entity whose rows are chosen by an expression is
	/// given its name with <see cref="Entity{T}(string, Func{TContext, IQueryable{T}})"/>.
	/// </exception>
	public QlEntityBuilder<TContext, T> Entity<T>(Expression<Func<TContext, IQueryable<T>>> source)
	{
		if (source is null)
			throw new ArgumentNullException(nameof(source));

		var body = source.Body;

		while (body is UnaryExpression { NodeType: ExpressionType.Convert } convert)
			body = convert.Operand;

		if (body is not MemberExpression { Expression: ParameterExpression parameter } member || parameter != source.Parameters[0])
			throw new ArgumentException($"The source `{source}` is not a member of the context: give the entity a name.", nameof(source));

		return Add(member.Member.Name, source.Compile());
	}

	/// <summary>
	/// Exposes the rows <paramref name="source"/> returns under <paramref name="name"/>. The source is called for
	/// every query with the query's context, and is where the rows a request may see are chosen:
	/// <c>db =&gt; db.Orders.Where(o =&gt; o.TenantId == db.TenantId)</c>.
	/// </summary>
	public QlEntityBuilder<TContext, T> Entity<T>(string name, Func<TContext, IQueryable<T>> source)
	{
		if (name is null)
			throw new ArgumentNullException(nameof(name));

		if (source is null)
			throw new ArgumentNullException(nameof(source));

		return Add(name, source);
	}

	QlEntityBuilder<TContext, T> Add<T>(string name, Func<TContext, IQueryable<T>> source)
	{
		var entity = new EntityDeclaration(name, typeof(T), context => source(context));

		_entities.Add(entity);

		return new QlEntityBuilder<TContext, T>(this, entity);
	}

	/// <summary>
	/// How a value of <typeparamref name="T"/>, or of <c>T?</c>, is printed in JSON: as the string
	/// <paramref name="format"/> returns, ahead of the built-in formats. <see cref="QlModel{TContext}.QueryData"/>
	/// is not affected and returns the value itself.
	/// </summary>
	/// <param name="format">
	/// Called from the provider's reading of rows, for parallel queries at once: it must be pure and
	/// thread-safe. It is never handed null; a null it returns prints as JSON <c>null</c>.
	/// </param>
	/// <exception cref="ArgumentException">
	/// <typeparamref name="T"/> is <see cref="Nullable{T}"/> (declare the underlying type), <see cref="string"/>,
	/// <see cref="object"/>, an interface or an abstract type, or already has a format. A format applies to
	/// members of exactly its type.
	/// </exception>
	public QlModelBuilder<TContext> Format<T>(Func<T, string?> format)
	{
		if (format is null)
			throw new ArgumentNullException(nameof(format));

		var type = typeof(T);

		if (Nullable.GetUnderlyingType(type) is { } underlying)
			throw new ArgumentException($"A format is declared for `{underlying.Name}`, and applies to `{underlying.Name}?` too.", nameof(format));

		if (type == typeof(string))
			throw new ArgumentException("Strings print as themselves: a format is no place to change what a field holds.", nameof(format));

		if (type == typeof(object) || type.IsInterface || type.IsAbstract)
			throw new ArgumentException($"A format applies to members of exactly its type, and `{type.Name}` is not the type of a member.", nameof(format));

		if (_formats.ContainsKey(type))
			throw new ArgumentException($"`{type.Name}` already has a format.", nameof(format));

		_formats.Add(type, format);

		return this;
	}

	/// <summary>
	/// Declares what <c>x like p</c> means: the body of <paramref name="like"/> with its two parameters replaced by
	/// the two strings — the provider's own LIKE, <c>(s, p) =&gt; Sql.Like(s, p, '\\')</c> for linq2db,
	/// <c>(s, p) =&gt; EF.Functions.Like(s, p, "\\")</c> for EF Core. The language reads nothing in the pattern: its
	/// wildcards, its escape, case and collation are the provider's and the database's. <c>x not like p</c> is the
	/// body under <see cref="Expression.Not(Expression)"/>. A model without it refuses <c>like</c>.
	/// </summary>
	/// <remarks>
	/// A pattern's wildcards are live wherever it comes from, a parameter too. To find text a user typed, as text,
	/// the query says <c>x.Contains(@q)</c>, whose value the provider escapes; <c>like</c> is for a pattern written as one.
	/// </remarks>
	/// <exception cref="ArgumentException">The model already has one.</exception>
	public QlModelBuilder<TContext> Like(Expression<Func<string?, string?, bool>> like)
	{
		if (like is null)
			throw new ArgumentNullException(nameof(like));

		if (_like is not null)
			throw new ArgumentException("The model already says what `like` means.", nameof(like));

		_like = like;

		return this;
	}

	/// <summary>Freezes the declarations into a model.</summary>
	/// <param name="options">The bounds of every query; <see cref="QlOptions.Default"/> when null.</param>
	/// <exception cref="ArgumentException">
	/// A name that is not a name of the language, two names that differ only in case, or a bound that is not
	/// positive.
	/// </exception>
	public QlModel<TContext> Build(QlOptions? options = null)
	{
		options ??= QlOptions.Default;

		Check(options);

		var entities = new Dictionary<string, ModelEntity>(StringComparer.OrdinalIgnoreCase);

		foreach (var declaration in _entities)
		{
			Names.Check(declaration.Name, "entity");

			if (entities.TryGetValue(declaration.Name, out var other))
				throw new ArgumentException($"The entities `{other.Name}` and `{declaration.Name}` have one name.");

			var fields = new Dictionary<string, ModelField>(StringComparer.OrdinalIgnoreCase);

			foreach (var field in declaration.Fields)
			{
				Names.Check(field.Name, $"field of `{declaration.Name}`");

				if (fields.TryGetValue(field.Name, out var twin))
				{
					throw new ArgumentException(twin.Name == field.Name
						? $"`{declaration.Name}` has two fields named `{field.Name}` ({twin.Member.Name} and {field.Member.Name}): give one of them another name."
						: $"`{declaration.Name}` has the fields `{twin.Name}` ({twin.Member.Name}) and `{field.Name}` ({field.Member.Name}): their names differ only in case.");
				}

				fields.Add(field.Name, field);
			}

			entities.Add(declaration.Name, new ModelEntity(declaration.Name, declaration.Type, declaration.Source, [.. declaration.Fields]));
		}

		return new QlModel<TContext>(entities, new Dictionary<Type, Delegate>(_formats), _like, options);
	}

	static void Check(QlOptions options)
	{
		Positive(options.MaxTextLength,         nameof(options.MaxTextLength));
		Positive(options.MaxSyntaxDepth,        nameof(options.MaxSyntaxDepth));
		Positive(options.MaxNodes,              nameof(options.MaxNodes));
		Positive(options.MaxTreeDepth,          nameof(options.MaxTreeDepth));
		Positive(options.MaxArithmeticOperands, nameof(options.MaxArithmeticOperands));
		Positive(options.MaxInList,             nameof(options.MaxInList));
		Positive(options.MaxColumns,            nameof(options.MaxColumns));
		Positive(options.MaxStringLength,       nameof(options.MaxStringLength));
		Positive(options.MaxParameterBytes,     nameof(options.MaxParameterBytes));

		if (options.MaxRows is { } rows)
			Positive(rows, nameof(options.MaxRows));

		if (options.MaxSkip < 0)
			throw new ArgumentException($"{nameof(options.MaxSkip)} is negative.", nameof(options));
	}

	static void Positive(int value, string name)
	{
		if (value <= 0)
			throw new ArgumentException($"{name} is not positive.", "options");
	}

	internal sealed class EntityDeclaration(string name, Type type, Func<TContext, IQueryable> source)
	{
		public string                       Name   { get; } = name;
		public Type                         Type   { get; } = type;
		public Func<TContext, IQueryable>   Source { get; } = source;
		public List<ModelField>             Fields { get; } = [];
	}
}

/// <summary>Declares the fields of one entity. Not thread-safe.</summary>
public sealed class QlEntityBuilder<TContext, T>
{
	internal QlEntityBuilder(QlModelBuilder<TContext> model, QlModelBuilder<TContext>.EntityDeclaration entity)
	{
		_model  = model;
		_entity = entity;
	}

	readonly QlModelBuilder<TContext>                   _model;
	readonly QlModelBuilder<TContext>.EntityDeclaration _entity;

	// RS0026 asks that no two overloads both take optional parameters, so that adding one later cannot make a
	// call ambiguous. These two are the designed pair and differ by a leading required string, which no call
	// to the other can bind to; `use` is optional in both on purpose, so that a field reads the same either way.
#pragma warning disable RS0026

	/// <summary>Exposes a member of <typeparamref name="T"/> under the member's own name.</summary>
	/// <param name="member">
	/// <para>
	/// A lambda whose body reads a property or a field of its parameter, <c>o =&gt; o.Total</c>, or a chain of such reads
	/// and calls of static or extension methods from it: <c>o =&gt; o.Customer.Name</c> through a navigation,
	/// <c>n =&gt; n.Value(5).Number</c> through an association method. A method's other arguments are constants or
	/// values the lambda captured, or such a value converted to the parameter's type; a captured value is read once, here, and the field keeps it. The provider is given
	/// the chain as it is: linq2db reads an association as one join, shared by every place the query names the field,
	/// and as a join it gives a row once for each row it finds — an association that may find two repeats the row.
	/// LINQ to Objects reads the chain as written, null where a step on the way is.
	/// </para>
	/// <para>
	/// The value's type is a value type (one of the language's, an enum, <c>DateOnly</c>, a NodaTime value),
	/// <see cref="string"/> or a <see cref="byte"/> array. Any other reference type — a navigation to another entity, a
	/// collection — throws <see cref="ArgumentException"/>: a field is one value, and such a member would be returned
	/// whole. Every reference step on the way is treated as possibly null, whatever its annotation, and a value type
	/// reached through one becomes nullable: where the reference finds no row the field is null, not the type's default.
	/// <c>HasValue</c> of a nullable on the way stays a <see cref="bool"/>. A cast of the whole chain to the nullable of its own type,
	/// <c>n =&gt; (int?)n.Value(5).Count</c>, says the same and is accepted; a cast to any other type is not.
	/// </para>
	/// <para>
	/// The field takes the name of the last member; a chain that ends in a method call has none to take and throws:
	/// name it with <see cref="Column{TValue}(string, Expression{Func{T, TValue}}, QlUse?)"/>.
	/// </para>
	/// </param>
	/// <param name="use">
	/// Where the field may be named; null is <see cref="QlUse.Select"/> | <see cref="QlUse.Filter"/> |
	/// <see cref="QlUse.Sort"/>, and will never mean more.
	/// </param>
	public QlEntityBuilder<TContext, T> Column<TValue>(Expression<Func<T, TValue>> member, QlUse? use = null)
	{
		var read = Read(member);
		var last = ModelField.Last(read);

		if (last is MethodInfo)
			throw new ArgumentException($"`{member}` ends in a call of `{last.Name}`, which names no member: give the field a name.", nameof(member));

		return Add(last.Name, read, use);
	}

	/// <summary>
	/// Exposes a member of <typeparamref name="T"/> as the field <paramref name="name"/>. One member may be
	/// exposed under two names, each with its own uses: an old name kept beside a new one.
	/// </summary>
	/// <inheritdoc cref="Column{TValue}(Expression{Func{T, TValue}}, QlUse?)"/>
	public QlEntityBuilder<TContext, T> Column<TValue>(string name, Expression<Func<T, TValue>> member, QlUse? use = null)
	{
		if (name is null)
			throw new ArgumentNullException(nameof(name));

		return Add(name, Read(member), use);
	}

#pragma warning restore RS0026

	/// <summary>Continues with the next entity, as <see cref="QlModelBuilder{TContext}.Entity{T}(Expression{Func{TContext, IQueryable{T}}})"/>.</summary>
	public QlEntityBuilder<TContext, T2> Entity<T2>(Expression<Func<TContext, IQueryable<T2>>> source)
	{
		return _model.Entity(source);
	}

	/// <summary>Continues with the next entity, as <see cref="QlModelBuilder{TContext}.Entity{T}(string, Func{TContext, IQueryable{T}})"/>.</summary>
	public QlEntityBuilder<TContext, T2> Entity<T2>(string name, Func<TContext, IQueryable<T2>> source)
	{
		return _model.Entity(name, source);
	}

	QlEntityBuilder<TContext, T> Add(string name, LambdaExpression member, QlUse? use)
	{
		var uses = use ?? QlUse.Select | QlUse.Filter | QlUse.Sort;

		if (uses == 0 || (uses & ~(QlUse.Select | QlUse.Filter | QlUse.Sort)) != 0)
			throw new ArgumentException($"`{uses}` is not a use of a field: give Select, Filter or Sort, or leave it out.", nameof(use));

		_entity.Fields.Add(new ModelField(name, member, uses, _entity.Fields.Count));

		return this;
	}

	static LambdaExpression Read<TValue>(Expression<Func<T, TValue>> member)
	{
		if (member is null)
			throw new ArgumentNullException(nameof(member));

		var parameter = member.Parameters[0];
		var body      = member.Body;
		var lifted    = false;

		// `(int?)n.Value(5).Count`: the nullable of the chain's own type, which the chain is lifted to anyway where it
		// may find no row. The compiler writes the same cast over a value that is nullable already.
		if (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
			&& System.Nullable.GetUnderlyingType(convert.Type) is { } underlying
			&& (underlying == convert.Operand.Type || convert.Type == convert.Operand.Type))
		{
			body   = convert.Operand;
			lifted = true;
		}

		if (body != parameter && Chain(body, parameter, member, out var throughNull) is { } chain)
		{
			var type = chain.Type;

			// A field is one value. A navigation to another entity or a collection would reach the result whole,
			// every member of it, under the one right the field has.
			if (!type.IsValueType && type != typeof(string) && type != typeof(byte[]))
				throw new ArgumentException($"`{member}` is a `{ScalarType.ShortName(type)}`: a field is a value, a string or a byte array, not another entity or a collection. Expose the members of it the text may name.", nameof(member));

			// A value read through a reference that may be null is null where the reference is: a database reads the
			// chain as a join, and a row it does not find would otherwise read as the type's default, 0 or false.
			if ((throughNull || lifted) && type.IsValueType && System.Nullable.GetUnderlyingType(type) is null)
				chain = Expression.Convert(chain, typeof(Nullable<>).MakeGenericType(type));

			return Expression.Lambda(chain, parameter);
		}

		throw new ArgumentException($"`{member}` does not read a member of `{typeof(T).Name}`: a field is a property or a field of the entity, or a chain of them and of static methods from it, read as it is.", nameof(member));
	}

	/// <summary>
	/// The chain from <paramref name="parameter"/> to <paramref name="at"/>, each captured argument replaced by its value,
	/// or null where a step is not a member read, a static method called on the chain, or an argument that depends on
	/// the row. <paramref name="throughNull"/> says whether a step on the way may be null.
	/// </summary>
	static Expression? Chain(Expression at, ParameterExpression parameter, LambdaExpression member, out bool throughNull)
	{
		throughNull = false;

		if (at == parameter)
			return at;

		Expression? inner;

		switch (at)
		{
			case MemberExpression { Expression: { } target, Member: PropertyInfo { CanRead: true, GetMethod.IsStatic: false } or FieldInfo { IsStatic: false } } step:
			{
				inner = Chain(target, parameter, member, out throughNull);

				if (inner is null)
					return null;

				// HasValue of a nullable says false for a null, which a database reads the same: it reads through nothing.
				throughNull |= MayBeNull(inner, parameter) && !ModelField.IsHasValue(step);

				return step.Update(inner);
			}

			case MethodCallExpression { Object: null, Arguments.Count: > 0 } call:
			{
				inner = Chain(call.Arguments[0], parameter, member, out throughNull);

				if (inner is null)
					return null;

				throughNull |= MayBeNull(inner, parameter);

				var arguments = new Expression[call.Arguments.Count];

				arguments[0] = inner;

				for (var i = 1; i < arguments.Length; i++)
				{
					// The model is built once and serves every query: the field keeps the value it was declared with, not
					// whatever the captured variable holds when a query runs. A constant also lets the provider see that
					// two fields read the same association and join it once.
					if (!Captured(call.Arguments[i], out var value))
						throw new ArgumentException($"`{member}`: argument {i + 1} of the call of `{call.Method.Name}` is neither a constant nor a captured value, and a field is declared once for every row.", nameof(member));

					arguments[i] = Expression.Constant(value, call.Arguments[i].Type);
				}

				return call.Update(null, arguments);
			}

			default:
				return null;
		}

		static bool MayBeNull(Expression step, ParameterExpression parameter)
		{
			return step != parameter && ModelField.MayBeNull(step.Type);
		}
	}

	/// <summary>A constant, or a field or a property read from one or from a static member: what a lambda captured, read now.</summary>
	static bool Captured(Expression argument, out object? value)
	{
		switch (argument)
		{
			case ConstantExpression constant:
			{
				value = constant.Value;

				return true;
			}

			// What the compiler writes where a captured value is passed to a parameter of another type: int to long,
			// an enum to its int.
			case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Method: null } convert when Captured(convert.Operand, out var operand):
			{
				var closed = convert.Update(Expression.Constant(operand, convert.Operand.Type));

				try
				{
					value = Expression.Lambda<Func<object?>>(Expression.Convert(closed, typeof(object))).Compile(preferInterpretation: true)();
				}
				catch (Exception exception) when (exception is OverflowException or InvalidCastException)
				{
					throw new ArgumentException($"A captured value `{operand}` does not convert to `{convert.Type.Name}`.", exception);
				}

				return true;
			}

			case MemberExpression { Member: FieldInfo or PropertyInfo { CanRead: true } } read:
			{
				object? owner = null;

				if (read.Expression is not null && (!Captured(read.Expression, out owner) || owner is null))
					break;

				try
				{
					value = read.Member is FieldInfo field ? field.GetValue(owner) : ((PropertyInfo)read.Member).GetValue(owner);
				}
				catch (TargetInvocationException exception) when (exception.InnerException is { } inner)
				{
					// Reflection wraps what a getter throws; the caller is told what the getter said.
					throw new ArgumentException($"Reading `{read.Member.Name}` of a captured value failed: {inner.Message}", inner);
				}

				return true;
			}
		}

		value = null;

		return false;
	}
}
