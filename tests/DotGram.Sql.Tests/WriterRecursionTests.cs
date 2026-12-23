using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// No cycle of calls in a writer — or in the expression language or the query language — goes round
/// without passing a method that checks the stack first.
/// </summary>
/// <remarks>
/// <para>
/// A writer recurses a level a node, and the parsers read trees of any depth, so every way a writer
/// can reach a method again has to pass a check that carries the walk onto a stack of its own where
/// this one runs low (<c>WalkStack</c>). The checks were placed by reading the writers, and reading
/// missed two: a grouping set inside a grouping set, and a JSON table's <c>NESTED PATH</c> inside
/// another, each reached through a method handed to <c>Each</c> rather than called. So this reads
/// the call graph from the source, with the compiler's binding of every name — a call, or a method
/// handed on as a delegate, from the method or any lambda in it — and fails on any cycle left once
/// the checked methods are taken out, naming it.
/// </para>
/// <para>
/// A method, a local function or a property's accessor is a node, and is checked when its first
/// statement is <c>if (!WalkStack.Enough())</c>. Reading a property is a call of its getter. A call of
/// an abstract or virtual member is an edge to that member and from it to every override among the
/// types scanned. Calls through a delegate the code did not name here are not edges; every delegate the
/// writers call is one they were handed by a method of their own, and that method's naming of it is the
/// edge. <c>The_scan_finds_a_cycle_through_a_local_function</c> plants each kind of cycle and holds the
/// scan to finding it.
/// </para>
/// <para>
/// <b>The other packages that walk what their parsers read.</b> The expression language and the query
/// language recurse over the text as deep as it nests, as the writers do, and are held to the same rule
/// over every type they declare, scanned as one. What the scan still does not see is a cycle that goes
/// through code that is not there: an interface member, and the runtime's own <c>ExpressionVisitor</c>,
/// whose <c>Visit</c> the expression language's searches of a finished tree override. Those check in
/// <c>Visit</c>, and the deep rows of the language's own tests hold them.
/// </para>
/// </remarks>
public sealed class WriterRecursionTests
{
	[Theory]
	[InlineData("SqlWriter.cs")]
	public void Every_cycle_of_calls_passes_a_stack_check(string file)
	{
		var token = TestContext.Current.CancellationToken;

		var (compilation, trees) = Compiled();
		var tree   = trees.Single(one => one.FilePath.EndsWith(Path.DirectorySeparatorChar + file.Replace('/', Path.DirectorySeparatorChar), StringComparison.Ordinal));
		var model  = compilation.GetSemanticModel(tree);
		var writer = model.GetDeclaredSymbol(tree.GetRoot(token).DescendantNodes().OfType<ClassDeclarationSyntax>().First(), token)!;

		var (cycling, methods) = Scan(compilation, trees, type => Within(type, writer));

		Assert.True(methods > 20, $"{methods} methods found in {writer.Name}: the scan is reading the wrong thing");

		Assert.True(
			cycling.Count == 0,
			$"{writer.Name} can reach these again without a stack check: {string.Join(", ", cycling)}");
	}

	/// <summary>
	/// The same of every type a package declares, its nested types with it.
	/// </summary>
	[Theory]
	[InlineData("DotGram.ExpressionLanguage")]
	[InlineData("DotGram.QueryLanguage")]
	[InlineData("DotGram.Sql")]
	public void Every_cycle_of_calls_in_a_package_passes_a_stack_check(string package)
	{
		var (compilation, trees) = Compiled(package);
		var (cycling, methods)   = Scan(compilation, trees, static type => type is { DeclaringSyntaxReferences.Length: > 0 });

		var bounded = Bounded.GetValueOrDefault(package, []);

		Assert.True(methods > 100, $"{methods} methods found in {package}: the scan is reading the wrong thing");

		Assert.True(
			cycling.Count == bounded.Length && cycling.All(bounded.Contains),
			$"{package} can reach these again without a stack check: {string.Join(", ", cycling.Except(bounded))}; " +
			$"no longer cycling, to be taken off the list: {string.Join(", ", bounded.Except(cycling))}");
	}

