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

	/// <summary>
	/// The flags of a default a parser sets where its dialect's reference names one: <c>SortItem.DirectionOmitted</c> stands
	/// beside <c>SortItem.Direction</c>, and so on. A flag a construct had before (<c>FetchOrientation.KindOmitted</c>,
	/// <c>SampleClause.MethodOmitted</c>) stands beside a value that is never null, and is not among them.
	/// </summary>
	static readonly string[] ImpliedFlags =
	[
		"SortItem.DirectionOmitted", "IndexElement.DirectionOmitted", "Select.QuantifierOmitted", "WindowFrame.ExclusionOmitted",
		"ReferencesSpecification.MatchOmitted", "ReferencesSpecification.OnUpdateOmitted", "ReferencesSpecification.OnDeleteOmitted",
		"ConstraintCharacteristics.EnforcedOmitted", "Trim.SpecificationOmitted", "JsonObject.NullsOmitted", "JsonArray.NullsOmitted",
		"JsonObjectAggregate.NullsOmitted", "JsonArrayAggregate.NullsOmitted", "Limit.CountOmitted", "DateTime.TimeZoneOmitted",
		"CreateView.CheckOptionOmitted", "DeclareLocalTemporaryTable.OnCommitOmitted", "CreateCertificate.ActiveForBeginDialogOmitted",
		"Commit.ChainOmitted", "Rollback.ChainOmitted", "CursorProperties.HoldabilityOmitted", "ParameterDefinition.ModeOmitted",
		"AsQuery.DataOmitted", "TruncateTable.BehaviorOmitted", "TruncateTable.IdentityOmitted", "SetParameter.ScopeOmitted",
		"SetTimeZone.ScopeOmitted", "SetRole.ScopeOmitted", "SetSessionAuthorization.ScopeOmitted", "DropTable.BehaviorOmitted",
		"DropView.BehaviorOmitted", "DropSchema.BehaviorOmitted", "DropSequence.BehaviorOmitted", "DropType.BehaviorOmitted",
		"DropRoutine.BehaviorOmitted", "DropTrigger.BehaviorOmitted", "DropCollation.BehaviorOmitted", "DropDomain.BehaviorOmitted",
		"DropObject.BehaviorOmitted",
	];

	/// <summary>
	/// The tree as a reading that sets no implied default would give it: wherever a flag of <see cref="ImpliedFlags"/> is
	/// set, the value beside it is null and the flag is not set. A tree built by hand leaves such a value null, and the
	/// text written from it reads back as the default left out; this is the reading the tree was built to be.
	/// Two places read otherwise without the default: <c>WITH CHECK OPTION</c> with no level is
	/// <see cref="CheckOption.Unqualified"/>, not null, and the characteristics PostgreSQL gives a foreign key or a
	/// CHECK written with none only to hold its ENFORCED are null again once that is cleared.
	/// </summary>
	public static T WithoutImpliedDefaults<T>(T tree)
	{
		return (T)Cleared(tree!);
	}

	static object Cleared(object node)
	{
		if (node is ISqlSpan && node.GetType().GetMethod("<Clone>$") is { } clone)
		{
			var type = node.GetType();
			var copy = clone.Invoke(node, null)!;

			foreach (var held in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
			{
				if (!held.CanWrite || held.GetIndexParameters().Length > 0)
					continue;

				if (held.GetValue(node) is { } inner && inner is not string && (inner is ISqlSpan || inner is IEnumerable))
					held.SetValue(copy, Cleared(inner));
			}

			foreach (var flag in ImpliedFlags)
			{
				var dot = flag.IndexOf('.');

				if (type.Name != flag[..dot] || type.GetProperty(flag[(dot + 1)..]) is not { } omitted || !(bool)omitted.GetValue(copy)!)
					continue;

				omitted.SetValue(copy, false);
				type.GetProperty(omitted.Name[..^"Omitted".Length])!.SetValue(copy, copy is Statement.CreateView ? CheckOption.Unqualified : null);
			}

			if (node is ConstraintCharacteristics { EnforcedOmitted: true, Timing: null, Deferrable: null })
				return null!;

			return copy;
		}

		if (node.GetType() is { IsGenericType: true } listType && listType.GetGenericTypeDefinition() == typeof(SqlList<>))
		{
			var element = listType.GetGenericArguments()[0];
			var items   = ((IEnumerable)node).Cast<object?>().ToArray();
			var typed   = Array.CreateInstance(element, items.Length);

			for (var at = 0; at < items.Length; at++)
				typed.SetValue(items[at] is null ? null : Cleared(items[at]!), at);

			return typeof(SqlList).GetMethod(nameof(SqlList.From))!.MakeGenericMethod(element).Invoke(null, [typed])!;
		}

		return node;
	}
}
