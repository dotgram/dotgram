using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace DotGram.QueryLanguage;

// What a built model knows, apart from the context type: the binder reads only this.

/// <summary>One exposed entity: its name, its rows' type, where its rows come from, and its fields in declaration order.</summary>
sealed class ModelEntity(string name, Type type, Delegate source, ModelField[] fields)
{
	public string       Name   { get; } = name;
	public Type         Type   { get; } = type;
	public Delegate     Source { get; } = source;
	public ModelField[] Fields { get; } = fields;

	readonly Dictionary<string, ModelField> _byName = fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

	/// <summary>The field of that name, whatever its uses; null where there is none.</summary>
	public ModelField? Find(string name)
	{
		return _byName.TryGetValue(name, out var field) ? field : null;
	}
}

/// <summary>One exposed field of an entity, under one name: a member of it, or a chain from it.</summary>
sealed class ModelField
{
	public ModelField(string name, LambdaExpression read, QlUse use, int order)
	{
		var member = Last(read);
		var type   = read.ReturnType;

		Name         = name;
		Member       = member;
		Read         = read;
		ReadInMemory = Guarded(read);
		Use          = use;
		Order        = order;

		Value = ScalarType.Of(type);

		// A member read directly says by its annotation whether it may be null; at the end of a chain, a reference
		// on the way may be null, and a method says it on its return value, which is not read here.
		if (!type.IsValueType)
			Value = Value.WithNullable(read.Body is not MemberExpression { Expression: ParameterExpression } || Nullability.MayBeNull(member));
	}

	/// <summary>The member or the method of the last step of a field's chain, under the cast that lifts it to nullable.</summary>
	public static MemberInfo Last(LambdaExpression read)
	{
		var body = read.Body is UnaryExpression lift ? lift.Operand : read.Body;

		return body is MethodCallExpression call ? call.Method : ((MemberExpression)body).Member;
	}

	/// <summary>
	/// <paramref name="read"/> with a test of every step on the way that may be null, giving null for the field where
	/// one is: what LINQ to Objects runs, where reading through null throws. Each step is read once, into a variable
	/// the next step and the test share. A database reads such a chain as a join, null where it finds no row, and is
	/// given the chain as it is.
	/// </summary>
	static LambdaExpression Guarded(LambdaExpression read)
	{
		var body = read.Body;
		var lift = body as UnaryExpression;
		var core = lift is null ? body : lift.Operand;
		var steps = new List<Expression>();

		for (var at = core; at is not null && at != read.Parameters[0]; at = Inner(at))
			steps.Insert(0, at);

		var tests = new bool[steps.Count];
		var any   = false;

		for (var i = 0; i < steps.Count - 1; i++)
		{
			tests[i] = MayBeNull(steps[i].Type) && !(steps[i + 1] is MemberExpression next && IsHasValue(next));
			any     |= tests[i];
		}

		if (!any)
			return read;

		return Expression.Lambda(Build(0, read.Parameters[0]), read.Parameters);

		Expression Build(int index, Expression target)
		{
			var step = Rebase(steps[index], target);

			if (index == steps.Count - 1)
				return lift is null ? step : lift.Update(step);

			if (!tests[index])
				return Build(index + 1, step);

			var variable = Expression.Variable(step.Type);
			var isNull   = Nullable.GetUnderlyingType(step.Type) is not null
				? Expression.Equal(variable, Expression.Constant(null, step.Type))
				: Expression.ReferenceEqual(variable, Expression.Constant(null, step.Type));

			return Expression.Block(
				body.Type,
				[variable],
				Expression.Assign(variable, step),
				Expression.Condition(isNull, Expression.Default(body.Type), Build(index + 1, variable)));
		}

		static Expression Rebase(Expression step, Expression target)
		{
			if (step is MemberExpression member)
				return member.Update(target);

			var call      = (MethodCallExpression)step;
			var arguments = call.Arguments.ToArray();

			arguments[0] = target;

			return call.Update(null, arguments);
		}

		static Expression? Inner(Expression step)
		{
			return step switch
			{
				MemberExpression     member => member.Expression,
				MethodCallExpression call   => call.Arguments[0],
				_                           => null,
			};
		}
	}

