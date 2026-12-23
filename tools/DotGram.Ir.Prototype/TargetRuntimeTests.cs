using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

using DotGram.Web;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// The product's target runtimes (src/DotGram/Targets) end to end: the JSON grammar of DotGram.Web
/// lowered and printed by this prototype, in JavaScript (as TypeScript with its types stripped) and
/// in C, its readings answered through the runtimes' match, refusal sentence and thrown message, over
/// nst/JSONTestSuite and inputs with text beyond ASCII. Outcome, position, length and value are held
/// to the shipped C# parser's everywhere. The words of a refusal are held to what the C# parser's own
/// <c>Match&lt;T&gt;.Error</c> says over the sets the reading recorded, everywhere; to the shipped parser's
/// words where the tree records the sets that parser does (all but <see cref="WordedOtherwise"/>); and
/// the thrown message to the words with where. The C parser is read from UTF-8, its positions in bytes,
/// and from UTF-16, in units; the suite's files that are not UTF-8 are refused where .NET's strict
/// decoder stops. The cases of tests/Targets/refusal-words.txt, which the runtimes' own tests read, are
/// held to the C# parser's words too.
/// </summary>
/// <remarks>
/// What prints and reads here is the prototype's: its printer and its runtime under the product's
/// edge. What is held is the edge the product's printer will print against, before that printer exists.
/// </remarks>
public sealed class TargetRuntimeTests
{
	const string Rule = "JsonText";

	static IrProgram Json => Reading.Program(Graphs.WebGrammar("Rfc8259.cs"));

	/// <summary>What a parser answered, or what the C# parser answers, for one input.</summary>
	sealed record Answer(string Outcome, long Position, long Length, string? Value, string? Error, string? Message);

	/// <summary>The JSON corpus HostTests reads, and text beyond ASCII before and inside a refusal.</summary>
	static List<(string Name, string Text)> Corpus()
	{
		var corpus = HostTests.JsonCorpus();

		corpus.Add(("empty", ""));
		corpus.Add(("open array", "[1,"));
		corpus.Add(("open member", "{\"a\":"));
		corpus.Add(("wide then wrong", " [ \"é€😀\" , x ]"));
		corpus.Add(("cyrillic name", "{\"ключ\": tru}"));
		corpus.Add(("pair then comma", "[\"😀\", 1, ]"));
		corpus.Add(("open wide string", "\"😀"));
		corpus.Add(("trailing", "[1] x"));
		corpus.Add(("wide value", "{\"€\": [\"😀😀\", -0.5e+3, true]}"));

		return corpus;
	}

