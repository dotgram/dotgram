using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

public sealed class ExpectedTablesTests
{
	/// <summary>
	/// Two publications of one class share its sets, and each says what it said alone.
	/// </summary>
	/// <remarks>
	/// The sets are the engine's, and the methods' where a recovery keeps the class saying refusals as before; a class
	/// whose methods say refusals by the rule has none, and says the same.
	/// </remarks>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Sibling_publications_share_diagnostics_without_changing_failures(bool buffered)
	{
		var members = """
			public static string ErrorOf(string input, int root)
			{
				return root == 0 ? TryParseFirst(input).Error : TryParseSecond(input).Error;
			}
			""";

		if (buffered)
			members += """
			public static string ReaderError(string input, int root)
			{
				using (var reader = new global::System.IO.StringReader(input))
					return root == 0 ? TryParseFirst(reader).Error : TryParseSecond(reader).Error;
			}
			public static string ByteError(string input, int root)
			{
				using (var stream = new global::System.IO.MemoryStream(global::System.Text.Encoding.ASCII.GetBytes(input)))
					return root == 0 ? TryParseFirst(stream).Error : TryParseSecond(stream).Error;
			}
			""";

		foreach (var direct in new[] { false, true })
		{
			var compiled = GramCompiler.Compile("""
				First = 'a' & when @(true) & 'x'
				Second = 'b' & when @(true) & 'x'
				parse First
				parse Second
				""", new GramCompilerOptions
			{
				Direct = direct, BufferedInput = buffered, BufferedBytes = buffered, CSharpScanner = RoslynCSharpScanner.Instance,
			});

			EmittedCode.Quiet(compiled.Diagnostics);

			var source   = Assert.Single(compiled.Sources).Text;
			var assembly = EmittedCode.Compile(source, declarationMembers: members);
			var type     = assembly.GetType("Grammar")!;

			// Each set is built the first time a refusal asks for it (D17), by its number.
			var sets   = SetsOf(source);
			var tables = Enumerable.Range(0, sets.Count)
				.Where(id => sets[id] is not null)
				.Select(id => Set(type, id))
				.ToArray();

			if (direct)
				Assert.Empty(tables);
			else
			{
				Assert.Single(tables, table => table.SequenceEqual(new[] { "'x'" }));
				Assert.Equal(tables.Length, tables.Select(table => string.Join("\0", table)).Distinct(StringComparer.Ordinal).Count());
			}

			foreach (var method in buffered ? new[] { "ErrorOf", "ReaderError", "ByteError" } : new[] { "ErrorOf" })
			for (var repeat = 0; repeat < 2; repeat++)
			{
				Assert.Equal("Expected 'x'.", type.GetMethod(method)!.Invoke(null, ["az", 0]));
				Assert.Equal("Expected 'x'.", type.GetMethod(method)!.Invoke(null, ["bz", 1]));
				Assert.Null(type.GetMethod(method)!.Invoke(null, ["ax", 0]));
				Assert.Null(type.GetMethod(method)!.Invoke(null, ["bx", 1]));
			}
		}
	}

