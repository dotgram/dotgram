using System;
using System.Collections.Generic;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The resolver the readings over the input view are compiled with: shared with DotGram.Tests.Slow, whose readings over a
/// reader and a stream compile as these do.
/// </summary>
public sealed partial class StandingTurnTests
{
	/// <summary>Says every recognizer reads the input view, as the host's overloads over <c>ParserInput</c> do.</summary>
	internal sealed class ViewResolver : ISymbolResolver
	{
		public static readonly ViewResolver Instance = new();

		static readonly PermissiveSymbolResolver Permissive = PermissiveSymbolResolver.Instance;

		public bool TypeExists(string qualifiedName)
		{
			return Permissive.TypeExists(qualifiedName);
		}

		public bool IsAssignable(string from, string to)
		{
			return Permissive.IsAssignable(from, to);
		}

		public bool TryResolveConstructors(string qualifiedName, out IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
		{
			return Permissive.TryResolveConstructors(qualifiedName, out constructors);
		}

		public bool TryResolveSettableProperties(string qualifiedName, out IReadOnlyList<ObjectMember> properties)
		{
			return Permissive.TryResolveSettableProperties(qualifiedName, out properties);
		}

		public ExternalValueResolution TryResolveExternalValue(string methodName, string? against, out string? valueType)
		{
			return Permissive.TryResolveExternalValue(methodName, against, out valueType);
		}

		public ExternalMethodResolution ResolveExternalMethod(string methodName, ExternalMethodRole role)
		{
			return role == ExternalMethodRole.Recognizer ? ExternalMethodResolution.FoundInput : Permissive.ResolveExternalMethod(methodName, role);
		}

		public bool Rewinds(string qualifiedName)
		{
			return Permissive.Rewinds(qualifiedName);
		}

		public bool IsReferenceType(string qualifiedName)
		{
			return Permissive.IsReferenceType(qualifiedName);
		}

		public bool IsNullable(string qualifiedName)
		{
			return Permissive.IsNullable(qualifiedName);
		}
	}
}
