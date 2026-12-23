using System;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace DotGram.ExpressionLanguage;

// Which conversion C# makes without being asked, and nothing that applies one.
//
// `System.Linq.Expressions` builds every conversion there is and decides none of them:
// `Expression.Add` over an `int` and a `double` is refused rather than widened, and
// `Expression.Convert` takes a widening, a boxing, a nullable and a user-defined
// `op_Implicit` alike. So the deciding is written here, from the C# specification, and
// every conversion it chooses is built by `Expression.Convert`.
//
// This is the classification alone. The factories that ask it — `Converted`, `Assigned`,
// `Against`, the operators and their promotion — stand beside the grammar that names
// them, because what they build is this API's business and this file's is not.

public static partial class ExpressionParser
{
	/// <summary>The implicit conversion C# makes from that value to that type, or null where it makes none.</summary>
	/// <remarks>
	/// An expression and not only a type, because two of C#'s conversions are about the value:
	/// the literal <c>null</c> converts to anything that can be null, and a constant converts
	/// to a narrower type it fits in — `byte b = 1` is an <c>int</c> that fits, and a
	/// literal 0 is any enum. A constant is converted by making the constant it becomes, so
	/// `1 + x` over a <c>double</c> reads the literal 1.0 rather than a conversion of 1.
	/// </remarks>
	static Expression? Implicitly(Expression value, Type to)
	{
		var from = value.Type;

		// A switch whose arms meet in no type of their own is what this conversion is FOR: `to`
		// is the target C# would have typed it by, and every arm converts to it or the switch
		// converts to nothing. A `new(…)` with its type left out is the other such value. Asked
		// before anything else, since the type such a value answers with, `object`, is no type
		// of its own: converted to `object`, it is built as one.
		if (value is Targetless targetless)
			return targetless.Builds(to) ? targetless.Built(to) : null;

		// A lambda not yet built is built for the delegate it is converted to, where it fits one:
		// what a variable of a delegate type is declared with, `Func<int, int> f = y => y + x;`,
		// and what is assigned to one. A call builds the lambdas it is handed where it is chosen;
		// a declaration and an assignment say what delegate is wanted through here. Whether the
		// lambda fits is asked of `Converts`, so the two cannot answer differently. Asked before
		// the types are compared, because the type such a lambda answers with is `Delegate`,
		// which is no type of its own; converted to `Delegate` itself, which names no parameters,
		// it stays as it is, as it did.
		if (value is Unbuilt lambda && Unbuilt.Taken(to) is not null)
			return !to.ContainsGenericParameters && Converts(value, to) ? lambda.Built(to) : null;

		if (from == to)
			return value;

		// An interpolated string converts to what formats it later as well as being a string.
		if (Formattable(value, to) is { } formattable)
			return formattable;

		if (ReferenceEquals(value, Null))
			return CanBeNull(to) ? Expression.Constant(null, to) : null;

		if (value is ConstantExpression { Value: { } constant })
		{
			if (Narrowed(constant, to) is { } narrowed)
				return Expression.Constant(narrowed, to);

			if (IsNumeric(from) && IsNumeric(Underlying(to)) && Standard(from, to))
				return Expression.Constant(Changed(constant, Underlying(to)), to);
		}

		if (Standard(from, to))
			return Expression.Convert(value, to);

		return UserDefined(from, to) is { } method ? Through(value, method, to) : null;
	}

	/// <summary>Whether <see cref="Implicitly"/> would find a conversion, asked without building one.</summary>
	/// <remarks>
	/// The question overload resolution and promotion ask of every candidate and every
	/// argument, most of them to be turned down — so it is answered without the nodes that
	/// only the chosen one needs.
	/// </remarks>
	static bool Converts(Expression value, Type to)
	{
		var from = value.Type;

		// The same question about a switch with no natural type, asked without building it: it
		// goes where every one of its arms goes, which is what lets one overload take it and
		// another be left out. A `new(…)` with its type left out goes anywhere.
		if (value is Targetless targetless)
			return targetless.Builds(to);

		if (from == to)
			return true;

		if ((to == typeof(FormattableString) || to == typeof(IFormattable)) && Interpolations.TryGetValue(value, out _))
			return true;

		if (ReferenceEquals(value, Null))
			return CanBeNull(to);

		if (value is Unbuilt lambda)
			return Takes(lambda, to);

		if (value is ConstantExpression { Value: { } constant } && Narrowed(constant, to) is not null)
			return true;

		return Converts(from, to);
	}

