using System;

namespace DotGram.QueryLanguage;

/// <summary>
/// Where an exposed field may be named. A field named where it is not allowed is reported exactly as a
/// name the model does not have — the same code, message and position — so an error never tells whether
/// a field exists.
/// </summary>
/// <remarks>
/// <see cref="Filter"/> and <see cref="Sort"/> disclose a value even without <see cref="Select"/>: a
/// comparison against chosen values finds it, and an order shows how values compare. A field nobody may
/// learn is not exposed at all.
/// </remarks>
[Flags]
public enum QueryUse
{
	/// <summary>
	/// In the value a query returns: a column of the last <c>select</c> (<c>*</c> included), or, in a
	/// query with no <c>select</c>, every field with this use.
	/// </summary>
	Select = 1,

	/// <summary>In a value a <c>where</c> tests, directly or through a <c>let</c> or a <c>select</c> column.</summary>
	Filter = 2,

	/// <summary>In a value an <c>order by</c> sorts by, directly or through a <c>let</c> or a <c>select</c> column.</summary>
	Sort = 4,
}

/// <summary>The scalar types of the language. Each is one CLR type; whether a value may be null is the field's.</summary>
public enum QueryValueType
{
	/// <summary><see cref="bool"/>.</summary>
	Bool = 1,

	/// <summary><see cref="int"/>.</summary>
	Int = 2,

	/// <summary><see cref="long"/>.</summary>
	Long = 3,

	/// <summary><see cref="decimal"/>.</summary>
	Decimal = 4,

	/// <summary><see cref="double"/>.</summary>
	Double = 5,

	/// <summary><see cref="string"/>.</summary>
	String = 6,

	/// <summary><see cref="DateTime"/>.</summary>
	Timestamp = 7,

	/// <summary><see cref="DateTimeOffset"/>.</summary>
	TimestampTz = 8,

	/// <summary><see cref="System.Guid"/>.</summary>
	Guid = 9,

	/// <summary>
	/// A type outside the language: a value of it is taken and returned as it is. Such a field is compared with a
	/// value of its own type, sorted, and returned as itself; what the provider makes of it is the provider's.
	/// </summary>
	Other = 10,
}

/// <summary>The shape of a JSON row: an array in column order, or an object keyed by column name.</summary>
public enum QueryJsonFormat
{
	/// <summary><c>[1,"paid"]</c>.</summary>
	Array = 0,

	/// <summary><c>{"id":1,"status":"paid"}</c>.</summary>
	Object = 1,
}

/// <summary>One column of what a query returns.</summary>
public sealed class QueryColumnInfo
{
	internal QueryColumnInfo(string name, QueryValueType type, bool isNullable)
	{
		Name       = name;
		Type       = type;
		IsNullable = isNullable;
	}

	/// <summary>The column's name: its <c>as</c>, or the last part of the name it reads.</summary>
	public string Name { get; }

	/// <summary>The column's type.</summary>
	public QueryValueType Type { get; }

	/// <summary>Whether a value may be null.</summary>
	public bool IsNullable { get; }
}

/// <summary>
/// One thing a query reads when it runs: a field of an entity, or, where <see cref="IsRows"/> is true, the entity's
/// rows themselves.
/// </summary>
public sealed class QueryFieldInfo
{
	/// <summary>The name of the entry for an entity's rows, which no field can have.</summary>
	internal const string RowsName = "*";

	internal QueryFieldInfo(string entity, string name)
	{
		Entity = entity;
		Name   = name;
	}

	/// <summary>The entity's name, as the model declares it.</summary>
	public string Entity { get; }

	/// <summary>The field's name, as the model declares it; <c>*</c> where <see cref="IsRows"/> is true.</summary>
	public string Name { get; }

	/// <summary>
	/// Whether the entry stands for the entity's rows: the result changes where a row is added or removed. It does not
	/// mean every field, as <c>*</c> does in SQL; the fields read are entries of their own.
	/// </summary>
	public bool IsRows => Name == RowsName;
}

/// <summary>One parameter a query text names, with the type the place it stands in gives it.</summary>
public sealed class QueryParameterInfo
{
	internal QueryParameterInfo(string name, QueryValueType type, bool isList, bool isNullable)
	{
		Name       = name;
		Type       = type;
		IsList     = isList;
		IsNullable = isNullable;
	}

	/// <summary>The name without its <c>@</c>, as the text first spells it.</summary>
	public string Name { get; }

	/// <summary>The type of a value, or of each value of a list.</summary>
	public QueryValueType Type { get; }

	/// <summary>Whether the parameter takes a list: <c>x in @values</c>.</summary>
	public bool IsList { get; }

	/// <summary>Whether a value (or an item of a list) may be null.</summary>
	public bool IsNullable { get; }
}