	/// <summary>Whether a step may be null: a reference, or a <see cref="Nullable{T}"/>.</summary>
	public static bool MayBeNull(Type type)
	{
		return !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
	}

	/// <summary>
	/// Whether <paramref name="step"/> is <c>HasValue</c> of a <see cref="Nullable{T}"/>: it answers false for a null, so
	/// the nullable it is read on is not one the chain reads through.
	/// </summary>
	public static bool IsHasValue(MemberExpression step)
	{
		return step.Member.Name == nameof(Nullable<int>.HasValue) && step.Member.DeclaringType is { IsGenericType: true } owner && owner.GetGenericTypeDefinition() == typeof(Nullable<>);
	}

	public string     Name   { get; }
	public MemberInfo Member { get; }
	public QlUse      Use    { get; }
	public int        Order  { get; }
	public ScalarType Value  { get; }

	/// <summary>The lambda that reads the field from a row of the entity: a member of it, or a chain from it.</summary>
	public LambdaExpression Read { get; }

	/// <summary><see cref="Read"/> for LINQ to Objects: null where a step on the way is.</summary>
	public LambdaExpression ReadInMemory { get; }
}

/// <summary>
/// The type of a value as the language sees it: one of its types, or <see cref="QlType.Other"/> with the CLR
/// type; whether it may be null; and the CLR type an expression of it has.
/// </summary>
readonly struct ScalarType(QlType type, Type core, bool nullable)
{
	public QlType Type     { get; } = type;
	public Type   Core     { get; } = core;
	public bool   Nullable { get; } = nullable;

	/// <summary>The CLR type of an expression of this value: <c>int?</c> for a nullable int, <c>string</c> for any string.</summary>
	public Type Clr => Nullable && Core.IsValueType ? typeof(System.Nullable<>).MakeGenericType(Core) : Core;

	public bool IsNumeric => Type is QlType.Int or QlType.Long or QlType.Decimal or QlType.Double;

	public ScalarType WithNullable(bool nullable)
	{
		return new ScalarType(Type, Core, nullable);
	}

	public static ScalarType Of(Type clr)
	{
		var underlying = System.Nullable.GetUnderlyingType(clr);
		var core       = underlying ?? clr;
		var nullable   = underlying is not null || !clr.IsValueType;

		return new ScalarType(TypeOf(core), core, nullable);
	}

	public static ScalarType Of(QlType type, bool nullable)
	{
		return new ScalarType(type, ClrOf(type), nullable);
	}

	static QlType TypeOf(Type core)
	{
		if (core == typeof(bool))           return QlType.Bool;
		if (core == typeof(int))            return QlType.Int;
		if (core == typeof(long))           return QlType.Long;
		if (core == typeof(decimal))        return QlType.Decimal;
		if (core == typeof(double))         return QlType.Double;
		if (core == typeof(string))         return QlType.String;
		if (core == typeof(DateTime))       return QlType.Timestamp;
		if (core == typeof(DateTimeOffset)) return QlType.TimestampTz;
		if (core == typeof(Guid))           return QlType.Guid;

		return QlType.Other;
	}

	static Type ClrOf(QlType type)
	{
		return type switch
		{
			QlType.Bool        => typeof(bool),
			QlType.Int         => typeof(int),
			QlType.Long        => typeof(long),
			QlType.Decimal     => typeof(decimal),
			QlType.Double      => typeof(double),
			QlType.String      => typeof(string),
			QlType.Timestamp   => typeof(DateTime),
			QlType.TimestampTz => typeof(DateTimeOffset),
			QlType.Guid        => typeof(Guid),
			_                  => throw new ArgumentOutOfRangeException(nameof(type)),
		};
	}

	/// <summary>The type's name in a message: the language's word, or the CLR type's short name.</summary>
	public string Name => Type switch
	{
		QlType.Bool        => "bool",
		QlType.Int         => "int",
		QlType.Long        => "long",
		QlType.Decimal     => "decimal",
		QlType.Double      => "double",
		QlType.String      => "string",
		QlType.Timestamp   => "timestamp",
		QlType.TimestampTz => "timestamptz",
		QlType.Guid        => "guid",
		_                  => ShortName(Core),
	};

	/// <summary>A CLR type's name without its namespace or assembly, generic arguments by their short names too.</summary>
	public static string ShortName(Type type)
	{
		if (type.IsArray)
			return ShortName(type.GetElementType()!) + "[]";

		if (!type.IsGenericType)
			return type.Name;

		var name = type.Name;
		var tick = name.IndexOf('`');

		return (tick < 0 ? name : name.Substring(0, tick)) + "<" + string.Join(", ", type.GetGenericArguments().Select(ShortName)) + ">";
	}
}

