using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace DotGram.ExpressionLanguage;

// Where a lambda is made, which is where the runtime binds its delegate.
//
// The runtime binds a delegate by walking the types of its signature, in native code, a frame a level
// of nesting: `(x, (x, (x, …)))` returns a tuple nested as deep as the text, `default(List<List<…>>)`
// a list as deep, and even a flat tuple of twenty thousand elements is nearly three thousand
// `ValueTuple`s one inside the next. A walk of ours checks its stack as it goes; that one cannot be
// checked, so its need is measured before it starts and it runs on a stack that has it.
//
// Compiling walks every type the tree holds the same way, those of the body's inner nodes too, and is
// left where it is called: measuring those needs a walk of the whole tree, and handing every compile
// of a text longer than a line to another thread cost it about a tenth of a millisecond.

public static partial class ExpressionParser
{
	/// <summary>
	/// The stack asked for a level of a type's nesting: binding a delegate was measured at about a hundred bytes a level
	/// on Linux, where frames are narrower than on Windows.
	/// </summary>
	const int NestingLevel = 1024;

	/// <summary>The nesting run where it is, inside the margin a stack check leaves.</summary>
	const int ShallowNesting = 64;

	/// <summary>
	/// A lambda of the delegate type given, or of the one its parameters and body make where none is, made on a stack
	/// with room for binding it.
	/// </summary>
	/// <remarks>
	/// The text the lambda was read from is given where it is known: a type the text built nests no deeper than the text is
	/// long, and the host's own types are taken to nest no deeper than a short text, so for a short one nothing is
	/// measured. Asking a type for its generic arguments copies them out, which would cost a short reading a twentieth of
	/// its time.
	/// </remarks>
	[RequiresUnreferencedCode(Trimming)]
	[RequiresDynamicCode(Aot)]
	internal static LambdaExpression Lambda(Type? delegateType, Expression body, IReadOnlyList<ParameterExpression> parameters, string? text)
	{
		if (!WalkStack.Enough())
			return Carried(delegateType, body, parameters, Nesting(delegateType, body, parameters));

		var nesting = text is { Length: <= ShallowNesting } ? text.Length : Nesting(delegateType, body, parameters);

		return nesting <= ShallowNesting ? Made(delegateType, body, parameters) : Carried(delegateType, body, parameters, nesting);
	}

	/// <summary>The lambda, made on a stack with room for types nested <paramref name="nesting"/> deep, and a megabyte over.</summary>
	[RequiresUnreferencedCode(Trimming)]
	[RequiresDynamicCode(Aot)]
	static LambdaExpression Carried(Type? delegateType, Expression body, IReadOnlyList<ParameterExpression> parameters, int nesting)
	{
		return WalkStack.Deeper(
			(delegateType, body, parameters),
			static state => Made(state.delegateType, state.body, state.parameters),
			(nesting + 1L) * NestingLevel + 1024 * 1024);
	}


	/// <summary>The lambda itself.</summary>
	[RequiresUnreferencedCode(Trimming)]
	[RequiresDynamicCode(Aot)]
	static LambdaExpression Made(Type? delegateType, Expression body, IReadOnlyList<ParameterExpression> parameters)
	{
		return delegateType is null ? Expression.Lambda(body, parameters) : Expression.Lambda(delegateType, body, parameters);
	}

	/// <summary>How deep the types of a lambda's signature nest: one inside another as generic arguments, elements or references.</summary>
	static int Nesting(Type? delegateType, Expression body, IReadOnlyList<ParameterExpression> parameters)
	{
		var deepest = Nesting(body.Type);

		for (var at = 0; at < parameters.Count; at++)
			deepest = Math.Max(deepest, Nesting(parameters[at].Type));

		return delegateType is null ? deepest : Math.Max(deepest, Nesting(delegateType));
	}

	/// <summary>How deep one type nests: counted where it is small, measured where it is not.</summary>
	static int Nesting(Type type)
	{
		if (!type.HasElementType && !type.IsGenericType)
			return 0;

		var visits = ShallowNesting;

		return Shallow(type, 0, ref visits) is var counted and >= 0 ? counted : Measured(type);
	}

	/// <summary>
	/// The nesting of a type no deeper than <see cref="ShallowNesting"/> that holds no more types than that, or -1 for
	/// one past either: the types of nearly every lambda, counted with no more recursion than that and nothing allocated.
	/// </summary>
	static int Shallow(Type type, int level, ref int visits)
	{
		if (!WalkStack.Enough())
			return -1;

		if (--visits < 0 || level > ShallowNesting)
			return -1;

		if (type.HasElementType)
			return Shallow(type.GetElementType()!, level + 1, ref visits) is var element and >= 0 ? element + 1 : -1;

		if (!type.IsGenericType)
			return 0;

		var deepest = 0;

		foreach (var argument in type.GetGenericArguments())
		{
			var inner = Shallow(argument, level + 1, ref visits);

			if (inner < 0)
				return -1;

			deepest = Math.Max(deepest, inner + 1);
		}

		return deepest;
	}

	/// <summary>The nesting of any type, without recursion, since the nest is as deep as the text, and once a type, since a nest may hold one type in many places.</summary>
	static int Measured(Type type)
	{
		var known   = new Dictionary<Type, int>();
		var pending = new Stack<(Type Type, Type[]? Inner)>();

		pending.Push((type, null));

		while (pending.Count > 0)
		{
			var (one, inner) = pending.Pop();

			if (inner is not null)
			{
				var deepest = -1;

				foreach (var each in inner)
					deepest = Math.Max(deepest, known[each]);

				known[one] = deepest + 1;

				continue;
			}

			if (known.ContainsKey(one))
				continue;

			inner = one.HasElementType ? [one.GetElementType()!] : one.IsGenericType ? one.GetGenericArguments() : [];

			pending.Push((one, inner));

			foreach (var each in inner)
			{
				if (!known.ContainsKey(each))
					pending.Push((each, null));
			}
		}

		return known[type];
	}
}
