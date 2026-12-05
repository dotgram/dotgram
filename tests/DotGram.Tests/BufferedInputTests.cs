using System;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

public sealed partial class BufferedInputTests
{
	[Fact]
	public void Large_buffered_parse_and_yield_share_machines_and_preserve_recovery()
	{
		var grammar = string.Join("\n", Enumerable.Range(0, 129)
			.Select(i => $"R{i} : @int = n: R{i + 1} => @(n + 1)")) +
			"\nR129 : @int = 'a' => @(1) | 'b' => @(2)\n" +
			"Row : @int = n: R0 & ';' => @(n)\n" +
			"Start : @int[] = Row* recover ';' => @(-1)\n" +
			"parse Start stream bytes\nparse Start as ReadRows stream bytes yield : @int";
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			BufferedInput = true, CSharpScanner = RoslynCSharpScanner.Instance,
		});
		EmittedCode.Quiet(result.Diagnostics);
		var source = Assert.Single(result.Sources).Text;
		var methods = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)
			.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>();
		Assert.Equal(2, methods.Count(method => method.Identifier.ValueText.StartsWith("MaterializeBuf")));
		var assembly = EmittedCode.Compile(source, declarationMembers: """
			public static int[] Read(bool bytes, bool yield)
			{
				var input = "a;!;b;";
				using var chars = new System.IO.StringReader(input);
				using var data = new System.IO.MemoryStream(System.Text.Encoding.ASCII.GetBytes(input));
				if (yield)
					return System.Linq.Enumerable.ToArray(bytes
						? ReadRows(data, initialBufferSize: 1, maxBufferedInputLength: 8)
						: ReadRows(chars, initialBufferSize: 1, maxBufferedInputLength: 8));
				return bytes ? ParseStart(data, initialBufferSize: 1) : ParseStart(chars, initialBufferSize: 1);
			}
			""");
		foreach (var bytes in new[] { false, true })
			foreach (var yield in new[] { false, true })
				Assert.Equal(new[] { 130, -1, 131 }, (int[])assembly.GetType("Grammar")!
					.GetMethod("Read")!.Invoke(null, [bytes, yield])!);
	}
	/// <summary>A record longer than the retention limit says what the limit was and what to change.</summary>
	[Theory]
	[InlineData(false, "characters")]
	[InlineData(true, "bytes")]
	public void Exceeding_the_retention_limit_names_it_and_says_to_raise_it(bool bytes, string unit)
	{
		var result = GramCompiler.Compile("""
			Row : @int = t: ['a'..'z']+ & ';' => @(t.Length)
			Rows : @int[] = Row*
			parse Rows as All stream bytes
			""", new GramCompilerOptions { BufferedInput = true, CSharpScanner = RoslynCSharpScanner.Instance });
		EmittedCode.Quiet(result.Diagnostics);
		var host   = EmittedCode.Compile(Assert.Single(result.Sources).Text).GetType("Grammar")!;
		var domain = bytes ? typeof(Stream) : typeof(TextReader);
		var input  = bytes
			? (object)new MemoryStream(System.Text.Encoding.ASCII.GetBytes("abcdefghij;"))
			: new StringReader("abcdefghij;");

		var thrown = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
			host.GetMethod("All", [domain, typeof(int?), typeof(int?)])!.Invoke(null, [input, 1, 4]));
		var error = Assert.IsType<IOException>(thrown.InnerException);

		Assert.Contains("more than 4 retained " + unit, error.Message, StringComparison.Ordinal);
		Assert.Contains("maxBufferedInputLength", error.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A lazy overload checks its buffer arguments when it is called, not at the first element.
	/// </summary>
	[Theory]
	[InlineData("Each", false, 0, 8)]
	[InlineData("Each", true, -1, 8)]
	[InlineData("Each", false, 4, 0)]
	[InlineData("Each", true, 4, -1)]
	[InlineData("Found", false, 0, 8)]
	[InlineData("Found", true, 4, -1)]
	public void A_lazy_overload_refuses_a_buffer_of_nothing_at_the_call(string method, bool bytes, int bufferSize, int maxRetained)
	{
		var result = GramCompiler.Compile("""
			Row : @int = t: ['a'..'z']+ & ';' => @(t.Length)
			Rows : @int[] = Row*
			parse Rows as Each stream bytes yield : @int
			find Row as Found stream bytes
			""", new GramCompilerOptions { BufferedInput = true, CSharpScanner = RoslynCSharpScanner.Instance });
		EmittedCode.Quiet(result.Diagnostics);
		var host   = EmittedCode.Compile(Assert.Single(result.Sources).Text).GetType("Grammar")!;
		var domain = bytes ? typeof(Stream) : typeof(TextReader);
		var input  = bytes ? (object)new MemoryStream(new byte[] { 97, 59 }) : new StringReader("a;");

		// The call alone, never enumerated: the refusal comes from the overload, not the iterator.
		var thrown = Assert.Throws<TargetInvocationException>(() =>
			host.GetMethod(method, [domain, typeof(int?), typeof(int?)])!.Invoke(null, [input, bufferSize, maxRetained]));
		var refused = Assert.IsType<ArgumentOutOfRangeException>(thrown.InnerException);
		Assert.Equal(bufferSize <= 0 ? "initialBufferSize" : "maxBufferedInputLength", refused.ParamName);
	}

	/// <summary>Bytes already in memory are read in place, and answer what the stream does.</summary>
	[Fact]
	public void Bytes_in_memory_read_as_the_stream_does()
	{
		var result = GramCompiler.Compile("""
			Row : @int = t: ['a'..'z']+ & ';' => @(t.Length)
			Rows : @int[] = Row*
			parse Rows as All stream bytes
			parse Rows as Each stream bytes yield : @int
			""", new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance });
		EmittedCode.Quiet(result.Diagnostics);
		var host  = EmittedCode.Compile(Assert.Single(result.Sources).Text).GetType("Grammar")!;
		var input = System.Text.Encoding.ASCII.GetBytes("ab;cde;f;");

		var streamed = (int[])host.GetMethod("All", [typeof(Stream), typeof(int?), typeof(int?)])!.Invoke(null, [new MemoryStream(input), null, null])!;
		Assert.Equal(new[] { 2, 3, 1 }, streamed);

		Assert.Equal(streamed, (int[])host.GetMethod("All", [typeof(byte[])])!.Invoke(null, [input])!);

		// A slice of a larger array: positions count from the slice, not from the array.
		var padded = System.Text.Encoding.ASCII.GetBytes("!!!ab;cde;f;!!");
		Assert.Equal(streamed, (int[])host.GetMethod("All", [typeof(ReadOnlyMemory<byte>)])!.Invoke(null, [new ReadOnlyMemory<byte>(padded, 3, input.Length)])!);

		var each = (System.Collections.Generic.IEnumerable<int>)host.GetMethod("Each", [typeof(byte[])])!.Invoke(null, [input])!;
		Assert.Equal(streamed, each.ToArray());

		var refused = Assert.Throws<TargetInvocationException>(() => host.GetMethod("All", [typeof(byte[])])!.Invoke(null, [null]));
		Assert.IsType<ArgumentNullException>(refused.InnerException);
	}

	/// <summary>A buffer parameter left null takes the grammar's default; a number is that call's own.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void A_null_buffer_parameter_takes_the_grammars_default(bool bytes)
	{
		var result = GramCompiler.Compile("""
			Row : @int = t: ['a'..'z']+ & ';' => @(t.Length)
			Rows : @int[] = Row*
			parse Rows as All stream bytes
			""", new GramCompilerOptions
		{
			BufferedInput = true, MaxRetained = 4, BufferSize = 2, CSharpScanner = RoslynCSharpScanner.Instance,
		});
		EmittedCode.Quiet(result.Diagnostics);
		var source = Assert.Single(result.Sources).Text;
		Assert.Contains("internal const int DefaultMaxBufferedInputLength = 4;", source, StringComparison.Ordinal);
		Assert.Contains("internal const int DefaultInitialBufferSize = 2;", source, StringComparison.Ordinal);

		var method = EmittedCode.Compile(source).GetType("Grammar")!
			.GetMethod("All", [bytes ? typeof(Stream) : typeof(TextReader), typeof(int?), typeof(int?)])!;
		object Input()
		{
			return bytes
			? new MemoryStream(System.Text.Encoding.ASCII.GetBytes("abcdefghij;"))
			: new StringReader("abcdefghij;");
		}

		// Null: the grammar's limit of four, which a record of ten exceeds.
		var thrown = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [Input(), null, null]));
		Assert.Contains("more than 4 retained", Assert.IsType<IOException>(thrown.InnerException).Message, StringComparison.Ordinal);

		// A number: this call's own, and the record fits.
		Assert.Equal(new[] { 10 }, (int[])method.Invoke(null, [Input(), null, 64])!);
	}

	/// <summary>Where the grammar says nothing, there is no limit.</summary>
	[Fact]
	public void Without_the_option_a_buffered_parse_has_no_limit()
	{
		var result = GramCompiler.Compile("Row = 'a'\nparse Row as All stream bytes",
			new GramCompilerOptions { BufferedInput = true, CSharpScanner = RoslynCSharpScanner.Instance });
		EmittedCode.Quiet(result.Diagnostics);
		var source = Assert.Single(result.Sources).Text;
		Assert.Contains("internal const int DefaultMaxBufferedInputLength = 2147483647;", source, StringComparison.Ordinal);
		Assert.Contains("internal const int DefaultInitialBufferSize = 4096;", source, StringComparison.Ordinal);
	}

	/// <summary>The attribute sets the defaults the generated class holds.</summary>
	[Fact]
	public void The_attribute_sets_the_defaults_the_generated_class_holds()
	{
		var run = GeneratorDriverTests.RunGenerator(
			"[DotGram.Gram(\"Row = 'a'\\nparse Row\", BufferedText = true, MaxBufferedInputLength = 16, InitialBufferSize = 8)]\npublic partial class Defaults;");
		var source = string.Join("\n", run.Results.SelectMany(one => one.GeneratedSources).Select(one => one.SourceText.ToString()));
		Assert.Contains("internal const int DefaultMaxBufferedInputLength = 16;", source, StringComparison.Ordinal);
		Assert.Contains("internal const int DefaultInitialBufferSize = 8;", source, StringComparison.Ordinal);
	}

	/// <summary>A limit or a capacity of nothing is refused where it is written.</summary>
	[Theory]
	[InlineData("MaxBufferedInputLength = 0")]
	[InlineData("InitialBufferSize = -1")]
	public void A_buffer_option_of_nothing_is_refused_where_it_is_written(string option)
	{
		var run = GeneratorDriverTests.RunGenerator(
			"[DotGram.Gram(\"Row = 'a'\\nparse Row\", BufferedText = true, " + option + ")]\npublic partial class Defaults;");
		var diagnostic = Assert.Single(run.Diagnostics, one => one.Id == "GRAM0009");
		Assert.Contains(option, diagnostic.GetMessage(), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Buffered_find_matches_contiguous_results_and_releases_completed_occurrences(bool bytes)
	{
		var compilation = GramCompiler.Compile("Item = ['0'..'9']+ & ';'\nfind Item", new GramCompilerOptions
		{
			BufferedInput = true, BufferedBytes = true,
		});
		EmittedCode.Quiet(compilation.Diagnostics);
		var assembly = EmittedCode.Compile(Assert.Single(compilation.Sources).Text);
		var text = string.Concat(Enumerable.Repeat("x12345;", 100));
		using var reader = new ShortReader(text, 1);
		using var stream = new ShortStream(System.Text.Encoding.ASCII.GetBytes(text));
		var method = assembly.GetType("Grammar")!.GetMethod("FindItem", [bytes ? typeof(Stream) : typeof(TextReader), typeof(int?), typeof(int?)])!;
		var result = (System.Collections.IEnumerable)method.Invoke(null, [bytes ? stream : reader, 2, 16])!;
		var matches = result.Cast<object>().ToArray();
		Assert.Equal(100, matches.Length);
		for (var i = 0; i < matches.Length; i++)
		{
			var match = matches[i];
			Assert.Equal(i * 7 + 1, Convert.ToInt32(match.GetType().GetProperty("Position")!.GetValue(match)));
			var value = match.GetType().GetProperty("Value")!.GetValue(match);
			Assert.Equal("12345;", bytes ? System.Text.Encoding.ASCII.GetString((byte[])value!) : (string)value!);
		}
	}

	[Theory]
	[InlineData("Item = 'a'*\nfind Item stream bytes", "ba", 3)]
	[InlineData("Item : @int = 'a'+ & 'b' => @(1)\nfind Item stream bytes", "aaaaxab", 1)]
	[InlineData("Item = 'a' & eof\nfind Item stream bytes", "aba", 1)]
	[InlineData("Item = ('a' & 'b' & 'c') | 'a'\nfind Item stream bytes", "ababc", 2)]
	public void Buffered_find_handles_empty_matches_eof_and_backtracking(string grammar, string input, int count)
	{
		var compilation = GramCompiler.Compile(grammar, new GramCompilerOptions { BufferedInput = true, CSharpScanner = RoslynCSharpScanner.Instance });
		EmittedCode.Quiet(compilation.Diagnostics);
		var assembly = EmittedCode.Compile(Assert.Single(compilation.Sources).Text);
		foreach (var bytes in new[] { false, true })
		{
			using var reader = new ShortReader(input, 1);
			using var stream = new ShortStream(System.Text.Encoding.ASCII.GetBytes(input));
			var method = assembly.GetType("Grammar")!.GetMethod("FindItem", [bytes ? typeof(Stream) : typeof(TextReader), typeof(int?), typeof(int?)])!;
			var result = (System.Collections.IEnumerable)method.Invoke(null, [bytes ? stream : reader, 1, 100])!;
			Assert.Equal(count, result.Cast<object>().Count());
		}
	}

	[Theory]
	[InlineData("Start = \"abcdef\" | \"abcxyz\"", "abcdef", "abcxyz", "abcxef")]
	[InlineData("Start = 'a'* & \"ab\"", "aaaab", "ab", "aaaa")]
	[InlineData("Start = ?=(\"abcdef\") & \"abc\" & \"def\" | \"abcxyz\"", "abcdef", "abcxyz", "abcde")]
	[InlineData("Start = ?!(\"abcdef\") & \"abc\" & any*", "abcxyz", "abcde", "abcdef")]
	[InlineData("Start = '(' & Start & ')' | 'x'", "(((x)))", "x", "((x)")]
	[InlineData("Start = \"ab\" & (\"cd\" | 'c') & 'd'", "abcd", "abcdd", "abc")]
	[InlineData("Start : @string = s: ['a'..'z']+ & '!' => @(s)", "abc!", "z!", "abc")]
	public void Refill_preserves_recognition_and_captures(string grammar, string first, string second, string invalid)
	{
		var compilation = GramCompiler.Compile(grammar + "\nparse Start stream", new GramCompilerOptions
		{
			CSharpScanner = RoslynCSharpScanner.Instance, Carrier = CarrierKind.Deferred,
		});
		EmittedCode.Quiet(compilation.Diagnostics);
		var source = Assert.Single(compilation.Sources).Text;
		var assembly = EmittedCode.Compile(source);
		foreach (var input in new[] { first, second, invalid, "" })
		{
			var expected = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);
			for (var split = 1; split <= input.Length + 1; split++)
			{
				using var reader = new ShortReader(input, split);
				var actual = Read(assembly, reader, 2);
				Assert.Equal(expected.IsSuccess, actual.Success);
				Assert.Equal(expected.Position, actual.Position);
				if (expected.IsSuccess) Assert.Equal(expected.Value, actual.Value);
				// And what it says about a refusal, which is the fourth thing a match carries.
				Assert.Equal(expected.Error, actual.Error);
				Assert.False(reader.Disposed);
			}
		}
	}

	/// <summary>
	/// A publication whose string form is read by methods is read by methods over a buffer too,
	/// and answers as the string form does however the input arrives.
	/// </summary>
	[Theory]
	[InlineData(
		"Start = Item & (',' & Item)*\nItem = Word & '=' & Word | Word\nWord = ['a'..'z']+",
		new[] { "a", "a=b", "a,b=c,d", "ab=cd,ef", "a=", "a,,b", "", "=" })]
	[InlineData(
		"Start : @string = n: Name & '!' => @(n) | n: Name & '?' => @(n + \"?\")\nName : @string = t: ['a'..'z']+ & ('.' & ['a'..'z']+)* => @(t)",
		new[] { "ab!", "ab.cd?", "ab.", "ab.cd", "ab!!", "a.b.c!", "" }, false)]
	public void A_buffered_form_is_read_by_the_reader_the_string_form_is_read_by(string grammar, string[] inputs, bool sameMessage = true)
	{
		var compilation = GramCompiler.Compile(grammar + "\nparse Start stream", new GramCompilerOptions
		{
			CSharpScanner = RoslynCSharpScanner.Instance, Carrier = CarrierKind.Deferred,
		});
		EmittedCode.Quiet(compilation.Diagnostics);
		var source = Assert.Single(compilation.Sources).Text;

		Assert.Contains("private ref struct ReaderBuf_DotGram_", source, StringComparison.Ordinal);

		var assembly = EmittedCode.Compile(source);
		foreach (var input in inputs)
		{
			var expected = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);
			for (var split = 1; split <= input.Length + 1; split++)
			{
				using var reader = new ShortReader(input, split);
				var actual = Read(assembly, reader, 1);
				Assert.True(expected.IsSuccess == actual.Success, $"\"{input}\" split {split}: {expected.IsSuccess} against {actual.Success}");
				Assert.Equal(expected.Position, actual.Position);
				if (expected.IsSuccess) Assert.Equal(expected.Value, actual.Value);

				// And what it says, where the two forms say the same. Where they do not, the difference
				// is held exactly by A_buffered_reading_expects_less_than_the_string_one rather than
				// passed over here.
				if (sameMessage) Assert.Equal(expected.Error, actual.Error);
			}
		}
	}

	/// <summary>
	/// A buffered reading says less than the string one about what it expected, and this holds
	/// it to exactly how much less.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Found by holding the message in the differential (critic, Q20). The two readings agree on
	/// the outcome, the position and the value, and on the sentence — but where a repetition
	/// inside a called rule could have turned again, the string reading names what that turn
	/// would have accepted and the buffered reading does not.
	/// </para>
	/// <para>
	/// Why. A repetition whose turn begins with a known character is read through a door: the
	/// character is looked at, and where it cannot begin a turn the turn is not read at all. A
	/// turn that was not read says nothing about what would have ended it, so the door is put
	/// under <c>failure.Quiet</c> — a quiet reading takes it, a recording one reads the turn and
	/// records what it wanted. That condition is emitted only where the machine HAS a quiet
	/// reading; a buffered or streamed machine has none, because it cannot read its input twice,
	/// so its door stands unconditionally and the turn is never read.
	/// </para>
	/// <para>
	/// It is not fixed, and the reason is worth as much as the cause. Taking the door away where
	/// every reading records does not make the two agree: the string rendering of the same
	/// grammar also takes an unconditional door wherever its own analysis says the rule records
	/// nothing — read as a scan, or reached by the seam — and those flags differ between the two
	/// machines of one grammar by construction. Built and measured: the difference then appears
	/// in the other direction, the buffered reading naming more than the string one. So the two
	/// forms name sound sets of different width, neither covering the other, which is what
	/// docs/syntax.md §7.5 now says. The outcome, the position and the value are held equal
	/// above; only this is not.
	/// </para>
	/// </remarks>
	[Fact]
	public void A_buffered_reading_expects_less_than_the_string_one()
	{
		var compilation = GramCompiler.Compile(
			"""
			Start : @string = n: Name & '!' => @(n) | n: Name & '?' => @(n + "?")
			Name : @string = t: ['a'..'z']+ & ('.' & ['a'..'z']+)* => @(t)
			parse Start stream
			""",
			new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance, Carrier = CarrierKind.Deferred });

		EmittedCode.Quiet(compilation.Diagnostics);

		var assembly = EmittedCode.Compile(Assert.Single(compilation.Sources).Text);

		// The turn that could have followed is named by one and not by the other, at the end of the
		// input and away from it alike.
		foreach (var input in new[] { "ab.cd", "ab.cdX" })
		{
			var whole = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

			Assert.Equal("Expected '.', '!' or '?'.", whole.Error);

			for (var split = 1; split <= input.Length + 1; split++)
			{
				using var reader = new ShortReader(input, split);

				var buffered = Read(assembly, reader, 2);

				Assert.Equal(whole.IsSuccess, buffered.Success);
				Assert.Equal(whole.Position, buffered.Position);
				Assert.Equal("Expected '!' or '?'.", buffered.Error);
			}
		}
	}

	/// <summary>
	/// The same difference after a rule the string reading scans first: an item that matched gives back what it would
	/// have taken next (docs/syntax.md §7.5), and the repetition after it is then tried behind its door and names the
	/// comma; the buffered reading, whose door stands, does not.
	/// </summary>
	[Fact]
	public void A_buffered_reading_expects_less_after_an_item_that_matched()
	{
		var compilation = GramCompiler.Compile(
			"Start = Item & (',' & Item)*\nItem = Word & '=' & Word | Word\nWord = ['a'..'z']+\nparse Start stream",
			new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance, Carrier = CarrierKind.Deferred });

		EmittedCode.Quiet(compilation.Diagnostics);

		var assembly = EmittedCode.Compile(Assert.Single(compilation.Sources).Text);
		var whole    = EmittedCode.Match(assembly, "Grammar", "TryParseStart", "a=b=c");

		Assert.Equal("Expected ',' or end of input.", whole.Error);

		for (var split = 1; split <= "a=b=c".Length + 1; split++)
		{
			using var reader = new ShortReader("a=b=c", split);

			var buffered = Read(assembly, reader, 1);

			Assert.Equal(whole.IsSuccess, buffered.Success);
			Assert.Equal(whole.Position, buffered.Position);
			Assert.Equal("Expected end of input.", buffered.Error);
		}
	}

	/// <summary>The same over bytes: a stream read by the reader answers as the string does.</summary>
	[Fact]
	public void A_byte_stream_is_read_by_the_reader_the_string_form_is_read_by()
	{
		var compilation = GramCompiler.Compile(
			"Start = Item & (',' & Item)*\nItem = Word & \"==\" & Word | Word\nWord = ['a'..'z']+\nparse Start stream bytes",
			new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance, Carrier = CarrierKind.Deferred });
		EmittedCode.Quiet(compilation.Diagnostics);
		var source = Assert.Single(compilation.Sources).Text;

		Assert.Contains("private ref struct ReaderBufBytes_DotGram_ParseStart", source, StringComparison.Ordinal);

		var assembly = EmittedCode.Compile(source);
		var parse = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(Stream), typeof(int?), typeof(int?)])!;
		foreach (var input in new[] { "a", "a==b", "a,b==c,d", "ab==cd,ef", "a==", "a=b", "a,,b", "", "==" })
		{
			var expected = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);
			var bytes = System.Text.Encoding.ASCII.GetBytes(input);
			for (var split = 1; split <= input.Length + 1; split++)
			{
				using var stream = new ChunkedStream(bytes, split);
				var match = parse.Invoke(null, [stream, 1, int.MaxValue])!;
				object? Get(string property)
				{
					return match.GetType().GetProperty(property)!.GetValue(match);
				}

				Assert.True(expected.IsSuccess == (bool)Get("IsSuccess")!, $"\"{input}\" split {split}");
				Assert.Equal(expected.Position, (long)Get("Position")!);
			}
		}
	}

	/// <summary>
	/// A reading that can reach itself stays on the engine over a buffer, and says why: its
	/// string form is read by methods, and the two forms are two renderings.
	/// </summary>
	[Fact]
	public void A_buffered_form_left_on_the_engine_says_why()
	{
		var compilation = GramCompiler.Compile(
			"Start = '(' & Start & ')' | Item\nItem = Word & '=' & Word | Word\nWord = ['a'..'z']+\nparse Start stream",
			new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance, Carrier = CarrierKind.Deferred });
		var told = Assert.Single(compilation.Diagnostics, one => one.Id == GramCompiler.BufferedOnEngine);

		Assert.Equal(GramSeverity.Info, told.Severity);
		Assert.Contains("can reach itself", told.Message, StringComparison.Ordinal);

		var source = Assert.Single(compilation.Sources).Text;

		Assert.DoesNotContain("ReaderBuf", source, StringComparison.Ordinal);
		Assert.Contains("private ref struct Reader_DotGram", source, StringComparison.Ordinal);
	}

	sealed class ChunkedStream(byte[] bytes, int chunk) : MemoryStream(bytes)
	{
		public override int Read(byte[] buffer, int offset, int count)
		{
			return base.Read(buffer, offset, Math.Min(count, chunk));
		}
	}

	[Fact]
	public void Guards_are_not_reexecuted_for_each_refill()
	{
		var compilation = GramCompiler.Compile("""
			Start : @int = x: Item & when @(Check(x)) & "abcdefghijk" => @(x)
			Item : @int = 'x' => @(42)
			parse Start
			""", new GramCompilerOptions { BufferedInput = true, CSharpScanner = RoslynCSharpScanner.Instance });
		EmittedCode.Quiet(compilation.Diagnostics);
		var assembly = EmittedCode.Compile(compilation.Sources.Single().Text, declarationMembers:
			"public static int Calls; static bool Check(int value) { Calls++; return value == 42; }");
		Assert.True(Read(assembly, new ShortReader("xabcdefghijk", 1), 2).Success);
		Assert.Equal(1, assembly.GetType("Grammar")!.GetField("Calls")!.GetValue(null));
	}

	[Fact]
	public void Limit_is_distinct_from_eof_and_reader_need_not_implement_peek()
	{
		var compilation = GramCompiler.Compile("Start = any*\nparse Start stream");
		EmittedCode.Quiet(compilation.Diagnostics);
		var assembly = EmittedCode.Compile(compilation.Sources.Single().Text);
		Assert.True(Read(assembly, new ShortReader("abc", 1), 2, 3).Success);
		var error = Assert.Throws<TargetInvocationException>(() => Read(assembly, new ShortReader("abcd", 1), 2, 3));
		Assert.IsType<IOException>(error.InnerException);
	}

	[Fact]
	public void Default_has_no_buffered_infrastructure()
	{
		var compilation = GramCompiler.Compile("Start = \"abc\"\nparse Start");
		Assert.DoesNotContain("BufferedText_DotGram", compilation.Sources.Single().Text);
	}

	[Theory]
	[InlineData("Start = any*", false)]
	[InlineData("Start = \"ABC\" & any* | \"XYZ\"", false)]
	[InlineData("Start = any*", true)]
	public void Bytes_are_preserved_without_decoding(string grammar, bool option)
	{
		var compilation = GramCompiler.Compile(grammar + "\nparse Start" + (option ? "" : " stream bytes"),
			new GramCompilerOptions { BufferedBytes = option });
		EmittedCode.Quiet(compilation.Diagnostics);
		var assembly = EmittedCode.Compile(compilation.Sources.Single().Text);
		var input = new byte[] { 65, 66, 67 }.Concat(Enumerable.Range(0, 256).Select(i => (byte)i)).ToArray();
		using var stream = new ShortStream(input);
		var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(Stream), typeof(int?), typeof(int?)])!.Invoke(null, [stream, 2, int.MaxValue])!;
		Assert.True((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);
		Assert.Equal(input, (byte[])match.GetType().GetProperty("Value")!.GetValue(match)!);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Proven_dead_prefix_is_reused_without_growing_with_input(bool bytes)
	{
		var compilation = GramCompiler.Compile("""
			Start : @int = "ab"* & '!' => @(42)
			parse Start
			""", new GramCompilerOptions
		{
			BufferedInput = !bytes, BufferedBytes = bytes, CSharpScanner = RoslynCSharpScanner.Instance,
		});
		EmittedCode.Quiet(compilation.Diagnostics);
		var source = compilation.Sources.Single().Text;
		Assert.Contains("text.ReleaseBefore(p);", source);
		var assembly = EmittedCode.Compile(source);
		foreach (var suffix in new[] { "!", "x", "a!" })
		{
			var text = string.Concat(Enumerable.Repeat("ab", 10000)) + suffix;
			var expected = EmittedCode.Match(assembly, "Grammar", "TryParseStart", text);
			using var input = bytes ? (IDisposable)new ShortStream(System.Text.Encoding.ASCII.GetBytes(text)) : new ShortReader(text, 1);
			var inputType = bytes ? typeof(Stream) : typeof(TextReader);
			var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [inputType, typeof(int?), typeof(int?)])!.Invoke(null, [input, 7, 7])!;
			Assert.Equal(expected.IsSuccess, match.GetType().GetProperty("IsSuccess")!.GetValue(match));
			Assert.Equal(expected.Position, match.GetType().GetProperty("Position")!.GetValue(match));
			if (expected.IsSuccess) Assert.Equal(42, match.GetType().GetProperty("Value")!.GetValue(match));
		}
	}

	[Fact]
	public void Named_compilations_inherit_and_can_disable_buffered_forms()
	{
		var host = """"
			using DotGram;
			[Gram("Start = any*\nparse Start", BufferedText = true, BufferedBytes = true)]
			[GramParserVariant("Inherited")]
			[GramParserVariant("Plain", BufferedText = false, BufferedBytes = false)]
			public partial class Grammar { }
			"""";
		var assembly = GeneratorDriverTests.Build(host);
		Assert.NotNull(assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(TextReader), typeof(int?), typeof(int?)]));
		Assert.NotNull(assembly.GetType("Grammar+Inherited")!.GetMethod("TryParseStart", [typeof(Stream), typeof(int?), typeof(int?)]));
		Assert.Null(assembly.GetType("Grammar+Plain")!.GetMethod("TryParseStart", [typeof(TextReader), typeof(int?), typeof(int?)]));
		Assert.Null(assembly.GetType("Grammar+Plain")!.GetMethod("TryParseStart", [typeof(Stream), typeof(int?), typeof(int?)]));
	}

	[Fact]
	public void Explicit_buffered_input_materializes_even_when_legacy_streaming_is_available()
	{
		var grammar = """
			Start : @string[] = Row* recover eol => @("!" + parserText)
			Row : @string = text: ['a'..'z']+ & eol => @(text)
			parse Start stream
			""";
		var options = new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance };
		var compilation = GramCompiler.Compile(grammar, options);
		EmittedCode.Quiet(compilation.Diagnostics);
		var assembly = EmittedCode.Compile(compilation.Sources.Single().Text, declarationMembers: """
			public static string[] Whole(System.IO.TextReader input) => ParseStart(input, initialBufferSize: 2);
			public static string[] Default(System.IO.TextReader input) => ParseStart(input);
			""");
		Assert.Null(assembly.GetType("Grammar")!.GetMethod("ParseStart", [typeof(TextReader)]));
		Assert.Equal(typeof(string[]), assembly.GetType("Grammar")!.GetMethod("Default")!.ReturnType);
		var input = "abc\r\n123\r\nxyz\n";
		var expected = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);
		var actual = Read(assembly, new ShortReader(input, 1), 2);
		Assert.Equal(expected.IsSuccess, actual.Success);
		Assert.Equal((string[])expected.Value!, (string[])actual.Value!);
		Assert.Equal(expected.Error, actual.Error);
		Assert.Equal(new[] { "abc", "xyz" }, (string[])assembly.GetType("Grammar")!.GetMethod("Whole")!
			.Invoke(null, [new StringReader("abc\r\nxyz\n")])!);
		var original = EmittedCode.Compile(GramCompiler.Compile(grammar.Replace(" stream", ""), options).Sources.Single().Text);
		Assert.NotNull(original.GetType("Grammar")!.GetMethod("ParseStart", [typeof(TextReader)]));
		Assert.Equal(new[] { "abc", "xyz" }, (string[])assembly.GetType("Grammar")!
			.GetMethod("Default")!.Invoke(null, [new StringReader("abc\r\nxyz\n")])!);
	}

	[Fact]
	public void Input_type_selects_the_public_overload()
	{
		var compilation = GramCompiler.Compile("Start = any*\nparse Start",
			new GramCompilerOptions { BufferedInput = true, BufferedBytes = true });
		EmittedCode.Quiet(compilation.Diagnostics);
		var assembly = EmittedCode.Compile(compilation.Sources.Single().Text, declarationMembers: """
			public static bool Check()
			{
				using var chars = new System.IO.StringReader("abc");
				using var bytes = new System.IO.MemoryStream(new byte[] { 0, 255 });
				using var tryChars = new System.IO.StringReader("abc");
				using var tryBytes = new System.IO.MemoryStream(new byte[] { 0, 255 });
				return ParseStart("abc") == "abc" && ParseStart(chars) == "abc" &&
					ParseStart(bytes)[1] == 255 && TryParseStart(tryChars).IsSuccess &&
					TryParseStart(tryBytes).Value[0] == 0;
			}
			""");
		Assert.Equal(true, assembly.GetType("Grammar")!.GetMethod("Check")!.Invoke(null, null));
	}

	/// <summary>
	/// A search over a buffer reads on a block at a time until it finds a stop or the input ends,
	/// and answers in positions of the input, not of the block — for characters and for bytes.
	/// A stop beyond the retention limit is the limit's IOException, as a reading would be.
	/// </summary>
	[Fact]
	public void A_buffer_searches_across_the_blocks_it_reads()
	{
		var compilation = GramCompiler.Compile("Start = any*\nparse Start",
			new GramCompilerOptions { BufferedInput = true, BufferedBytes = true });
		EmittedCode.Quiet(compilation.Diagnostics);
		var assembly = EmittedCode.Compile(compilation.Sources.Single().Text, declarationMembers: """
			public static string Chars()
			{
				using var text = new BufferedText_DotGram(new System.IO.StringReader("abcdef|ghi;jk"), 2, 100);
				return string.Join(",", text.IndexOf(0, '|'), text.IndexOf(0, ';', '|'), text.IndexOf(7, ';'),
					text.IndexOf(0, 'x', 'y', 'f'), text.IndexOf(0, System.MemoryExtensions.AsSpan("xyz;")),
					text.IndexOf(7, 'x'), text.End);
			}

			public static string Bytes()
			{
				using var text = new BufferedBytes_DotGram(new System.IO.MemoryStream(System.Text.Encoding.ASCII.GetBytes("abcdef|ghi;jk")), 2, 100);
				return string.Join(",", text.IndexOf(0, (byte)'|'), text.IndexOf(0, (byte)';', (byte)'|'), text.IndexOf(7, (byte)';'),
					text.IndexOf(0, (byte)'x', (byte)'y', (byte)'f'), text.IndexOf(0, new byte[] { (byte)'x', (byte)'y', (byte)'z', (byte)';' }),
					text.IndexOf(7, (byte)'x'), text.End);
			}

			public static int Beyond()
			{
				using var text = new BufferedText_DotGram(new System.IO.StringReader("aaaaaaaa|"), 2, 4);
				return text.IndexOf(0, '|');
			}
			""");
		var grammar = assembly.GetType("Grammar")!;
		Assert.Equal("6,6,10,5,10,-1,13", grammar.GetMethod("Chars")!.Invoke(null, null));
		Assert.Equal("6,6,10,5,10,-1,13", grammar.GetMethod("Bytes")!.Invoke(null, null));
		var raised = Assert.Throws<TargetInvocationException>(() => grammar.GetMethod("Beyond")!.Invoke(null, null));
		Assert.IsType<IOException>(raised.InnerException);
	}

	[Theory]
	[InlineData("Start : @string = 'a' => @(parserInput)\nparse Start stream")]
	[InlineData("Start = '\\u0400'\nparse Start stream bytes")]
	public void Unsupported_forms_report_a_diagnostic(string grammar)
	{
		var compilation = GramCompiler.Compile(grammar, new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance });
		Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Id == GramCompiler.BufferedUnsupported && diagnostic.Severity == GramSeverity.Error);
	}

	/// <summary>
	/// A type the grammar builds from a raw capture has nothing to take it in over bytes: its
	/// member is a <c>string</c>, and a raw capture of the byte form is a
	/// <c>ReadOnlySpan&lt;byte&gt;</c> that nothing decodes (§6.3). The byte form is refused at
	/// the publication, naming the rule and the capture, where it used to be written as a
	/// constructor call the consumer's compiler refused (CS1503). A type built from captures of
	/// rules that declare their own types is read over bytes as before.
	/// </summary>
	[Theory]
	[InlineData("Start = c: ['a'..'z']+", "Start", "c")]
	[InlineData("Start = { c: ['a'..'z']+ } & ';'", "Start", "c")]
	[InlineData("Inner = c: ['a'..'z']+\nStart = Inner & ';' & eof", "Inner", "c")]
	[InlineData("Inner = word: ['a'..'z']+\nStart = v: Inner+ & eof", "Inner", "word")]
	[InlineData("Inner = n: Count & d: ['a'..'z']*\nCount : @int = ['0'..'9'] => @(1)\nStart = Inner & eof", "Inner", "d")]
	[InlineData("Inner : @int = c: ['a'..'z']+ => @(c.Length)\nOuter = n: Inner\nStart = v: Outer & ';' & eof", null, null)]
	public void A_type_the_grammar_builds_from_a_raw_capture_is_refused_over_bytes(string rules, string? rule, string? capture)
	{
		var grammar     = rules + "\nparse Start stream bytes";
		var compilation = GramCompiler.Compile(grammar, new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance });

		if (rule is null)
		{
			EmittedCode.Quiet(compilation.Diagnostics);
			EmittedCode.Compile(compilation.Sources.Single().Text);

			return;
		}

		var refused = Assert.Single(compilation.Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal(GramCompiler.BufferedUnsupported, refused.Id);
		Assert.Equal(grammar.IndexOf("parse Start", StringComparison.Ordinal), refused.Position);
		Assert.Contains($"'{rule}'", refused.Message, StringComparison.Ordinal);
		Assert.Contains($"'{capture}'", refused.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void Byte_machine_materializes_typed_rule_captures()
	{
		var compilation = GramCompiler.Compile("""
			Start : @int[] = items: Item+ => @(items)
			Item : @int = "ab" => @(1) | "cd" => @(2)
			parse Start stream bytes
			""", new GramCompilerOptions { PartSize = 1, CSharpScanner = RoslynCSharpScanner.Instance });
		EmittedCode.Quiet(compilation.Diagnostics);
		var source = compilation.Sources.Single().Text;
		var assembly = EmittedCode.Compile(source);
		using var input = new ShortStream(System.Text.Encoding.ASCII.GetBytes("abcdab"));
		var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(Stream), typeof(int?), typeof(int?)])!.Invoke(null, [input, 1, 100])!;
		Assert.True((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);
		Assert.Equal(new[] { 1, 2, 1 }, (int[])match.GetType().GetProperty("Value")!.GetValue(match)!);
	}

	[Theory]
	[InlineData("Start : @int = text: ['0'..'9']+ => @(ToInt(text))", "123", 123)]
	[InlineData("Start : @int = (text: ['0'..'9'] & ','?)+ => @(ToInt(text))", "1,2,3", 123)]
	[InlineData("Start : @int = text: ['0'..'9']* => @(ToInt(text))", "", 0)]
	[InlineData("Start : @int = text: ['0'..'9']+ & ('x' | 'y') => @(ToInt(text))", "123y", 123)]
	[InlineData("Start : @int = (text: ['0'..'9']+)? => @(ToInt(text))", "", 0)]
	[InlineData("Start : @int = ['0'..'9']+ => @(ToInt(parserText))", "123", 123)]
	[InlineData("Start : @int = text: ['0'..'9']+ & when @(ToInt(text) > 0) => @(ToInt(text))", "123", 123)]
	[InlineData("Start : @int = ((text: ['0'..'9']+ & 'x') | (text: ['0'..'9']+ & 'y')) => @(ToInt(text))", "123y", 123)]
	[InlineData("Start : @int = n: Number & '!' => @(n)\nNumber : @int = text: ['0'..'9']+ => @(ToInt(text))", "123!", 123)]
	[InlineData("Start : @int = text: ('\\u0000' & '\\u00ff') => @(ToInt(text))", "\0\u00ff", -273)]
	public void Actions_receive_native_spans(string grammar, string input, int expected)
	{
		foreach (var partSize in new[] { 1, 500 })
		foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Deferred, CarrierKind.Immediate })
		{
			var compilation = GramCompiler.Compile(grammar + "\nparse Start stream bytes", new GramCompilerOptions
			{
				BufferedInput = true, SpanCaptures = true, PartSize = partSize, Carrier = carrier, CSharpScanner = RoslynCSharpScanner.Instance,
			});
			EmittedCode.Quiet(compilation.Diagnostics);
			var source = compilation.Sources.Single().Text;
			Assert.Contains("ReadOnlySpan<byte>", source);
			Assert.Contains("ReadOnlySpan<char> text", source);
			var assembly = EmittedCode.Compile(source, declarationMembers: """
				static int ToInt(System.ReadOnlySpan<char> text)
				{
					int result = 0;
					for (var i = 0; i < text.Length; i++) result = checked(result * 10 + text[i] - '0');
					return result;
				}
				static int ToInt(System.ReadOnlySpan<byte> text)
				{
					int result = 0;
					for (var i = 0; i < text.Length; i++) result = checked(result * 10 + text[i] - (byte)'0');
					return result + 1000;
				}
				""");
			Assert.Equal(expected, EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).Value);
			Assert.Equal(expected, Read(assembly, new ShortReader(input, 1), 1).Value);
			using var bytes = new ShortStream(input.Select(c => checked((byte)c)).ToArray());
			var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(Stream), typeof(int?), typeof(int?)])!.Invoke(null, [bytes, 1, 100])!;
			Assert.True((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);
			Assert.Equal(expected + 1000, match.GetType().GetProperty("Value")!.GetValue(match));
		}
	}

	[Fact]
	public void Span_option_is_inherited_and_removes_string_capture_allocations()
	{
		var assembly = GeneratorDriverTests.Build(""""
			using DotGram;
			[Gram("Start : @int = text: ['0'..'9']+ => @(ToInt(text))\nparse Start", UseSpanCaptures = true, BufferedBytes = true)]
			[GramParserVariant("Plain", UseSpanCaptures = false, BufferedBytes = false)]
			public partial class Grammar
			{
				static int ToInt(System.ReadOnlySpan<char> text) => text.Length;
				static int ToInt(System.ReadOnlySpan<byte> text) => text.Length;
				public static long Allocated(bool spans)
				{
					for (var i = 0; i < 1000; i++) { ParseStart("123"); Plain.ParseStart("123"); }
					var before = System.GC.GetAllocatedBytesForCurrentThread();
					var total = 0;
					for (var i = 0; i < 1000; i++) total += spans ? ParseStart("123") : Plain.ParseStart("123");
					var allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
					if (total != 3000) throw new System.InvalidOperationException();
					return allocated;
				}
			}
			"""");
		var measure = assembly.GetType("Grammar")!.GetMethod("Allocated")!;
		Assert.Equal(0L, (long)measure.Invoke(null, [true])!);
		Assert.True((long)measure.Invoke(null, [false])! >= 32000);
	}
}