	/// <summary>
	/// The cycles a package may keep without a stack check, because something other than the text's depth bounds them.
	/// </summary>
	static readonly Dictionary<string, string[]> Bounded = new()
	{
		["DotGram.Sql"] =
		[
			// A script's `:r` includes: the reader refuses an include more than 32 files deep.
			"Command(ScriptOrigin, Int32, Int32)",
			"Include(Line, Int32)",
			"ReadSource(ScriptOrigin, Int32)",

			// The walker over the shapes of the tree's own types — a list of lists of nodes — not over a tree read.
			"Gather(Object, List)",
			"Holds(Type)",

			// A column's tail as the grammar reads it holds options and constraints, never another column: one level.
			"Kept(Clause)",
			"Nameless(Clause)",
			"Typed(Clause)",
		],
	};

	/// <summary>
	/// The scan finds a cycle wherever one can be written: through a local function calling itself or
	/// handed on as a delegate, as well as through methods, and through a property read on a node of
	/// another kind that overrides it; and passes the ones that check first.
	/// </summary>
	[Fact]
	public void The_scan_finds_a_cycle_through_a_local_function()
	{
		const string planted =
			"""
			using System;

			static class WalkStack
			{
				public static bool Enough()
				{
					return true;
				}
			}

			static class Planted
			{
				static void Each(int[] items, Action<int> put)
				{
					foreach (var item in items)
						put(item);
				}

				static void Called(int depth)
				{
					Visit(depth);

					void Visit(int at)
					{
						if (at > 0)
							Visit(at - 1);
					}
				}

				static void Handed(int[] items)
				{
					Each(items, Put);

					void Put(int item)
					{
						Each([item - 1], Put);
					}
				}

				static void Checked(int depth)
				{
					Down(depth);

					void Down(int at)
					{
						if (!WalkStack.Enough())
						{
							return;
						}

						Down(at - 1);
					}
				}

				static void Method(int depth)
				{
					Method(depth - 1);
				}
			}

			abstract class Node
			{
				public abstract int Depth { get; }
			}

			sealed class Inner(Node inner) : Node
			{
				public Node Held { get; } = inner;

				public override int Depth => Held.Depth + 1;
			}

			sealed class Leaf : Node
			{
				public override int Depth => 0;
			}
			""";

		var tree        = CSharpSyntaxTree.ParseText(planted, new CSharpParseOptions(LanguageVersion.Preview), "Planted.cs", cancellationToken: TestContext.Current.CancellationToken);
		var compilation = CSharpCompilation.Create("Planted", [tree], References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		var (cycling, _) = Scan(compilation, [tree], static type => type is { DeclaringSyntaxReferences.Length: > 0 });

		Assert.Equal(["Method(Int32)", "Put(Int32)", "Visit(Int32)", "get_Depth()", "get_Depth()"], cycling);
	}

	/// <summary>
	/// Every method, local function and property of the types <paramref name="scanned"/> takes that can
	/// reach itself without passing one that checks the stack first, and how many there are in all.
	/// </summary>
	/// <remarks>
	/// A property is its accessors, and reading it is a call of its getter. A call of an abstract or a
	/// virtual member is an edge to that member and, from it, to every override among the types scanned:
	/// <c>Operand.ReadsRow</c> in a tree of nodes is a call of every node's <c>ReadsRow</c>.
	/// </remarks>
	static (List<string> Cycling, int Methods) Scan(CSharpCompilation compilation, IEnumerable<SyntaxTree> trees, Func<INamedTypeSymbol?, bool> scanned)
	{
		var token   = TestContext.Current.CancellationToken;
		var calls   = new Dictionary<IMethodSymbol, HashSet<IMethodSymbol>>(SymbolEqualityComparer.Default);
		var guarded = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);

		foreach (var part in trees)
		{
			var model = compilation.GetSemanticModel(part);

			foreach (var declaration in part.GetRoot(token).DescendantNodes())
			{
				var (symbol, body) = declaration switch
				{
					MethodDeclarationSyntax method       => (model.GetDeclaredSymbol(method, token), (SyntaxNode?)method.Body ?? method.ExpressionBody),
					LocalFunctionStatementSyntax local   => (model.GetDeclaredSymbol(local, token) as IMethodSymbol, (SyntaxNode?)local.Body ?? local.ExpressionBody),
					PropertyDeclarationSyntax property   => (model.GetDeclaredSymbol(property, token)?.GetMethod, property.ExpressionBody),
					AccessorDeclarationSyntax accessor   => (model.GetDeclaredSymbol(accessor, token), (SyntaxNode?)accessor.Body ?? accessor.ExpressionBody),
					_                                    => (null, null),
				};

				if (symbol is null || body is null || !scanned(symbol.ContainingType))
					continue;

				calls[symbol] = Called(model, body, scanned);

				if (Checks(body))
					guarded.Add(symbol);
			}
		}

		// Dispatch: from what a call names to what it may run.
		foreach (var method in calls.Keys.ToList())
		{
			for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
			{
				if (!scanned(overridden.ContainingType))
					continue;

				var named = overridden.OriginalDefinition;

				if (!calls.TryGetValue(named, out var overrides))
					calls[named] = overrides = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);

				overrides.Add(method);
			}
		}