	/// <summary>Whether a lambda not yet built converts to that type.</summary>
	/// <remarks>
	/// <para>
	/// It goes to a delegate that takes as many parameters as it was written with, and gives back
	/// something its body can be: `s => s.Length` is no `Func&lt;string, bool&gt;`, which is what
	/// leaves that one of a pair of overloads out, as C# leaves it out. The body is built for those
	/// parameter types to be asked, once and kept. A delegate still open over a type argument is
	/// asked its arity alone — the inference has more to settle first — and one that gives nothing
	/// takes any body.
	/// </para>
	/// <para>
	/// The body may be another such lambda, as deep as the text nests them, so this checks the stack.
	/// </para>
	/// </remarks>
	static bool Takes(Unbuilt lambda, Type to)
	{
		if (!WalkStack.Enough())
			return WalkStack.Deeper((lambda, to), static state => Takes(state.lambda, state.to));

		return Unbuilt.Taken(to) is { } types && types.Length == lambda.Arity &&
			(Array.Exists(types, static one => one.ContainsGenericParameters) ||
				Unbuilt.Returned(to) is not { } returned ||
				returned == typeof(void) ||
				returned.ContainsGenericParameters ||
				Converts(lambda.Built(types).Body, returned));
	}

	/// <summary>Whether C# converts one type to another unasked, an operator the author wrote included.</summary>
	/// <remarks>
	/// What the form above falls back to once the value itself has had its say, and what
	/// <see cref="BetterTarget"/> asks of two candidate parameter types. It has to count a
	/// conversion of the author's own: §12.6.4.6 weighs one beside the conversions the
	/// language has, and `Money` beats `decimal` where `Money` is what declares the operator
	/// between them — asked of the C# compiler itself, which is what chooses there.
	/// </remarks>
	static bool Converts(Type from, Type to)
	{
		return Standard(from, to) || UserDefined(from, to) is not null;
	}

	/// <summary>
	/// A standard implicit conversion between two types: identity, numeric widening,
	/// nullable, reference and boxing — everything C# converts without an operator.
	/// </summary>
	static bool Standard(Type from, Type to)
	{
		if (from == to)
			return true;

		if (Nullable.GetUnderlyingType(to) is { } target)
		{
			var source = Underlying(from);

			return source == target || Widens(source, target);
		}

		if (Nullable.GetUnderlyingType(from) is null && Widens(from, to))
			return true;

		return !to.IsValueType && to.IsAssignableFrom(from);
	}

	/// <summary>C#'s implicit numeric conversions, which only ever widen.</summary>
	static bool Widens(Type from, Type to)
	{
		if (from.IsEnum || to.IsEnum)
			return false;

		return (Type.GetTypeCode(from), Type.GetTypeCode(to)) switch
		{
			(TypeCode.SByte,
			 TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or
			 TypeCode.Single or TypeCode.Double or TypeCode.Decimal)                     => true,
			(TypeCode.Byte,
			 TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or
			 TypeCode.Int64 or TypeCode.UInt64 or
			 TypeCode.Single or TypeCode.Double or TypeCode.Decimal)                     => true,
			(TypeCode.Int16,
			 TypeCode.Int32 or TypeCode.Int64 or
			 TypeCode.Single or TypeCode.Double or TypeCode.Decimal)                     => true,
			(TypeCode.UInt16,
			 TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or
			 TypeCode.Single or TypeCode.Double or TypeCode.Decimal)                     => true,
			(TypeCode.Char,
			 TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or
			 TypeCode.Single or TypeCode.Double or TypeCode.Decimal)                     => true,
			(TypeCode.Int32,
			 TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal)  => true,
			(TypeCode.UInt32,
			 TypeCode.Int64 or TypeCode.UInt64 or
			 TypeCode.Single or TypeCode.Double or TypeCode.Decimal)                     => true,
			(TypeCode.Int64 or TypeCode.UInt64,
			 TypeCode.Single or TypeCode.Double or TypeCode.Decimal)                     => true,
			(TypeCode.Single, TypeCode.Double)                                           => true,
			_                                                                            => false,
		};
	}

