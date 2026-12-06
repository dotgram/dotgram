namespace System.Diagnostics.CodeAnalysis;

/// <summary>
/// The framework's own attribute, which netstandard2.0 does not have: the value a method hands out
/// may be null when the method returns <see cref="ReturnValue"/>.
/// </summary>
/// <remarks>
/// Compiled into a package's netstandard2.0 build by Directory.Build.targets, for a package that sets
/// <c>DotGramDeclaresMaybeNullWhen</c>. Written here rather than taken from the polyfill package,
/// because the generator decides whether a generated <c>bool TryParse…(…, out T value)</c> carries
/// <c>[MaybeNullWhen(false)]</c> by whether the compilation declares the attribute, and the polyfill
/// is another generator, whose output this one does not see. Taken from there, netstandard2.0's
/// parsers came out without the annotation net10.0's have, and the two frameworks' texts differed.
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