		return (Cycling(calls, guarded), calls.Count);
	}

	/// <summary>
	/// Every method or local function of the writer that <paramref name="body"/> names, by a call or as a
	/// delegate — in it, or in a lambda in it, but not in a local function declared in it, which is a
	/// node of its own and names what it names itself.
	/// </summary>
	static HashSet<IMethodSymbol> Called(SemanticModel model, SyntaxNode body, Func<INamedTypeSymbol?, bool> scanned)
	{
		var called = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
		var names  = body.DescendantNodes(static node => node is not LocalFunctionStatementSyntax).OfType<SimpleNameSyntax>();

		foreach (var name in names)
		{
			var info  = model.GetSymbolInfo(name);
			var named = info.Symbol is { } one ? ImmutableArray.Create(one) : info.CandidateSymbols;

			foreach (var symbol in named)
			{
				if (symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.LocalFunction } target &&
				    scanned(target.ContainingType))
					called.Add(target.OriginalDefinition);

				if (symbol is IPropertySymbol property && scanned(property.ContainingType))
				{
					if (property.OriginalDefinition.GetMethod is { } getter)
						called.Add(getter);

					if (property.OriginalDefinition.SetMethod is { } setter)
						called.Add(setter);
				}
			}
		}

		return called;
	}

	/// <summary>Whether a method begins with the check the writers make.</summary>
	static bool Checks(SyntaxNode body)
	{
		return body is BlockSyntax { Statements: [IfStatementSyntax check, ..] } &&
		       check.Condition.ToString() == "!WalkStack.Enough()";
	}

	/// <summary>Every method that does not check and can reach itself through others that do not.</summary>
	static List<string> Cycling(
		Dictionary<IMethodSymbol, HashSet<IMethodSymbol>> calls, HashSet<IMethodSymbol> guarded)
	{
		var cycling = new List<string>();

		foreach (var start in calls.Keys)
		{
			if (guarded.Contains(start))
				continue;

			var seen    = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
			var pending = new Stack<IMethodSymbol>(calls[start]);

			while (pending.Count > 0)
			{
				var at = pending.Pop();

				if (SymbolEqualityComparer.Default.Equals(at, start))
				{
					cycling.Add(Name(start));

					break;
				}

				if (guarded.Contains(at) || !calls.TryGetValue(at, out var next) || !seen.Add(at))
					continue;

				foreach (var one in next)
					pending.Push(one);
			}
		}

		cycling.Sort(StringComparer.Ordinal);

		return cycling;
	}

	static bool Within(INamedTypeSymbol? type, INamedTypeSymbol writer)
	{
		for (var at = type; at is not null; at = at.ContainingType)
		{
			if (SymbolEqualityComparer.Default.Equals(at, writer))
				return true;
		}

		return false;
	}

	static string Name(IMethodSymbol method)
	{
		return $"{method.Name}({string.Join(", ", method.Parameters.Select(static one => one.Type.Name))})";
	}

	/// <summary>
	/// The hand-written sources of a package, DotGram.Sql unless another is named, compiled for their
	/// binding alone: the parsers the generator writes into the assembly are not here, and the errors
	/// that leaves are in code the walks do not call, or in the grammar's own calls of them, which go
	/// through a generated reader that checks its own stack.
	/// </summary>
	static (CSharpCompilation Compilation, List<SyntaxTree> Trees) Compiled(string package = "DotGram.Sql")
	{
		var source = Path.Combine(Root(), "src", package);
		var parse  = new CSharpParseOptions(LanguageVersion.Preview);

		var trees = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
			.Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
			                      !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
			.Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), parse, path))
			.ToList();

		var compilation = CSharpCompilation.Create(
			"Writers", trees, References(),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		return (compilation, trees);
	}

	/// <summary>The runtime's own assemblies, which is all either compilation here refers to.</summary>
	static IEnumerable<MetadataReference> References()
	{
		return ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
			.Split(Path.PathSeparator)
			.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path));
	}

	static string Root()
	{
		return SourceRoot.Directory;
	}
}
