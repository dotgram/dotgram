using System;
using System.Linq.Expressions;
using System.Reflection;

namespace DotGram.QueryLanguage;

/// <summary>
/// The members a text may call, a closed table: the receiver's type, the name, the arguments, and exactly the CLR
/// member C# would choose for them. A name is looked for here and nowhere else — never by reflection over what
/// the text says.
/// </summary>
static class Members
{
	/// <summary>
	/// One member of the table. <c>Parameters</c> are the types of its arguments, null for a property; <c>Lifted</c>
	/// says whether a null receiver makes a null result, so that the result is declared nullable.
	/// </summary>
	public sealed record Entry(QueryValueType Receiver, string Name, QueryValueType[]? Parameters, QueryValueType Result, bool Lifted)
	{
		/// <summary>The CLR member over a receiver of <paramref name="core"/>.</summary>
		public MemberInfo Member(Type core)
		{
			if (Parameters is null)
				return core.GetProperty(Name)!;

			return core.GetMethod(Name, Parameters.Length == 0 ? Type.EmptyTypes : [typeof(string)])!;
		}
	}

	static readonly Entry[] Table =
	[
		new(QueryValueType.String, "Length",     null,              QueryValueType.Int,     true),
		new(QueryValueType.String, "Contains",   [QueryValueType.String],   QueryValueType.Bool,    false),
		new(QueryValueType.String, "StartsWith", [QueryValueType.String],   QueryValueType.Bool,    false),
		new(QueryValueType.String, "EndsWith",   [QueryValueType.String],   QueryValueType.Bool,    false),
		new(QueryValueType.String, "ToUpper",    [],                QueryValueType.String,  true),
		new(QueryValueType.String, "ToLower",    [],                QueryValueType.String,  true),
		new(QueryValueType.String, "Trim",       [],                QueryValueType.String,  true),
		.. Parts(QueryValueType.Timestamp),
		.. Parts(QueryValueType.TimestampTz),
	];

	static Entry[] Parts(QueryValueType receiver)
	{
		return
		[
			new(receiver, "Year",   null, QueryValueType.Int,       true),
			new(receiver, "Month",  null, QueryValueType.Int,       true),
			new(receiver, "Day",    null, QueryValueType.Int,       true),
			new(receiver, "Hour",   null, QueryValueType.Int,       true),
			new(receiver, "Minute", null, QueryValueType.Int,       true),
			new(receiver, "Second", null, QueryValueType.Int,       true),
			new(receiver, "Date",   null, QueryValueType.Timestamp, true),
		];
	}

	/// <summary>The member of that name, ignoring case as every name of the language does; null where there is none.</summary>
	public static Entry? Find(QueryValueType receiver, string name)
	{
		foreach (var entry in Table)
			if (entry.Receiver == receiver && Names.Comparer.Equals(entry.Name, name))
				return entry;

		return null;
	}
}

/// <summary>The aggregates a <c>select</c> may hold.</summary>
static class Aggregates
{
	static readonly string[] All = ["Count", "Sum", "Avg", "Min", "Max"];

	public static bool Is(string name)
	{
		return Array.Exists(All, a => Names.Comparer.Equals(a, name));
	}

	/// <summary>The aggregate's own spelling, which names its column where the text gives none.</summary>
	public static string Name(string name)
	{
		return Array.Find(All, a => Names.Comparer.Equals(a, name))!;
	}

	public static AggregateKind KindOf(string name, bool star)
	{
		return Name(name) switch
		{
			"Count" => star ? AggregateKind.CountAll : AggregateKind.Count,
			"Sum"   => AggregateKind.Sum,
			"Avg"   => AggregateKind.Average,
			"Min"   => AggregateKind.Min,
			_       => AggregateKind.Max,
		};
	}
}

/// <summary>Whether a type outside the language has an operator, asked of the expression API that will build it.</summary>
static class Operators
{
	public static bool Exist(ExpressionType kind, Type type)
	{
		try
		{
			Expression.MakeBinary(kind, Expression.Parameter(type), Expression.Parameter(type));

			return true;
		}
		catch (InvalidOperationException)
		{
			return false;
		}
	}
}
