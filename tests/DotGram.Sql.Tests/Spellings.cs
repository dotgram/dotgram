using System;
using System.Collections;
using System.Linq;
using System.Reflection;

using DotGram.Sql.Ast;

namespace DotGram.Sql.Tests;

/// <summary>
/// A spelling set anew throughout a tree, as a rewrite would set it, for the tests that ask what a writer does with each.
/// </summary>
static class Spellings
{
	/// <summary>
	/// The tree with <paramref name="property"/> set to <paramref name="value"/> on every node that has it, each node on the
	/// way copied with its clone, as a rewrite would; whether any node had it is <paramref name="found"/>.
	/// </summary>
	public static T With<T>(T tree, PropertyInfo property, object? value, out bool found)
	{
		var any = false;
		var made = (T)Rebuilt(tree!, property, value, ref any);

		found = any;

		return made;
	}

	static object Rebuilt(object node, PropertyInfo property, object? value, ref bool found)
	{
		// A node that is no record, as a name is, holds no spelling to change.
		if (node is ISqlSpan && node.GetType().GetMethod("<Clone>$") is { } clone)
		{
			var copy = clone.Invoke(node, null)!;

			foreach (var held in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
			{
				if (!held.CanWrite || held.GetIndexParameters().Length > 0)
					continue;

				if (held.DeclaringType == property.DeclaringType && held.Name == property.Name)
				{
					found = true;
					held.SetValue(copy, value);

					continue;
				}

				if (held.GetValue(node) is { } inner && inner is not string && (inner is ISqlSpan || inner is IEnumerable))
					held.SetValue(copy, Rebuilt(inner, property, value, ref found));
			}

			return copy;
		}

		if (node.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(SqlList<>))
		{
			var element = type.GetGenericArguments()[0];
			var items   = ((IEnumerable)node).Cast<object?>().ToArray();
			var typed   = Array.CreateInstance(element, items.Length);

			for (var at = 0; at < items.Length; at++)
				typed.SetValue(items[at] is null ? null : Rebuilt(items[at]!, property, value, ref found), at);

			return typeof(SqlList).GetMethod(nameof(SqlList.From))!.MakeGenericMethod(element).Invoke(null, [typed])!;
		}

		return node;
	}
}