	static readonly MethodInfo TryParseJson =
		typeof(JsonValue).Assembly.GetType("DotGram.Web.Rfc8259", throwOnError: true)!
			.GetMethod("TryParseJson", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(string)])!;

	/// <summary>The shipped parser's answer: its Match read by reflection (the type is internal), and what Parse throws.</summary>
	static Answer Reference(string text)
	{
		var match = TryParseJson.Invoke(null, [text])!;
		var type  = match.GetType();

		object? Get(string name)
		{
			return type.GetProperty(name)!.GetValue(match);
		}

		var outcome  = Get("Outcome")!.ToString()!;
		var position = (long)Get("Position")!;
		var length   = (long)(int)Get("Length")!;

		if (outcome == "Success")
			return new Answer(outcome, position, length, Get("Value")!.ToString(), null, null);

		var error = (string)Get("Error")!;
		var thrown = Assert.Throws<FormatException>(() => JsonValue.Parse(text));

		// The thrown message is the sentence with where it was said before its full stop.
		Assert.Equal(Said(error, position), thrown.Message);

		return new Answer(outcome, position, length, null, error, thrown.Message);
	}

	static string Said(string error, long position)
	{
		return (error.EndsWith('.') ? error[..^1] : error) + " at " + position.ToString(CultureInfo.InvariantCulture) + ".";
	}

	/// <summary>A position in UTF-16 units given in UTF-8 bytes; one between the halves of a pair, where the pair begins.</summary>
	static long Bytes(string text, long position)
	{
		var at = (int)position;

		if (at > 0 && at < text.Length && char.IsHighSurrogate(text[at - 1]) && char.IsLowSurrogate(text[at]))
			at--;

		return Encoding.UTF8.GetByteCount(text.AsSpan(0, at));
	}

	static string Units(string hex)
	{
		var text = new StringBuilder();

		for (var at = 0; at < hex.Length; at += 4)
			text.Append((char)int.Parse(hex.AsSpan(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));

		return text.ToString();
	}

	static string Utf8(string hex)
	{
		return Strict.GetString(Convert.FromHexString(hex));
	}

	/// <summary>A value as the C host writes it: text, as it is.</summary>
	static string Written(string text)
	{
		return text;
	}

	static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	/// <summary>
	/// The answers a driver wrote, an input each, from its lines that begin with <paramref name="prefix"/> and one letter;
	/// the sets each refusal said, by number, where the driver says them (S).
	/// </summary>
	static (List<Answer> Answers, List<int[]?> Said) Answers(string output, string prefix, Func<string, string> text, Func<string, string> value)
	{
		var answers = new List<Answer>();
		var said    = new List<int[]?>();
		var fields  = new Dictionary<char, string>();

		foreach (var line in output.Split('\n'))
		{
			// An input with nothing under this prefix (UTF-8 that is not, read as UTF-16) is no answer.
			if (line == "." && fields.Count == 0)
				continue;

			if (line == ".")
			{
				answers.Add(new Answer(
					fields['O'],
					long.Parse(fields['P'], CultureInfo.InvariantCulture),
					long.Parse(fields['N'], CultureInfo.InvariantCulture),
					fields.TryGetValue('V', out var built) ? value(built) : null,
					fields.TryGetValue('E', out var error) ? text(error) : null,
					fields.TryGetValue('X', out var message) ? text(message) : null));

				said.Add(fields.TryGetValue('S', out var sets)
					? [.. sets.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(static one => int.Parse(one, CultureInfo.InvariantCulture))]
					: null);
				fields.Clear();
			}
			else if (line.Length > prefix.Length + 2 && line.StartsWith(prefix, StringComparison.Ordinal) && line[prefix.Length + 1] == ' ' && (prefix.Length > 0 || line[0] != 'U'))
				fields[line[prefix.Length]] = line[(prefix.Length + 2)..];
		}

		return (answers, said);
	}

	/// <summary>The C# parser's Match&lt;T&gt;, as DotGram.Web's generated code declares it (internal), and its refusal's factory.</summary>
	static readonly MethodInfo Failed =
		typeof(JsonValue).Assembly.GetTypes().First(static type => type.Name == "Match`1" && type.Namespace == "DotGram.Web")
			.MakeGenericType(typeof(object))
			.GetMethod("Failed", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;

	/// <summary>What the C# parser's <c>Match&lt;T&gt;.Error</c> says over sets as its tables write them, said in this order.</summary>
	static string CSharpWords(bool starved, string rule, IEnumerable<string[]> sets)
	{
		var outcome = Enum.Parse(Failed.GetParameters()[0].ParameterType, starved ? "Starved" : "NoMatch");
		var match   = Failed.Invoke(null, [outcome, starved ? "Expected more input." : "Input does not match '" + rule + "'.", 0L, null, sets.ToArray()])!;

		return (string)match.GetType().GetProperty("Error")!.GetValue(match)!;
	}

	/// <summary>The sets a reading said, by number in the program's table, as the C# parser's tables write them.</summary>
	static IEnumerable<string[]> SetsOf(IrProgram program, int[] said)
	{
		return said.Select(one => one == -3 ? ["\u0001"] : program.ExpectedItems[one].ToArray());
	}

	/// <summary>
	/// Every answer the same as expected in its outcome, position, length and value; in its words, where
	/// <paramref name="words"/> says so (null: everywhere).
	/// </summary>
	static void Same(List<(string Name, string Text)> corpus, List<Answer> expected, List<Answer> actual, string target, Func<int, bool>? words = null)
	{
		Assert.Equal(expected.Count, actual.Count);

		var wrong = new List<string>();

		for (var i = 0; i < expected.Count; i++)
		{
			// Where the words are not held, the thrown message still is: the words said, with where.
			var held = words is null || words(i) || actual[i].Error is null
				? expected[i]
				: expected[i] with { Error = actual[i].Error, Message = Said(actual[i].Error!, expected[i].Position) };

			if (held != actual[i])
				wrong.Add($"{target}, {corpus[i].Name}: expected {held}, answered {actual[i]}");
		}

		Assert.True(wrong.Count == 0, $"{wrong.Count} of {expected.Count} differ:\n" + string.Join("\n", wrong));
	}

	/// <summary>
	/// How many refusals of the corpus the prototype's lowering words otherwise than the shipped parser, every
	/// one in the words alone: the tree records sets where the C# parser names a rule that reads one lexeme
	/// (StringText, NumberText, Hexdig) and keeps quiet about trivia and a lexeme's optional tail. The
	/// decisions that word it are the C# printer's (its reader and engine machines) and reach the tree with
	/// the reader printed through it and the first families printed from it; then this goes to 0. Until then
	/// these words are held to the C# parser's renderer over the tree's sets, and the count is pinned.
	/// </summary>
	const int WordedOtherwise = 134;

	/// <summary>The JavaScript answers, read once for both tests: the C runtime's words are held to them.</summary>
	static readonly Lazy<(List<Answer> Answers, List<int[]?> Said)> JavaScript = new(ReadInJavaScript);

	static (List<Answer> Answers, List<int[]?> Said) ReadInJavaScript()
	{
		var (node, environment) = Slices.Node;
		var corpus    = Corpus();
		var directory = Slices.Workspace("TargetJson", "ts");

		try
		{
			File.Copy(Path.Combine(AppContext.BaseDirectory, "Targets", "JavaScript", "runtime.js"), Path.Combine(directory, "dotgram-runtime.js"));
			File.WriteAllText(Path.Combine(directory, "parser.ts"), SlicePrinter.Print(Json, SliceLanguage.TypeScript, SliceFrames.Recursive));
			Slices.WriteBatch(Path.Combine(directory, "batch.bin"), [.. corpus.Select(static one => one.Text)]);

			var (exit, output, error) = Slices.Run("node", [.. node, "target.ts", "parser.ts", "json.ts", "ParseJson", Rule, "batch.bin"], directory, environment);

			Assert.True(exit == 0, "node: " + error);
			Assert.Contains("D TypeError", output.Split('\n'));

			return Answers(output, "", Units, Units);
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	[Fact]
	public void TheJavaScriptRuntimeAnswersAsTheShippedParser()
	{
		var corpus            = Corpus();
		var expected          = corpus.Select(static one => Reference(one.Text)).ToList();
		var (answers, said)   = JavaScript.Value;
		var refusals          = 0;

		// The runtime's words over the sets the reading recorded: the C# parser's renderer's over the same, every one.
		for (var i = 0; i < corpus.Count; i++)
		{
			if (answers[i].Error is null)
				continue;

			var words = CSharpWords(answers[i].Outcome == "Starved", Rule, SetsOf(Json, said[i]!));

			Assert.True(answers[i].Error == words, $"{corpus[i].Name}: the runtime says {answers[i].Error}, C# says {words}");
			refusals++;
		}

		Assert.True(refusals > 150, "refusals in the corpus: " + refusals.ToString(CultureInfo.InvariantCulture));

		// And everything else the shipped parser's; its words where the tree records the sets it does.
		var otherwise = Enumerable.Range(0, corpus.Count).Where(i => answers[i].Error != expected[i].Error).ToList();

		Same(corpus, expected, answers, "JavaScript", i => !otherwise.Contains(i));
		Assert.Equal(WordedOtherwise, otherwise.Count);
	}

	/// <summary>
	/// The cases the runtimes' own tests read (tests/Targets/refusal-words.txt: guards, a rule's and a guard's own
	/// words, cut lists, repeats) said by the C# parser's renderer: the words they hold the runtimes to are C#'s.
	/// </summary>
	[Fact]
	public void TheRuntimesRefusalCasesAreTheCSharpParsersWords()
	{
		var lines = File.ReadAllLines(Path.Combine(Graphs.Repository, "tests", "Targets", "refusal-words.txt"));
		var sets  = new List<string[]>();
		var cases = 0;

		string? rule    = null;
		var     starved = false;

		for (var at = 0; at < lines.Length; at++)
		{
			var line = lines[at];

			if (line.StartsWith('#') || line.Length == 0)
				continue;

			var fields = line.Split('\t');

			switch (fields[0])
			{
				case "set":
					sets.Add([.. fields.Skip(1).Select(static item => item.Replace("\\2", "\u0002").Replace("\\0", "\u0000"))]);
					break;

				case "cut":     sets.Add(["\u0001"]); break;
				case "rule":    rule    = fields[1];   break;
				case "starved": starved = true;        break;

				case "words":
				{
					var words = CSharpWords(starved, rule ?? "", sets);

					Assert.True(words == fields[1], $"refusal-words.txt line {at + 1}: C# says {words}");

					sets    = [];
					rule    = null;
					starved = false;
					cases++;
					break;
				}

				default:
					Assert.Fail($"refusal-words.txt line {at + 1}: {line}");
					break;
			}
		}

		Assert.True(cases >= 17, "cases: " + cases.ToString(CultureInfo.InvariantCulture));
	}

	[Fact]
	public void TheCRuntimeAnswersAsTheShippedParserFromUtf8AndUtf16()
	{
		var gcc        = Slices.Gcc;
		var corpus     = Corpus();
		var reference  = corpus.Select(static one => Reference(one.Text)).ToList();
		var javascript = JavaScript.Value.Answers;
		var directory  = Slices.Workspace("TargetJson", "c");

		try
		{
			foreach (var file in new[] { "dotgram.h", "dotgram.c" })
				File.Copy(Path.Combine(AppContext.BaseDirectory, "Targets", "C", file), Path.Combine(directory, file));

			File.WriteAllText(Path.Combine(directory, "parser.c"), SlicePrinter.Print(Json, SliceLanguage.C));
			File.WriteAllText(Path.Combine(directory, "parser.h"), SlicePrinter.PrintHeaderInC(Json));
			File.WriteAllText(Path.Combine(directory, "sets.h"), SetsInC(Json, "json_sets"));

			// After the corpus, input that is not UTF-8, which only the C parser can be given: one written here,
			// then the suite's own files that the corpus leaves out for it.
			var broken = InvalidUtf8();

			Assert.True(broken.Count >= 24, "JSONTestSuite's files that are not UTF-8: " + broken.Count.ToString(CultureInfo.InvariantCulture));

			WriteBytes(Path.Combine(directory, "batch.bin"), [
				.. corpus.Select(static one => Strict.GetBytes(one.Text)),
				[(byte)'[', (byte)'"', 0xC3, 0x28, (byte)'"', (byte)']'],
				.. broken.Select(static one => one.Bytes)]);

			var (built, _, complaints) = Slices.Run(gcc, ["-std=gnu11", "-O2", "-D_GNU_SOURCE", "-o", "target", "target.c", "parser.c", "json.c", "dotgram.c"], directory);

			Assert.True(built == 0, "gcc: " + complaints);

			var (exit, output, error) = Slices.Run(Path.Combine(directory, "target"), ["ParseJson", Rule, "batch.bin"], directory);

			Assert.True(exit == 0, "the C parser: exit " + exit.ToString(CultureInfo.InvariantCulture) + " " + error);

			var fromUtf8  = Answers(output, "", Utf8, Written).Answers;
			var fromUtf16 = Answers(output, "U", Utf8, Written).Answers;

			Assert.Equal(corpus.Count + 1 + broken.Count, fromUtf8.Count);
			Assert.Equal(new Answer("NoMatch", 2, 0, null, "Input is not UTF-8.", "Input is not UTF-8 at 2."), fromUtf8[corpus.Count]);

			// Each refused where .NET's strict decoder stops: the byte where the input stops being UTF-8.
			for (var i = 0; i < broken.Count; i++)
			{
				var at = broken[i].At.ToString(CultureInfo.InvariantCulture);

				Assert.True(
					new Answer("NoMatch", broken[i].At, 0, null, "Input is not UTF-8.", "Input is not UTF-8 at " + at + ".") == fromUtf8[corpus.Count + 1 + i],
					$"{broken[i].Name}: expected a refusal at {at}, answered {fromUtf8[corpus.Count + 1 + i]}");
			}

			// The words: the JavaScript runtime's over the same sets, in the C parser's own positions.
			for (var i = 0; i < corpus.Count; i++)
			{
				Assert.True(fromUtf16[i].Error == javascript[i].Error, $"{corpus[i].Name}: C says {fromUtf16[i].Error}, JavaScript {javascript[i].Error}");
				Assert.True(fromUtf8[i].Error == javascript[i].Error, $"{corpus[i].Name}: C from UTF-8 says {fromUtf8[i].Error}, JavaScript {javascript[i].Error}");
			}

			// From UTF-16, the shipped parser's answers as they are; from UTF-8, every position in bytes.
			var inBytes = new List<Answer>();

			for (var i = 0; i < corpus.Count; i++)
			{
				var text = corpus[i].Text;
				var one  = reference[i] with { Error = javascript[i].Error, Message = javascript[i].Error is null ? null : Said(javascript[i].Error!, reference[i].Position) };
				var at   = Bytes(text, one.Position);

				Same([corpus[i]], [one], [fromUtf16[i]], "C from UTF-16");

				inBytes.Add(one with
				{
					Position = at,
					Length   = Bytes(text, one.Position + one.Length) - at,
					Message  = one.Error is null ? null : Said(one.Error, at),
				});
			}

			Same(corpus, inBytes, fromUtf8[..corpus.Count], "C from UTF-8");
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>
	/// JSONTestSuite's files that are not UTF-8 (the corpus leaves them out: a C# string cannot hold them), each with
	/// the byte where .NET's strict decoder stops.
	/// </summary>
	static List<(string Name, byte[] Bytes, long At)> InvalidUtf8()
	{
		var broken = new List<(string, byte[], long)>();

		foreach (var file in Directory.GetFiles(Path.Combine(Graphs.Repository, "tests", "DotGram.Tests", "Web", "JsonTestSuite"), "*.json").Order(StringComparer.Ordinal))
		{
			var bytes = File.ReadAllBytes(file);

			try
			{
				Strict.GetString(bytes);
			}
			catch (DecoderFallbackException refused)
			{
				broken.Add((Path.GetFileName(file), bytes, refused.Index));
			}
		}

		return broken;
	}

	/// <summary>The inputs as the C driver reads them: a count, then each input's length in bytes and its bytes.</summary>
	static void WriteBytes(string path, IReadOnlyList<byte[]> inputs)
	{
		using var writer = new BinaryWriter(File.Create(path));

		writer.Write(inputs.Count);

		foreach (var input in inputs)
		{
			writer.Write(input.Length);
			writer.Write(input);
		}
	}

	/// <summary>
	/// The program's expected sets as the C runtime reads them: each item's text in UTF-8, its marks
	/// (a guard, its own words, the mark of a cut list) taken off the front as the C# tables write them.
	/// </summary>
	static string SetsInC(IrProgram program, string name)
	{
		var text  = new StringBuilder("#pragma once\n#include \"dotgram.h\"\n\n");
		var table = new StringBuilder("static const dotgram_set " + name + "[] = {\n");

		for (var set = 0; set < program.ExpectedItems.Count; set++)
		{
			var items = program.ExpectedItems[set];

			text.Append("static const dotgram_item " + name + "_" + set.ToString(CultureInfo.InvariantCulture) + "[] = { ");

			foreach (var item in items)
			{
				var marks = 0;
				var words = item;

				if (words == "\u0001")
				{
					marks = 4;
					words = "";
				}

				if (words.StartsWith('\u0002'))
				{
					marks |= 2;
					words = words[1..];
				}

				if (words.StartsWith('\u0000'))
				{
					marks |= 1;
					words = words[1..];
				}

				var bytes = Strict.GetBytes(words);

				text.Append("{ \"").Append(Literal(bytes)).Append("\", ").Append(bytes.Length.ToString(CultureInfo.InvariantCulture))
					.Append(", ").Append(marks.ToString(CultureInfo.InvariantCulture)).Append(" }, ");
			}

			if (items.Count == 0)
				text.Append("{ \"\", 0, 0 } ");

			text.Append("};\n");
			table.Append("\t{ " + name + "_" + set.ToString(CultureInfo.InvariantCulture) + ", " + items.Count.ToString(CultureInfo.InvariantCulture) + " },\n");
		}

		return text.Append('\n').Append(table).Append("};\n").ToString();
	}

	/// <summary>Bytes as the inside of a C string literal: printable ASCII as itself, the rest in octal.</summary>
	static string Literal(byte[] bytes)
	{
		var text = new StringBuilder();

		foreach (var one in bytes)
		{
			if (one is >= 0x20 and < 0x7F && one is not (byte)'"' and not (byte)'\\' and not (byte)'?')
				text.Append((char)one);
			else
				text.Append('\\').Append(Convert.ToString(one, 8).PadLeft(3, '0'));
		}

		return text.ToString();
	}
}