	/// <summary>
	/// A set is one array for the life of the process, and two machines that keep sets of their
	/// own keep two arrays for the same items.
	/// </summary>
	/// <remarks>
	/// A refusal tells sets apart by reference: <c>Refuse_DotGram</c> lets the same set said again
	/// at the same place go, and keeps a second set with the same items as a tie of its own. The
	/// sets were properties of each machine, so a token's second reading (the machine that reads a
	/// terminal's value from its text) and the syntax over the tokens named the end of the input
	/// with two arrays. One list of items for the whole class must not make them one. A class whose
	/// methods say refusals by the rule records none of them, and has no <c>Refuse_DotGram</c>; a
	/// recovery keeps the class saying refusals as before, which is where a refusal is asked here.
	/// </remarks>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void A_set_is_one_array_and_two_machines_keep_two(bool utf8)
	{
		const string grammar = """
			wordboundary = ['a'..'z']
			trivia = { ' '* }
			namespace Token
			{
				trivia = none
				Bool : @string = t: ("yes"i | "no"i) => @(t)
			}
			Program : @string = b: Token.Bool & ("yes"i | "no"i) & eof => @(b)
			parse Program

			""";
		const string recovering = """
			Answer = Token.Bool & ';'
			Answers = Answer* recover ';'
			parse Answers
			""";

		foreach (var held in new[] { false, true })
		{
			var compiled = GramCompiler.Compile(held ? grammar + recovering : grammar, new GramCompilerOptions
			{
				Lexical = true, Utf8Literals = utf8, CSharpScanner = RoslynCSharpScanner.Instance,
			});

			// The recovering publication's syntax runs on the engine (GRAM5005); the class keeps its sets as it did.
			EmittedCode.Quiet(compiled.Diagnostics, held ? ["GRAM5005"] : []);

			var source = Assert.Single(compiled.Sources).Text;

			Assert.Equal(utf8, source.Contains("\"u8;", StringComparison.Ordinal));

			var type = EmittedCode.Compile(source, utf8Literals: utf8).GetType("Grammar")!;
			var sets = SetsOf(source);
			var ends = Enumerable.Range(0, sets.Count)
				.Where(id => sets[id] is { } set && set.SequenceEqual(new[] { "end of input" }))
				.ToArray();

			// The syntax's and the second reading's: the same items, two numbers.
			Assert.Equal(2, ends.Length);

			// What each number is built into is what the source says it names, and the same array
			// however often it is asked for.
			for (var id = 0; id < sets.Count; id++)
				if (sets[id] is { } set)
				{
					var built = Set(type, id);

					Assert.Equal(set, built);
					Assert.Same(built, Set(type, id));
				}

			var first  = Set(type, ends[0]);
			var second = Set(type, ends[1]);

			Assert.NotSame(first, second);

			var refuse = type.GetMethod("Refuse_DotGram", BindingFlags.Static | BindingFlags.NonPublic);

			if (!held)
			{
				Assert.Null(refuse);

				continue;
			}

			// And a refusal holds them apart as it did: the same set again at one place is one
			// thing wanted, the other set with the same items a tie of its own.
			var failure = Activator.CreateInstance(type.GetNestedType("Failure", BindingFlags.Public | BindingFlags.NonPublic)!)!;
			object?[] call = [failure, 3, first];

			refuse!.Invoke(null, call);
			refuse.Invoke(null, call);

			Assert.Equal(0, More(call[0]!));

			call[2] = second;
			refuse.Invoke(null, call);
			refuse.Invoke(null, call);

			Assert.Equal(1, More(call[0]!));
		}

		static int More(object failure)
		{
			var more = (List<string[]>?)failure.GetType().GetField("ExpectedMore")!.GetValue(failure);

			return more?.Count ?? 0;
		}
	}

