using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Sql.Ast;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// The equality a round trip is held to: a node's own, which leaves out how a construct was spelled, and then every
/// property marked <c>[Spelling]</c> in every node of the two trees, so that a writer that prints one spelling for
/// another, or a reading that keeps the wrong one, fails where the nodes' equality alone would pass.
/// </summary>
static class Spellings
{
	/// <summary>Whether the two are equal and hold the same spelling everywhere.</summary>
	public static bool Same(object? one, object? other)
	{
		return Equals(one, other) && Differing(one, other) is null;
	}

	/// <summary>Asserts that the two are equal trees spelled alike, saying where the spelling parts if it does.</summary>
	public static void Equal(object? expected, object? actual, string? message = null)
	{
		Assert.True(Equals(expected, actual), message ?? $"{actual} is not {expected}");

		var differing = Differing(expected, actual);

		Assert.True(differing is null, (message is null ? "" : message + ": ") + differing);
	}

	/// <summary>
	/// The first spelling two equal trees hold differently, as a line to read, or null where they hold the same. The
	/// walk keeps its own stack, as the trees can be deeper than the thread's.
	/// </summary>
	public static string? Differing(object? one, object? other)
	{
		var pending = new Stack<(object? One, object? Other)>();

		pending.Push((one, other));

		while (pending.Count > 0)
		{
			var (left, right) = pending.Pop();

			if (left is null || right is null || left.GetType() != right.GetType())
				continue;

			if (left is ISqlSpan)
			{
				foreach (var (property, spelling) in Properties(left.GetType()))
				{
					var a = property.GetValue(left);
					var b = property.GetValue(right);

					if (spelling)
					{
						if (!Equals(a, b))
							return $"{left.GetType().Name}.{property.Name} is {a} in one and {b} in the other";
					}
					else
					{
						pending.Push((a, b));
					}
				}

				continue;
			}

			if (left is IEnumerable many && left is not string)
			{
				var others = ((IEnumerable)right).Cast<object?>().ToList();
				var at     = 0;

				foreach (var item in many)
				{
					if (at < others.Count)
						pending.Push((item, others[at]));

					at++;
				}
			}
		}

		return null;
	}

	/// <summary>Every property of a node a spelling or a node can be in, and whether it is a spelling.</summary>
	static (PropertyInfo Property, bool Spelling)[] Properties(Type type)
	{
		return Known.GetOrAdd(type, static type =>
		[
			.. from property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			   where property.GetIndexParameters().Length == 0 && property.Name != "Span"
			   let spelling = property.IsDefined(typeof(SpellingAttribute), true)
			   where spelling || Holds(property.PropertyType)
			   select (property, spelling),
		]);
	}

	static bool Holds(Type type)
	{
		type = Nullable.GetUnderlyingType(type) ?? type;

		return type != typeof(string) && (typeof(ISqlSpan).IsAssignableFrom(type) || typeof(IEnumerable).IsAssignableFrom(type) || type == typeof(object));
	}

	static readonly ConcurrentDictionary<Type, (PropertyInfo Property, bool Spelling)[]> Known = new();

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
