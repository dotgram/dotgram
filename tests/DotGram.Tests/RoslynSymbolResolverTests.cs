using System;
using System.Collections.Generic;
using System.IO;

using DotGram.Generation;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Tests;

public sealed class RoslynSymbolResolverTests
{
	[Fact]
	public void A_missing_type_can_appear_in_the_next_compilation()
	{
		var original = Compilation("public class Host { }");
		var before = new RoslynSymbolResolver(original, "Host");

		Assert.False(before.TypeExists("Row"));
		Assert.False(before.TypeExists("Row"));

		var edited = original.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class Row { }", cancellationToken: TestContext.Current.CancellationToken));
		var after = new RoslynSymbolResolver(edited, "Host");

		Assert.True(after.TypeExists("Row"));
		Assert.True(after.IsAssignable("Row", "object"));
		Assert.False(before.TypeExists("Row"));
	}

	[Fact]
	public void A_resolved_type_can_disappear_in_the_next_compilation()
	{
		var original = Compilation("public class Row { }");
		var before = new RoslynSymbolResolver(original);

		Assert.True(before.TypeExists("Row"));
		Assert.True(before.TypeExists("Row"));

		var after = new RoslynSymbolResolver(original.RemoveAllSyntaxTrees());

		Assert.False(after.TypeExists("Row"));
		Assert.True(before.TypeExists("Row"));
	}

	[Fact]
	public void The_same_short_name_resolves_separately_for_each_host()
	{
		var compilation = Compilation("""
			public class First { public class Row { } }
			public class Second { public class Row { } }
			""");
		var first = new RoslynSymbolResolver(compilation, "First");
		var second = new RoslynSymbolResolver(compilation, "Second");

		Assert.True(first.TypeExists("Row"));
		Assert.True(second.TypeExists("Row"));
		Assert.True(first.IsAssignable("Row", "First.Row"));
		Assert.False(first.IsAssignable("Row", "Second.Row"));
		Assert.True(second.IsAssignable("Row", "Second.Row"));
		Assert.False(second.IsAssignable("Row", "First.Row"));
	}

	/// <summary>
	/// The names the tests below ask: nested, generic by arity and without, qualified every way the
	/// lookup tries, keywords, and names no assembly declares or that are no metadata name at all.
	/// </summary>
	static readonly string[] Asked =
	[
		"Row", "Row.Deep", "Row+Deep", "Host.Row", "Host+Row", "N.Host.Row", "N.Host+Row",
		"N.Host+Row+Deep", "Deep", "Sibling", "N.Sibling", "Gen", "Gen`1", "Gen`2", "Gen`3",
		"N.Gen`1", "N.Gen`2", "Gen`1.Inner", "N.Gen`1+Inner",
		"Lib.Outer", "Lib.Outer.Inner", "Lib.Outer+Inner", "Outer.Inner", "Inner", "Lib.Pair`2",
		"Lib.Pair", "Pair`2", "Lib.Pair`2.Inside", "Lib.Pair`2+Inside",
		"Proj.Thing", "Proj.Thing.Part", "Thing", "Fwd.Moved", "Moved",
		"M.InModule", "M.InModule.Inner", "M.InModule+Inner", "InModule",
		"int", "string", "object", "System.Int32", "System.String", "List`1",
		"System.Collections.Generic.List`1", "System.Collections.Generic.Dictionary`2",
		"System.Collections.Generic.Dictionary`2+Enumerator", "List<int>",
		"System.Collections.Generic.List`1[System.Int32]", "global::System.String",
		"NoSuchType", "N.NoSuchType", "Row.NoSuchType", "NoSuchType.Row", "Lib.NoSuchType",
		"System.NoSuchType`1", "", ".", "System.", "+",
	];

	[Fact]
	public void The_name_filter_answers_as_the_full_lookup_does()
	{
		var library = Library("Lib", """
			namespace Lib
			{
				public class Outer { public class Inner { } }
				public class Pair<T, U> { public class Inside { } }
			}
			""");
		var project = Compilation(
			"namespace Proj { public class Thing { public class Part { } } }",
			"Proj");
		var compilation = Compilation(
			"""
			namespace N
			{
				public class Host { public class Row { public class Deep { } } }
				public class Sibling { }
				public class Gen<T> { public class Inner { } }
				public class Gen<T, U> { }
			}
			""",
			"Main",
			MetadataReference.CreateFromImage(library),
			project.ToMetadataReference());

		var refused = Answered(new RoslynSymbolResolver(compilation, "N.Host"), Asked);

		Assert.Contains("NoSuchType", refused);
		Assert.Contains("Fwd.Moved", refused);
		Assert.DoesNotContain("Lib.Pair`2+Inside", refused);
		Assert.DoesNotContain("Proj.Thing.Part", refused);
	}

	[Fact]
	public void The_name_filter_reads_an_aliased_reference()
	{
		var library  = Library("Lib", "namespace Lib { public class Outer { public class Inner { } } }");
		var aliased  = MetadataReference.CreateFromImage(library).WithAliases(["Other"]);
		var main     = Compilation("public class Host { }", "Main", aliased);
		var resolver = new RoslynSymbolResolver(main, "Host");
		var refused  = Answered(resolver, Asked);

		Assert.DoesNotContain("Lib.Outer+Inner", refused);
	}

