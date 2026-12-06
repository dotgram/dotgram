#if NETSTANDARD2_0
namespace System.Diagnostics.CodeAnalysis;

/// <summary>
/// The framework's own attribute, which netstandard2.0 does not have: the value a method hands out
/// may be null when the method returns <see cref="ReturnValue"/>.
/// </summary>
/// <remarks>
/// Written here rather than taken from the polyfill package with the rest of the namespace, because
/// the generator decides whether a generated <c>bool TryParse…(…, out T value)</c> carries
/// <c>[MaybeNullWhen(false)]</c> by whether the compilation declares the attribute, and the polyfill
/// is another generator, whose output this one does not see. Taken from there, netstandard2.0's
/// parsers came out without the annotation net10.0's have, and the two frameworks' texts differed.
/// The project file leaves this one type out of the polyfill.
/// </remarks>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
sealed class MaybeNullWhenAttribute : Attribute
{
	/// <summary>The attribute, said of the value a method hands out when it returns <paramref name="returnValue"/>.</summary>
	/// <param name="returnValue">What the method returns when the value may be null.</param>
	public MaybeNullWhenAttribute(bool returnValue)
	{
		ReturnValue = returnValue;
	}

	/// <summary>What the method returns when the value may be null.</summary>
	public bool ReturnValue { get; }
}
#endif