	/// <summary>A constant in a narrower type it fits in, or null where C# converts it to none.</summary>
	/// <remarks>
	/// An <c>int</c> to any integral type that holds it, a <c>long</c> to a <c>ulong</c> where
	/// it is not negative, and a zero of any integral type to any enum.
	/// </remarks>
	static object? Narrowed(object constant, Type to)
	{
		var target = Underlying(to);

		if (target.IsEnum)
			return constant is 0 or 0u or 0L or 0ul ? Enum.ToObject(target, 0) : null;

		return constant switch
		{
			int number => Type.GetTypeCode(target) switch
			{
				TypeCode.SByte  when number is >= sbyte.MinValue and <= sbyte.MaxValue  => (sbyte)number,
				TypeCode.Byte   when number is >= byte.MinValue and <= byte.MaxValue    => (byte)number,
				TypeCode.Int16  when number is >= short.MinValue and <= short.MaxValue  => (short)number,
				TypeCode.UInt16 when number is >= ushort.MinValue and <= ushort.MaxValue => (ushort)number,
				TypeCode.UInt32 when number >= 0                                        => (uint)number,
				TypeCode.UInt64 when number >= 0                                        => (ulong)number,
				_                                                                       => null,
			},
			long number when number >= 0 && target == typeof(ulong) => (ulong)number,
			_                                                         => null,
		};
	}

	/// <summary>A numeric constant as the number of a wider type.</summary>
	/// <remarks>A <c>char</c> goes through its code, which is all it converts as.</remarks>
	static object Changed(object constant, Type to)
	{
		return Convert.ChangeType(constant is char character ? (int)character : constant, to, CultureInfo.InvariantCulture);
	}

	/// <summary>The user-defined implicit conversion from one type to another, or null.</summary>
	/// <remarks>
	/// Looked for where C# looks — the two types and their bases — among operators whose
	/// parameter the source reaches and whose result reaches the target by a standard
	/// conversion. One such is the answer; of several, the one that is exact at both ends,
	/// and where that is not one either, none: C# calls that ambiguous. Two predefined
	/// numeric types have no user-defined conversion between them even where one is written,
	/// as <c>decimal</c>'s are, and nothing converts to or from an interface this way.
	/// </remarks>
	static MethodInfo? UserDefined(Type from, Type to)
	{
		return IsNumeric(Underlying(from)) && IsNumeric(Underlying(to))
			? null
			: _operators.GetOrAdd((from, to), static pair => Declared(pair.Item1, pair.Item2));
	}

	/// <summary>The search <see cref="UserDefined"/> makes, once for each pair of types.</summary>
	static MethodInfo? Declared(Type from, Type to)
	{
		var source = Underlying(from);
		var target = Underlying(to);

		if (source.IsInterface || target.IsInterface)
			return null;

		var found = new List<MethodInfo>();

		Consider(source);
		Consider(target);

		if (found.Count == 1)
			return found[0];

		var exact = found.FindAll(method => method.GetParameters()[0].ParameterType == from && method.ReturnType == to);

		return exact.Count == 1 ? exact[0] : null;

		void Consider(Type start)
		{
			for (var type = start; type is not null && type != typeof(object); type = type.BaseType)
				foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
					if (method.Name == "op_Implicit" && !found.Contains(method) &&
						method.GetParameters() is { Length: 1 } parameters &&
						Standard(from, parameters[0].ParameterType) && Standard(method.ReturnType, to))
						found.Add(method);
		}
	}

	/// <summary>The value through a user-defined operator, with a standard conversion either side.</summary>
	static Expression Through(Expression value, MethodInfo method, Type to)
	{
		if (!WalkStack.Enough())
			return WalkStack.Deeper((value, method, to), static state => Through(state.value, state.method, state.to));

		var input  = Implicitly(value, method.GetParameters()[0].ParameterType)!;
		var result = Folded(input, method) ?? Expression.Convert(input, method.ReturnType, method);

		return method.ReturnType == to ? result : Expression.Convert(result, to);
	}

