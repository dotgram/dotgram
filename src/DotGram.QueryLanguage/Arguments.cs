using System;
using System.Collections.Generic;

using DotGram.Grammar;

namespace DotGram.QueryLanguage;

/// <summary>
/// The values passed with a text, checked against what the text needs before anything is built: each present, of a
/// type that fits, within its bounds; all of them within <see cref="QueryOptions.MaxParameterBytes"/>; every <c>skip</c>
/// zero or more, and all of them together within <see cref="QueryOptions.MaxSkip"/>.
/// </summary>
static class Arguments
{
	/// <summary>The values in parameter order, each converted to its parameter's type; a list as the list of its items.</summary>
	public static object?[] Bind(BoundQuery query, IReadOnlyDictionary<string, object?>? given, QueryOptions options)
	{
		var values = new object?[query.Parameters.Length];
		var bytes  = 0L;

		foreach (var parameter in query.Parameters)
		{
			if (!TryFind(given, parameter, out var value))
				throw Error(QueryErrorCode.Parameter, $"`@{RefusalText.Quoted(parameter.Name)}` has no value.", parameter);

			var type = parameter.Type!.Value;

			if (parameter.IsList)
			{
				var items = value is null ? null : Coercion.Items(value, options.MaxInList) ?? throw Error(QueryErrorCode.Parameter, $"`@{RefusalText.Quoted(parameter.Name)}` takes a list of {type.Name}.", parameter);

				if (items is null)
					throw Error(QueryErrorCode.Parameter, $"`@{RefusalText.Quoted(parameter.Name)}` takes a list of {type.Name}, and is null.", parameter);

				if (items.Count > options.MaxInList)
					throw Error(QueryErrorCode.Limit, $"`@{RefusalText.Quoted(parameter.Name)}` has more than {options.MaxInList} values; at most {options.MaxInList} are taken.", parameter);

				for (var i = 0; i < items.Count; i++)
				{
					items[i] = One(parameter, type, items[i], options);
					bytes   += Coercion.Bytes(items[i]);
				}

				values[parameter.Index] = items;
			}
			else
			{
				values[parameter.Index] = One(parameter, type, value, options);
				bytes                  += Coercion.Bytes(values[parameter.Index]);
			}

			if (bytes > options.MaxParameterBytes)
				throw Error(QueryErrorCode.Limit, $"The values are larger than {options.MaxParameterBytes} bytes.", parameter);
		}

		Pages(query, values, options);

		return values;
	}

	/// <summary>
	/// The value of <paramref name="parameter"/>, its name matched as the text's names are, ignoring case. A host's
	/// dictionary may tell `p` from `P`; the text cannot, so two values under names that differ only in case are one
	/// name given twice, and refused, rather than one of them chosen by how the dictionary compares.
	/// </summary>
	static bool TryFind(IReadOnlyDictionary<string, object?>? given, Parameter parameter, out object? value)
	{
		value = null;

		if (given is null)
			return false;

		string? found = null;

		foreach (var pair in given)
		{
			if (!Names.Comparer.Equals(pair.Key, parameter.Name))
				continue;

			if (found is not null)
				throw Error(QueryErrorCode.Parameter, $"`@{RefusalText.Quoted(parameter.Name)}` is given twice, as `{RefusalText.Quoted(found)}` and as `{RefusalText.Quoted(pair.Key)}`: names ignore case.", parameter);

			found = pair.Key;
			value = pair.Value;
		}

		return found is not null;
	}

	static object? One(Parameter parameter, ScalarType type, object? value, QueryOptions options)
	{
		if (value is null)
		{
			if (!parameter.Nullable || parameter.IsCount)
				throw Error(QueryErrorCode.Parameter, $"`@{RefusalText.Quoted(parameter.Name)}` may not be null here.", parameter);

			return null;
		}

		if (!Coercion.TryConvert(value, type, out var converted))
			throw Error(QueryErrorCode.Parameter, $"`@{RefusalText.Quoted(parameter.Name)}` is {(type.Type == QueryValueType.Other ? "a value of type " + type.Name : "a " + type.Name)} here, and a `{ScalarType.ShortName(value.GetType())}` is not converted to it implicitly: convert it before passing it.", parameter);

		if (converted is string text && text.Length > options.MaxStringLength)
			throw Error(QueryErrorCode.Limit, $"`@{RefusalText.Quoted(parameter.Name)}` is longer than {options.MaxStringLength} characters.", parameter);

		if (parameter.IsCount && converted is < 0)
			throw Error(QueryErrorCode.Parameter, $"`@{RefusalText.Quoted(parameter.Name)}` is a count of rows: zero or more.", parameter);

		return converted;
	}

	/// <summary>Every <c>skip</c> together, saturating rather than wrapping, within <see cref="QueryOptions.MaxSkip"/>.</summary>
	static void Pages(BoundQuery query, object?[] values, QueryOptions options)
	{
		var skipped = 0L;

		foreach (var clause in query.Clauses)
		{
			if (clause is not BoundPage { Skip: true } page)
				continue;

			var count = page.Count switch
			{
				BoundLiteral literal     => (int)literal.Value!,
				BoundParameter parameter => (int)values[parameter.Parameter.Index]!,
				_                        => 0,
			};

			skipped = Math.Min(skipped + count, long.MaxValue / 2);

			if (skipped > options.MaxSkip)
				throw new QueryException(QueryErrorCode.Limit, $"The query skips more than {options.MaxSkip} rows.", page.Position);
		}
	}

	static QueryException Error(QueryErrorCode code, string message, Parameter parameter)
	{
		return new QueryException(code, message, parameter.Position);
	}
}
