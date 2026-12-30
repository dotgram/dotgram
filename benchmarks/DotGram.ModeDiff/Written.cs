using System;
using System.Collections;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace DotGram.ModeDiff;

/// <summary>
/// An accepted value written out, so that two assemblies' values can be compared: an expression tree as it prints,
/// anything else member by member.
/// </summary>
static class Written
{
	const int Longest = 1_000_000;

	public static string Of(object? value)
	{
		var text = new StringBuilder();

		Write(value, text, 0);

		return text.ToString();
	}

	static void Write(object? value, StringBuilder text, int depth)
	{
		if (text.Length > Longest || depth > 200)
			return;

		switch (value)
		{
			case null:
				text.Append("null");
				break;

			case string chars:
				text.Append('"').Append(chars).Append('"');
				break;

			case Expression expression:
				text.Append(expression.ToString());
				break;

			case MemberInfo:
				text.Append(value.ToString());
				break;

			case IEnumerable all:
				text.Append('[');

				foreach (var one in all)
				{
					Write(one, text, depth + 1);
					text.Append(',');
				}

				text.Append(']');
				break;

			default:
				var type = value.GetType();

				if (type.IsPrimitive || type.IsEnum || value is decimal)
				{
					text.Append(value);
					break;
				}

				text.Append(type.Name).Append('{');

				var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
					.Where(static one => one.GetIndexParameters().Length == 0 && one.Name != "EqualityContract")
					.OrderBy(static one => one.Name, StringComparer.Ordinal);

				foreach (var member in members)
				{
					text.Append(member.Name).Append('=');

					// A getter that throws is part of the value read, not a throw of the parser that read it.
					try
					{
						Write(member.GetValue(value), text, depth + 1);
					}
					catch (TargetInvocationException exception)
					{
						text.Append("throws ").Append(exception.InnerException!.GetType().Name);
					}

					text.Append(';');
				}

				text.Append('}');
				break;
		}
	}
}