	/// <summary>A constant put through the author's operator once, here, rather than at every call.</summary>
	/// <remarks>
	/// `n switch { 1 or 2 => … }` over a <c>BigInteger</c> converted its 1 and its 2 each time
	/// it ran, a call apiece before the comparison. C# folds no user-defined conversion, since a
	/// constant expression there has none; this one is folded on the rule C# gives the operator
	/// itself — an implicit conversion may not throw and loses nothing — so the value is the
	/// same, and only when it is made differs. An operator that throws all the same keeps its
	/// call, and throws where it did.
	/// </remarks>
	static Expression? Folded(Expression input, MethodInfo method)
	{
		if (input is not ConstantExpression { Value: { } constant } || !method.IsStatic)
			return null;

		// A ref struct cannot be folded, and the reason is the same one twice: reflection
		// cannot hand one back, and a tree cannot hold one as a constant. `string` to
		// `ReadOnlySpan<char>` is the operator this is about — asked to fold it, reflection
		// answers with a NotSupportedException that says nothing about spans. The call stands
		// instead, which is what the conversion was going to be anyway.
		if (ByRefLike(method.ReturnType))
			return null;

		try
		{
			return Expression.Constant(method.Invoke(null, [constant]), method.ReturnType);
		}
		catch (TargetInvocationException)
		{
			return null;
		}
	}

	/// <summary>Whether a type is a ref struct, which no boxed value can be.</summary>
	/// <remarks>
	/// Asked about a value being carried OUT of the runtime and back — through reflection, into
	/// a tree as a constant — which is the one thing a ref struct cannot do. It is not a
	/// question about whether a tree can hold such a type: it can, as a parameter, a local, an
	/// argument and a return, which is why no overload is turned away for taking one.
	/// </remarks>
	static bool ByRefLike(Type type)
	{
#if NETSTANDARD2_0
		return type.IsValueType && Array.Exists(
			[.. type.GetCustomAttributesData()],
			static attribute => attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute");
#else
		return type.IsByRefLike;
#endif
	}

	/// <summary>Whether a type is one of C#'s numeric types, <c>char</c> among them.</summary>
	static bool IsNumeric(Type type)
	{
		return !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.Char and <= TypeCode.Decimal;
	}

	static Type Underlying(Type type)
	{
		return Nullable.GetUnderlyingType(type) ?? type;
	}

	static Type Lifted(Type type)
	{
		return typeof(Nullable<>).MakeGenericType(type);
	}

	/// <summary>The type `T?` means, as C# means it: `Nullable&lt;T&gt;` for a value type that is
	/// not already one, and the reference type itself otherwise.</summary>
	/// <remarks>
	/// A reference type's own `?` is a nullable-reference annotation in C#, erased by the time
	/// anything runs — `string?` and `string` are one `Type` at runtime — and nothing here tracks
	/// annotations, so there is nothing for it to mean beyond the type already written. A value
	/// type that is already nullable has none to lift a second time, which is no type in C# either
	/// (CS8629): `int??` is refused here in the same words `Type` is refused in generally, naming
	/// the one type that is not the two `?` it was asked to be.
	/// </remarks>
	internal static Type Nulled(Type type)
	{
		if (!type.IsValueType)
			return type;

		return Nullable.GetUnderlyingType(type) is null
			? Lifted(type)
			: throw new FormatException($"'{type.Name}?' is not a type: '{type.Name}' is already nullable.");
	}

	/// <summary>The same, where C# refuses the erasure instead of making it: `typeof`, and the two
	/// `new` forms that build one value rather than an array.</summary>
	/// <remarks>
	/// A reference type's `?` is an annotation with nothing under it once the reading it annotates
	/// is gone — `typeof` answers with a `Type` the annotation never reaches, and `new` hands back
	/// an instance that is never null to begin with — so C# refuses it there rather than erasing it
	/// (CS8639, CS8628), in the same words it refuses `is`/`as` reading one (CS8650, CS8651).
	/// </remarks>
	internal static Type NulledStrict(Type type)
	{
		if (type.IsValueType)
			return Nulled(type);

		throw new FormatException(
			$"It is not legal to use nullable reference type '{type.Name}?' here; use the underlying type " +
			$"'{type.Name}' instead.");
	}

	static bool CanBeNull(Type type)
	{
		return !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
	}

	static bool IsLifted(Expression operand)
	{
		return ReferenceEquals(operand, Null) || Nullable.GetUnderlyingType(operand.Type) is not null;
	}
}