/// <summary>
/// Whether a member of a reference type may be null, as the host's nullable annotations say. The compiler writes
/// them as attributes it declares in each assembly, so they are read by name, the same way on every framework: the
/// member's own <c>NullableAttribute</c>, else the <c>NullableContextAttribute</c> of the nearest type around it.
/// A member without annotations, or one they leave oblivious, may be null.
/// </summary>
static class Nullability
{
	const string NullableAttribute        = "System.Runtime.CompilerServices.NullableAttribute";
	const string NullableContextAttribute = "System.Runtime.CompilerServices.NullableContextAttribute";

	/// <summary>The annotation that says a value is never null.</summary>
	const byte NotNull = 1;

	public static bool MayBeNull(MemberInfo member)
	{
		if (Flag(member, NullableAttribute) is { } own)
			return own != NotNull;

		for (var type = member.DeclaringType; type is not null; type = type.DeclaringType)
			if (Flag(type, NullableContextAttribute) is { } context)
				return context != NotNull;

		return true;
	}

	/// <summary>The annotation of the value itself: the attribute's byte, or the first of its bytes, which is the outer type's.</summary>
	static byte? Flag(MemberInfo member, string attribute)
	{
		foreach (var data in member.GetCustomAttributesData())
		{
			if (data.AttributeType.FullName != attribute || data.ConstructorArguments.Count != 1)
				continue;

			var argument = data.ConstructorArguments[0];

			if (argument.Value is byte flag)
				return flag;

			if (argument.Value is System.Collections.Generic.IReadOnlyCollection<CustomAttributeTypedArgument> { Count: > 0 } flags && flags.First().Value is byte first)
				return first;
		}

		return null;
	}
}

/// <summary>What a name of the language may be.</summary>
static class Names
{
	/// <summary>Names are compared as the language compares them: ignoring case, culture-free.</summary>
	public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

	/// <summary>Whether <paramref name="name"/> is one of the three words a name may never be.</summary>
	public static bool IsReserved(string name)
	{
		return Comparer.Equals(name, "null") || Comparer.Equals(name, "true") || Comparer.Equals(name, "false");
	}

	/// <summary>Throws where a declared name could not be written in a text.</summary>
	public static void Check(string name, string what)
	{
		if (!IsName(name))
			throw new ArgumentException($"`{name}` is not a name a query can write: a {what} is named with letters, digits and underscores, not starting with a digit. Give it a name.");

		if (IsReserved(name))
			throw new ArgumentException($"`{name}` is a word of the language and cannot name a {what}: give it another name.");
	}

	static bool IsName(string name)
	{
		if (name.Length == 0 || !(Letter(name[0]) || name[0] == '_'))
			return false;

		foreach (var c in name)
			if (!(Letter(c) || c is >= '0' and <= '9' || c == '_'))
				return false;

		return true;
	}

	static bool Letter(char c)
	{
		return c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
	}
}
