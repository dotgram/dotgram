using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What the generator writes is the same whether or not its deep walks move to a fresh stack.
/// </summary>
/// <remarks>
/// <para>
/// A walk that runs low on stack carries on on another thread (<c>DeepStack</c>), and anything it
/// kept per thread outside the one object that goes with it would be empty there: the first
/// version of the move lost the tests of Unicode categories and the methods that call the host's,
/// which the file declares at its end from what was recorded while it was written, and a grammar
/// as small as <c>A = [\p{Lu}] &amp; 'x'</c> came out calling a method it never declared.
/// </para>
/// <para>
/// So each grammar here is compiled twice, once as it always is and once with every walk that can
/// move made to move at every other step, read by methods and by the engine, and the two files are
/// held to be the same to the byte; the moved one is also compiled, with the host's members.
/// </para>
/// </remarks>
[Trait("Stack", "small")]
public sealed class DeepStackTests
{
	/// <summary>The host's members the grammars below call.</summary>
	const string Members = """
		static bool IsVowel(char c) { return "aeiou".IndexOf(c) >= 0; }
		static bool IsStop(char c) { return c == '.'; }
		static bool Blob(global::System.ReadOnlySpan<char> text, ref int at)
		{
			if (at < text.Length && text[at] == '#')
			{
				at++;

				return true;
			}

			return false;
		}
		""";

	public static TheoryData<string, bool, bool> Grammars()
	{
		var data = new TheoryData<string, bool, bool>();
		var all  = new List<(string Grammar, bool Direct, bool Lexical)>();

		foreach (var grammar in new[]
		{
			// A test of categories, declared at the end of the file from what was recorded.
			"A = [\\p{Lu}] & 'x'\nparse A",

			// The host's predicates and recognizer, each called through a method the file declares.
			"Start = ([@IsVowel] | ['0'..'9'])+ & @Blob & [@IsStop]\nparse Start",

			// Values, built through calls.
			"Num : @int = d:['0'..'9']+ => @(global::System.Int32.Parse(d))\n" +
			"Sum : @int = n:Num & ('+' & Num)* => @(n)\nparse Sum",

			// A seam, its scanner, and a list.
			"trivia = { ' '* }\nWord = ['a'..'z']+\nList = Word & (',' & Word)*\nparse List",

			// A rule that reaches itself.
			"E = '(' & E & ')' | 'x' & [\\p{Ll}]?\nparse E",

			// A repetition over a chain of calls deeper than the analysis of repetitions follows them.
			Chain(Calls),
		})
		{
			all.Add((grammar, true, false));
			all.Add((grammar, false, false));
			all.Add((grammar, true, true));
		}

		// At push depth, the cases that hold every pair of grammar, reading and token split (TestDepth): every grammar
		// is still read by methods and in the engine, over characters and over tokens.
		foreach (var (grammar, direct, lexical) in TestDepth.Cells(nameof(DeepStackTests) + "." + nameof(A_walk_that_moves_to_a_fresh_stack_writes_what_it_would_have_written), all, static one => [one.Grammar, one.Direct, one.Lexical]))
			data.Add(grammar, direct, lexical);

		return data;
	}

	[Theory]
	[MemberData(nameof(Grammars))]
	public void A_walk_that_moves_to_a_fresh_stack_writes_what_it_would_have_written(string grammar, bool direct, bool lexical)
	{
		var stayed = Compiled(grammar, direct, lexical, moving: false);
		var moved  = Compiled(grammar, direct, lexical, moving: true);

		Assert.Equal(stayed, moved);

		EmittedCode.Compile(moved, declarationMembers: Members);
	}

