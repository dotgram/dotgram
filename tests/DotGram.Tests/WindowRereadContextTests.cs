using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A reading through a window that ran into the end of what the window holds is made again once it
/// holds more. Over a context with a <c>Mark()</c> and a <c>Rollback</c> (GRAM5013, §7.7) that second
/// reading begins from the context the first began from, so what the guards wrote during the first is
/// not written twice: the reader forms leave the context as the string forms do.
/// </summary>
public sealed class WindowRereadContextTests
{
	/// <summary>A guard counts the rows into the context and a construction reads the count.</summary>
	const string Rows =
		"context : @Ctx\n" +
		"Rows  : @int[] = r: Row* & eof => @(r)\n" +
		"Row   : @int = v: Value & when @((context.N = context.N + 1) > 0) & ';' => @(v)\n" +
		"Value : @int = 'a'+ => @(context.N)\n" +
		"parse Rows\n" +
		"find Row\n";

	/// <summary>The same over lines.</summary>
	const string Lines =
		"context : @Ctx\n" +
		"Feed  : @int[] = r: Row* & eof => @(r)\n" +
		"Row   : @int = v: Value & when @((context.N = context.N + 1) > 0) & eos => @(v)\n" +
		"Value : @int = 'a'+ => @(context.N)\n" +
		"parse Feed\n";

	static readonly Dictionary<string, Type> Built = [];

	/// <summary>
	/// The grammar built through the generator, where the symbol resolver finds the context's
	/// <c>Mark()</c> and <c>Rollback</c>.
	/// </summary>
	static Type Grammar(string grammar)
	{
		lock (Built)
		{
			if (Built.TryGetValue(grammar, out var found))
				return found;

			var assembly = GeneratorDriverTests.Build(
				"public sealed class Ctx { public int N; public int Mark() { return N; } public void Rollback(int mark) { N = mark; } }\n" +
				"[DotGram.Gram(\"" + grammar.Replace("\n", "\\n", StringComparison.Ordinal) + "\")]\n" +
				"public static partial class Counted { }\n");

			return Built[grammar] = assembly.GetType("Counted")!;
		}
	}

	[Theory]
	[InlineData("a;aa;a;")]
	[InlineData("a;")]
	[InlineData("aaaa;a;aaa;aa;a;aaaaa;")]
	public void A_reader_form_leaves_the_context_as_the_string_form_does(string input)
	{
		var rows = input.Count(static c => c == ';');

		foreach (var dribbled in new[] { false, true })
		{
			var (parsed, parsedN) = Read(Rows, "ParseRows", Reader(input, dribbled));
			var (found, foundN)   = Read(Rows, "FindRow",   Reader(input, dribbled));

			// Each element is built as it is handed over, after its own guard and before the next one's.
			Assert.Equal(Enumerable.Range(1, rows), parsed);
			Assert.Equal(rows, parsedN);
			Assert.Equal(Enumerable.Range(1, rows), found);
			Assert.Equal(rows, foundN);
		}

		var (whole, wholeN) = Read(Rows, "ParseRows", input);

		Assert.Equal(Enumerable.Repeat(rows, rows), whole);
		Assert.Equal(rows, wholeN);
	}

	[Theory]
	[InlineData("a\naa\na\n")]
	[InlineData("a\n")]
	[InlineData("aaaa\na\naaa\naa\na\naaaaa\n")]
	public void A_reader_of_lines_leaves_the_context_as_the_lines_do(string input)
	{
		var rows  = input.Count(static c => c == '\n');
		var lines = input.Split('\n')[..^1];

		foreach (var dribbled in new[] { false, true })
		{
			var (parsed, parsedN) = Read(Lines, "ParseFeed", Reader(input, dribbled));

			Assert.Equal(Enumerable.Range(1, rows), parsed);
			Assert.Equal(rows, parsedN);
		}

		var (sequence, sequenceN) = Read(Lines, "ParseFeed", lines.AsEnumerable().Select(static line => line));

		Assert.Equal(Enumerable.Range(1, rows), sequence);
		Assert.Equal(rows, sequenceN);
	}

	static TextReader Reader(string input, bool dribbled)
	{
		return dribbled ? new Dribbled(input) : new StringReader(input);
	}

	static (List<int> Values, int N) Read(string grammar, string name, object input)
	{
		var host    = Grammar(grammar);
		var ctxType = host.Assembly.GetType("Ctx")!;
		var context = Activator.CreateInstance(ctxType)!;
		var method  = host.GetMethods().Single(one => one.Name == name &&
			one.GetParameters() is [{ } first, { ParameterType.Name: "Ctx" }] && first.ParameterType.IsInstanceOfType(input));
		var result  = method.Invoke(null, [input, context])!;
		var values  = new List<int>();

		foreach (var item in result as IEnumerable ?? new object[] { result })
			values.AddRange(item switch
			{
				int one => [one],
				int[] many => many,
				_ => [(int)item.GetType().GetProperty("Value")!.GetValue(item)!],
			});

		return (values, (int)ctxType.GetField("N")!.GetValue(context)!);
	}

	/// <summary>A reader that never hands over more than one character at a read, so that the window ends inside every row.</summary>
	sealed class Dribbled(string text) : TextReader
	{
		readonly StringReader _inner = new(text);

		public override int Peek()
		{
			return _inner.Peek();
		}

		public override int Read()
		{
			return _inner.Read();
		}

		public override int Read(char[] buffer, int index, int count)
		{
			return _inner.Read(buffer, index, Math.Min(count, 1));
		}

		public override int Read(Span<char> buffer)
		{
			return _inner.Read(buffer.Length > 1 ? buffer[..1] : buffer);
		}
	}
}