	/// <summary>
	/// Sets of many items are written as their runs, and build the arrays their items are, whether
	/// the items stand one after another in the list or not.
	/// </summary>
	/// <remarks>
	/// The items are numbered in the order the sets first name them, so a set of a hundred and fifty
	/// key words is a run or two, the same without ten from its middle one more, and every third of
	/// them fifty runs of one. Each is asked for by a text that stops where it is wanted: the refusal
	/// names the words the grammar wrote there and no other, the first hundred of a longer set and how
	/// many more there were, and what the class builds for a number is what the source says the number
	/// names. A grammar of few items keeps its sets item by item, which the other tests here read.
	/// </remarks>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Sets_of_many_items_are_written_as_their_runs(bool utf8)
	{
		var words   = Enumerable.Range(0, 150).Select(static i => $"k{i:000}").ToArray();
		var gapped  = words.Where(static (_, i) => i is < 25 or >= 35).ToArray();
		var thirds  = words.Where(static (_, i) => i % 3 == 0).ToArray();
		var written = static (string[] list) => string.Join(" | ", list.Select(static word => $"\"{word}\""));

		var compiled = GramCompiler.Compile($$"""
			wordboundary = ['a'..'z' | '0'..'9']
			trivia = { ' '* }
			All     = {{written(words)}}
			Gapped  = {{written(gapped)}}
			Thirds  = {{written(thirds)}}
			Program = All & Gapped & Thirds & All & eof
			parse Program
			""", new GramCompilerOptions
		{
			Lexical = true, Utf8Literals = utf8, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(compiled.Diagnostics);

		var source = Assert.Single(compiled.Sources).Text;

		// The reader of runs, and not the reader of items.
		Assert.Contains("for (var last = item + value; item <= last; item++)", source, StringComparison.Ordinal);
		Assert.DoesNotContain("set[i] = items[value];", source, StringComparison.Ordinal);

		var assembly = EmittedCode.Compile(source, utf8Literals: utf8);
		var type     = assembly.GetType("Grammar")!;
		var sets     = SetsOf(source);

		// What each number is built into is what the source says it names.
		for (var id = 0; id < sets.Count; id++)
			if (sets[id] is { } set)
				Assert.Equal(set, Set(type, id));

		// And what a refusal names is the words the grammar wrote where the text stops: each of
		// them once, and no other; of more than a refusal lists (the generator's
		// RefusalText.ListedExpectations), the first of them and how many more.
		const int listed = 100;

		foreach (var (input, wanted) in new[] { ("", words), ("k000", gapped), ("k000 k001", thirds), ("k000 k001 k147", words) })
		{
			var match = EmittedCode.Match(assembly, "Grammar", "TryParseProgram", input);
			var named = Regex.Matches(match.Error!, "k[0-9]{3}").Select(static word => word.Value).ToArray();

			Assert.False(match.IsSuccess);

			if (wanted.Length <= listed)
			{
				Assert.Equal(wanted.Length, named.Length);
				Assert.Equal(wanted, named.OrderBy(static word => word, StringComparer.Ordinal));
			}
			else
			{
				Assert.Equal(listed, named.Length);
				Assert.Equal(listed, named.Distinct(StringComparer.Ordinal).Count());
				Assert.Subset(wanted.ToHashSet(StringComparer.Ordinal), named.ToHashSet(StringComparer.Ordinal));
				Assert.Contains($"\u2026 and {wanted.Length - listed} more", match.Error!, StringComparison.Ordinal);
			}
		}

		Assert.True(EmittedCode.Match(assembly, "Grammar", "TryParseProgram", "k007 k040 k033 k149").IsSuccess);
	}

	/// <summary>
	/// Threads that ask for one number at once all leave with the same array: the first to publish
	/// wins, and the others take its array rather than their own, since refusals compare sets by
	/// reference.
	/// </summary>
	[Fact]
	public void Threads_decoding_one_set_leave_with_one_array()
	{
		const int threads = 8;

		var words    = string.Join(" | ", Enumerable.Range(0, 60).Select(static i => $"\"k{i:000}\""));
		var compiled = GramCompiler.Compile($$"""
			wordboundary = ['a'..'z' | '0'..'9']
			trivia = { ' '* }
			Program = ({{words}}) & ({{words}}) & ';' & eof
			parse Program
			""", new GramCompilerOptions
		{
			Lexical = true, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(compiled.Diagnostics);

		var source = Assert.Single(compiled.Sources).Text;
		var sets   = SetsOf(source);

		// A class of its own for every round: a set is decoded once in a process for each. A plain store
		// in place of the atomic has failed by the third round in every measured run.
		for (var round = 0; round < 5; round++)
		{
			var type = EmittedCode.Compile(source).GetType("Grammar")!;
			var ids  = Enumerable.Range(0, sets.Count).Where(id => sets[id] is not null).ToArray();
			var seen = new string[threads][][];

			using (var start = new Barrier(threads))
			{
				var running = Enumerable.Range(0, threads).Select(thread => new Thread(() =>
				{
					start.SignalAndWait();
					seen[thread] = [.. ids.Select(id => Set(type, id))];
				})).ToArray();

				foreach (var thread in running)
					thread.Start();

				foreach (var thread in running)
					thread.Join();
			}

			foreach (var one in seen)
				for (var i = 0; i < ids.Length; i++)
					Assert.Same(seen[0][i], one[i]);
		}
	}

	/// <summary>The array a generated class builds for the set numbered <paramref name="id"/>.</summary>
	static string[] Set(Type type, int id)
	{
		return (string[])type.GetMethod("ExpectedSet_DotGram", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [id])!;
	}

	/// <summary>
	/// The sets a generated source names, by number, read out of its text the way its accessor
	/// reads them at run time; null for a number nothing in the source asks for.
	/// </summary>
	/// <remarks>
	/// What a set holds is data in the generated file, not text a pattern can find beside the
	/// site that names it, so a test of what a site refuses with reads it here.
	/// </remarks>
	internal static IReadOnlyList<string[]?> SetsOf(string source)
	{
		var data  = Regex.Match(source, @" Data => ""([^""]*)""(?:u8)?;");
		var count = Regex.Match(source, @"new string\[\]\?\[(\d+)\]");

		if (!data.Success || !count.Success)
			return [];

		// Letters and nothing else (SpelledNumbers): the characters are the bytes.
		var bytes = data.Groups[1].Value;

		var listed = Regex.Match(source, @"(?s)string\[\] Items = new string\[\]\s*\{(.*?)\n\s*\};").Groups[1].Value;

		var items = Regex.Matches(listed, @"(?m)^\s*""((?:[^""\\]|\\.)*)"",\r?$")
			.Select(static item => Unescaped(item.Groups[1].Value))
			.ToArray();

		var numbers = new List<int>();
		var ends    = new List<int>();
		var value   = 0;

		for (var at = 0; at < bytes.Length; at++)
		{
			value = value * SpelledNumbers.Radix + (bytes[at] & 31) - 1;

			if (bytes[at] < SpelledNumbers.More)
			{
				numbers.Add(value - 1);
				ends.Add(at + 1);
				value = 0;
			}
		}

		var sets   = new string[]?[int.Parse(count.Groups[1].Value, CultureInfo.InvariantCulture)];
		var header = ends[sets.Length - 1];

		// Written as runs where the reader reads runs (ExpectedSets.Render): a grammar of few sets is item by item.
		var inRuns = source.Contains("for (var last = item + value; item <= last; item++)", StringComparison.Ordinal);

		for (var id = 0; id < sets.Length; id++)
		{
			if (numbers[id] < 0)
				continue;

			var first = ends.IndexOf(header + numbers[id]) + 1;

			if (!inRuns)
			{
				sets[id] = [.. numbers.Skip(first + 1).Take(numbers[first]).Select(index => items[index])];

				continue;
			}

			// How many items, then its runs: the number of the first item of each, and how many of
			// the items numbered after it follow.
			var set = new string[numbers[first++]];

			for (var filled = 0; filled < set.Length; first += 2)
				for (var item = numbers[first]; item <= numbers[first] + numbers[first + 1]; item++)
					set[filled++] = items[item];

			sets[id] = set;
		}

		return sets;

		static string Unescaped(string text)
		{
			var plain = new StringBuilder(text.Length);

			for (var at = 0; at < text.Length; at++)
			{
				if (text[at] != '\\')
				{
					plain.Append(text[at]);

					continue;
				}

				var escaped = text[++at];

				if (escaped == 'u')
				{
					plain.Append((char)int.Parse(text.Substring(at + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
					at += 4;
				}
				else
					plain.Append(escaped switch { 'r' => '\r', 'n' => '\n', 't' => '\t', '0' => '\0', _ => escaped });
			}

			return plain.ToString();
		}
	}
}