	static string Compiled(string grammar, bool direct, bool lexical, bool moving)
	{
		var always = (AsyncLocal<bool>)typeof(GramCompiler).Assembly.GetType("DotGram.Grammar.DeepStack", throwOnError: true)!
			.GetField("Always", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

		always.Value = moving;

		try
		{
			var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				CSharpScanner = RoslynCSharpScanner.Instance,
				Direct        = direct,
				Lexical       = lexical,
			});

			Assert.False(
				compiled.HasErrors,
				string.Join("\n", compiled.Diagnostics.Where(static one => one.Severity == GramSeverity.Error)));

			return Assert.Single(compiled.Sources).Text;
		}
		finally
		{
			always.Value = false;
		}
	}

	/// <summary>
	/// The analysis of a repetition follows the calls under it into an automaton, a bounded number of
	/// levels deep, and moves to a fresh stack where the one it is on runs low, as every other walk
	/// that follows calls does.
	/// </summary>
	/// <remarks>
	/// The bound counts levels, and a level is several frames, some of them wide: on a stack of a
	/// quarter of a megabyte the walk overflowed it before it learned to move, and took the process
	/// down with it.
	/// </remarks>
	[Fact]
	public void The_analysis_of_a_repetition_over_a_chain_of_calls_compiles_on_a_small_stack()
	{
		var grammar  = Chain(Calls);
		var compiled = default(GramCompilation?);
		var thrown   = default(Exception);

		var thread = new Thread(
			() =>
			{
				try
				{
					compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
					{
						CSharpScanner = RoslynCSharpScanner.Instance,
					});
				}
				catch (Exception caught)
				{
					thrown = caught;
				}
			},
			256 * 1024);

		thread.Start();
		thread.Join();

		Assert.Null(thrown);
		Assert.False(
			compiled!.HasErrors,
			string.Join("\n", compiled.Diagnostics.Where(static one => one.Severity == GramSeverity.Error)));
	}

	/// <summary>How many calls long the chain under the repetition is: past the depth the analysis follows calls to.</summary>
	const int Calls = 100;

	/// <summary>A repetition over a chain of <paramref name="calls"/> rules, each reading a character and calling the next.</summary>
	static string Chain(int calls)
	{
		var text = new System.Text.StringBuilder("A0 = 'x'\n");

		for (var i = 1; i <= calls; i++)
			text.Append($"A{i} = 'x' & A{i - 1}\n");

		return text.Append($"R = (A{calls} & 'q')* & 'z'\nparse R\n").ToString();
	}

	/// <summary>
	/// A grammar the generator compiles for the build is compiled on a stack of its own, and what it
	/// wrote comes back to Roslyn all the same.
	/// </summary>
	[Fact]
	public void The_generator_compiles_a_grammar_on_a_stack_of_its_own()
	{
		var moved = Hook<StrongBox<int>?>("Moved");

		moved.Value = new StrongBox<int>();

		try
		{
			var result = GeneratorDriverTests.RunGenerator("[DotGram.Gram(\"Start = 'x'\\nparse Start\")]\npartial class Host;\n");

			Assert.Contains(result.Results.Single().GeneratedSources, static one => one.HintName.StartsWith("Host", StringComparison.Ordinal));
			Assert.Equal(1, moved.Value.Value);
		}
		finally
		{
			moved.Value = null;
		}
	}

	/// <summary>
	/// The entry's thread does the caller's work as the caller would: in the caller's cultures, a
	/// background thread, and what it throws thrown to the caller.
	/// </summary>
	[Fact]
	public void An_entry_moves_the_work_with_the_callers_cultures_and_brings_back_what_it_threw()
	{
		var entry = typeof(GramCompiler).Assembly.GetType("DotGram.Grammar.DeepStack", throwOnError: true)!
			.GetMethod("Entry", BindingFlags.Public | BindingFlags.Static)!;

		var culture   = CultureInfo.CurrentCulture;
		var uiCulture = CultureInfo.CurrentUICulture;

		CultureInfo.CurrentCulture   = CultureInfo.GetCultureInfo("tr-TR");
		CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");

		try
		{
			var caller = Environment.CurrentManagedThreadId;

			var seen = (string)entry.MakeGenericMethod(typeof(string)).Invoke(null, [new Func<string>(static () =>
				$"{CultureInfo.CurrentCulture.Name} {CultureInfo.CurrentUICulture.Name} " +
				$"{Thread.CurrentThread.IsBackground} {Environment.CurrentManagedThreadId}")])!;

			Assert.StartsWith("tr-TR de-DE True ", seen, StringComparison.Ordinal);
			Assert.NotEqual(caller.ToString(CultureInfo.InvariantCulture), seen.Split(' ')[3]);

			var thrown = Assert.Throws<TargetInvocationException>(() => entry.MakeGenericMethod(typeof(int)).Invoke(
				null, [new Func<int>(static () => throw new InvalidOperationException("from the entry"))]));

			Assert.Equal("from the entry", Assert.IsType<InvalidOperationException>(thrown.InnerException).Message);
		}
		finally
		{
			CultureInfo.CurrentCulture   = culture;
			CultureInfo.CurrentUICulture = uiCulture;
		}
	}

	/// <summary>
	/// On a UI thread — a single-threaded apartment, where waiting for another thread pumps messages
	/// the host's callbacks could re-enter through — an entry does its work where it was asked.
	/// </summary>
	[Fact]
	public void An_entry_on_a_single_threaded_apartment_stays_on_it()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Skip("Apartments are Windows'.");

			return;
		}

		var entry = typeof(GramCompiler).Assembly.GetType("DotGram.Grammar.DeepStack", throwOnError: true)!
			.GetMethod("Entry", BindingFlags.Public | BindingFlags.Static)!.MakeGenericMethod(typeof(int));

		var caller = 0;
		var worker = 0;

		var thread = new Thread(() =>
		{
			caller = Environment.CurrentManagedThreadId;
			worker = (int)entry.Invoke(null, [new Func<int>(static () => Environment.CurrentManagedThreadId)])!;
		});

		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
		thread.Join();

		Assert.Equal(caller, worker);
	}

	static AsyncLocal<T> Hook<T>(string name)
	{
		return (AsyncLocal<T>)typeof(GramCompiler).Assembly.GetType("DotGram.Grammar.DeepStack", throwOnError: true)!
			.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
	}
}