	[Fact]
	public void The_name_filter_does_not_follow_a_type_forwarder()
	{
		var moved     = Library("New", "namespace Fwd { public class Moved { } }");
		var forwarder = Library(
			"Old",
			"[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Fwd.Moved))]",
			MetadataReference.CreateFromImage(moved));

		// The forwarder alone: the type is in an assembly the compilation does not have, and the
		// lookup does not find it either.
		var alone = new RoslynSymbolResolver(
			Compilation("public class Host { }", "Main", MetadataReference.CreateFromImage(forwarder)),
			"Host");

		Assert.Contains("Fwd.Moved", Answered(alone, Asked));
		Assert.Null(alone.ResolveType("Fwd.Moved"));

		// With the assembly it is forwarded to, it is declared there.
		var both = new RoslynSymbolResolver(
			Compilation(
				"public class Host { }",
				"Main",
				MetadataReference.CreateFromImage(forwarder),
				MetadataReference.CreateFromImage(moved)),
			"Host");

		Assert.DoesNotContain("Fwd.Moved", Answered(both, Asked));
		Assert.True(both.TypeExists("Fwd.Moved"));
	}

	[Fact]
	public void The_name_filter_reads_an_added_module()
	{
		var library = Library("Lib", "namespace Lib { public class Outer { public class Inner { } } }");
		var module  = Emitted(Compilation(
			"namespace M { public class InModule { public class Inner { } } public class Uses : Lib.Outer { } }",
			"Mod",
			OutputKind.NetModule,
			MetadataReference.CreateFromImage(library)));

		var added = ModuleMetadata.CreateFromImage(module).GetReference();

		// The module's types are the compilation's own; the library it references is in view only
		// where the compilation references it too, for the lookup as for the filter.
		foreach (var references in new[] { new[] { added, MetadataReference.CreateFromImage(library) }, [added] })
		{
			var main     = Compilation("public class Host { }", "Main", references);
			var resolver = new RoslynSymbolResolver(main, "Host");
			var refused  = Answered(resolver, Asked);

			Assert.DoesNotContain("M.InModule+Inner", refused);
			Assert.True(resolver.TypeExists("M.InModule+Inner"));
		}
	}

	[Fact]
	public void The_name_filter_sees_a_type_added_in_the_next_compilation()
	{
		var library  = Library("Lib", "namespace Lib { public class Outer { } }");
		var original = Compilation(
			"namespace N { public class Host { } }",
			"Main",
			MetadataReference.CreateFromImage(library));
		var before   = new RoslynSymbolResolver(original, "N.Host");

		Assert.False(before.Declared("Added"));
		Assert.False(before.TypeExists("N.Added"));

		// Another file of the same project, and the same library: its names are read again for
		// the project, and kept for the library.
		var added  = "namespace N { public class Added { public class Deeper { } } }";
		var edited = original.AddSyntaxTrees(CSharpSyntaxTree.ParseText(added, cancellationToken: TestContext.Current.CancellationToken));
		var after  = new RoslynSymbolResolver(edited, "N.Host");

		Assert.True(after.TypeExists("N.Added"));
		Assert.True(after.TypeExists("N.Added.Deeper"));
		Assert.False(before.TypeExists("N.Added"));
		Answered(after, [.. Asked, "Added", "N.Added", "Added.Deeper", "N.Added.Deeper", "N.Added+Deeper"]);
	}

	[Fact]
	public void The_name_filter_sees_a_type_added_to_a_referenced_project()
	{
		var first    = Compilation("namespace Proj { public class Thing { } }", "Proj");
		var original = Compilation("public class Host { }", "Main", first.ToMetadataReference());
		var before   = new RoslynSymbolResolver(original, "Host");

		Assert.False(before.TypeExists("Proj.Added"));

		var added  = "namespace Proj { public class Added { } }";
		var second = first.AddSyntaxTrees(CSharpSyntaxTree.ParseText(added, cancellationToken: TestContext.Current.CancellationToken));
		var edited = original.ReplaceReference(first.ToMetadataReference(), second.ToMetadataReference());
		var after  = new RoslynSymbolResolver(edited, "Host");

		Assert.True(after.TypeExists("Proj.Added"));
		Answered(after, [.. Asked, "Added", "Proj.Added"]);
	}

	/// <summary>
	/// Asks every name of a resolver through the filter and by the full lookup, holds the two
	/// answers equal, and gives the names the filter refused.
	/// </summary>
	static List<string> Answered(RoslynSymbolResolver resolver, IReadOnlyList<string> names)
	{
		var refused = new List<string>();

		foreach (var name in names)
		{
			Assert.True(
				resolver.TypeExists(name) == (resolver.ResolveType(name) is not null),
				$"'{name}': the filter answers {resolver.TypeExists(name)}, " +
				$"the lookup {resolver.ResolveType(name)?.ToDisplayString() ?? "no type"}.");

			if (!resolver.Declared(name))
				refused.Add(name);
		}

		return refused;
	}

	/// <summary>An assembly made of a source, as the compilation that references it sees it in metadata.</summary>
	static byte[] Library(string name, string source, params MetadataReference[] references)
	{
		return Emitted(Compilation(source, name, OutputKind.DynamicallyLinkedLibrary, references));
	}

	static byte[] Emitted(Compilation compilation)
	{
		using var image = new MemoryStream();

		var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);

		Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));

		return image.ToArray();
	}

	/// <summary>The runtime's core: few enough assemblies that a name the tests call missing is.</summary>
	static readonly MetadataReference[] Framework =
	[
		MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
		MetadataReference.CreateFromFile(
			Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll")),
	];

	static CSharpCompilation Compilation(string source, string name, params MetadataReference[] references)
	{
		return Compilation(source, name, OutputKind.DynamicallyLinkedLibrary, references);
	}

	static CSharpCompilation Compilation(
		string source, string name, OutputKind kind, params MetadataReference[] references)
	{
		return CSharpCompilation.Create(
			name,
			[CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
			[.. Framework, .. references],
			new CSharpCompilationOptions(kind));
	}

	static CSharpCompilation Compilation(string source)
	{
		return CSharpCompilation.Create(
		"ResolverTests",
		[CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
		[MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
		new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
	}
}
