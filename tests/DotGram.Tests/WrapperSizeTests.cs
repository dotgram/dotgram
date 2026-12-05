using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

using DotGram.Generation;
using DotGram.Grammar;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The size of the forms written twice. A form whose body only hands the call on — a <c>Try</c> answering yes or no
/// with one call into the reader's entry, a throwing form calling its <c>Try</c>, an overload handing its input to the
/// iterator — is written in the public form and again in the limited one, and neither is kept from being inlined: the
/// JIT takes the short ones into their callers, which is what keeps a short input as fast as it was. That holds while
/// the IL stays small, so its size is held here, compiled as a release build compiles it.
/// </summary>
/// <remarks>
/// <para>
/// Measured on .NET 8 and .NET 10 with the shipped grammars: a <c>Try</c> of 47 bytes was inlined into its caller on
/// both, one of 74 on .NET 10 (the only runtime that grammar was tried on); a throwing form of 106 bytes was inlined
/// on .NET 10 and was not on .NET 8, whose limit for a method not marked for inlining is 100 bytes.
/// </para>
/// <para>
/// The throwing forms (106 to 110 bytes), the buffered overloads that check their arguments before handing them to
/// the iterator (up to 105), and a <c>Try</c> of a reader that probes the stack with a wide failure (107, in Minimal)
/// are over that, as their public forms were before the limits were taken per call: on .NET 8 they are called rather
/// than inlined, as they were, and a copy of them costs nothing a forwarder would save. The bound is the largest there
/// is today, so that growing past it is a decision and not a drift.
/// </para>
/// </remarks>
public sealed class WrapperSizeTests
{
	/// <summary>The most IL a form written twice may have: the largest there is today.</summary>
	const int Bound = 110;

	[Theory]
	[MemberData(nameof(SnapshotTests.Snapshots), MemberType = typeof(SnapshotTests))]
	public void Forms_written_twice_stay_small_enough_to_inline(string name)
	{
		var text = File.ReadAllText(Path.Combine(SnapshotTests.Directory, name + ".gram"));
		var over = new List<string>();

		foreach (var (options, declarations) in SnapshotTests.Renderings(name, text))
		{
			var result = GramCompiler.Compile(text, options);

			EmittedCode.Quiet(result.Diagnostics, name is "Feed" or "Notation" ? [GramCompiler.SettledDropped] : []);

			var sources = result.Sources;
			var image   = EmittedCode.Image(
				sources[0].Text, options.ClassName, options.Namespace, declarations,
				sources.Skip(1).Select(static source => source.Text),
				symbols: SnapshotTests.Symbols(options), utf8Literals: options.Utf8Literals, optimization: OptimizationLevel.Release);

			foreach (var (method, size) in Wrappers(image))
			{
				if (size > Bound)
					over.Add($"{options.ClassName}.{method}: {size} bytes of IL, over {Bound}");
			}
		}

		Assert.True(over.Count == 0, string.Join("\n", over));
	}

	/// <summary>Every limited form not kept from being inlined, with the size of its IL.</summary>
	static IEnumerable<(string Method, int Size)> Wrappers(byte[] image)
	{
		using var pe = new PEReader(ImmutableArray.Create(image));

		var metadata = pe.GetMetadataReader();

		foreach (var handle in metadata.MethodDefinitions)
		{
			var method = metadata.GetMethodDefinition(handle);
			var name   = metadata.GetString(method.Name);

			if (!name.StartsWith("Limited", StringComparison.Ordinal) || !name.Contains("_DotGram_", StringComparison.Ordinal))
				continue;

			if ((method.ImplAttributes & MethodImplAttributes.NoInlining) != 0 || method.RelativeVirtualAddress == 0)
				continue;

			yield return (name, pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!.Length);
		}
	}
}
