﻿using System;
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
/// the thrown message to the words with where. The C parser reads UTF-8 where it lies: through its UTF-8
/// form, its positions in bytes, and through its UTF-16 form, in units; text that is not well-formed is
/// refused where .NET's strict decoder stops, or read as .NET's replacing decoder reads it. The cases of
/// tests/Targets/refusal-words.txt, which the runtimes' own tests read, are held to the C# parser's words too.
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

	/// <summary>
	/// The inputs of the corpus the C reader is not given yet: each holds a character of four bytes, which is two items
	/// of a grammar, and what an item is on such a character is not settled for C. Their count is pinned so that it
	/// can only go to nought.
	/// </summary>
	static readonly string[] HeldOutOfC =
	[
		"n_object_emoji.json", "n_string_escaped_emoji.json", "y_string_nonCharacterInUTF-8_U+10FFFF.json",
		"y_string_reservedCharacterInUTF-8_U+1BFFF.json", "y_string_utf8.json",
		"wide then wrong", "pair then comma", "open wide string", "wide value",
	];

	static readonly MethodInfo TryParseJson =
		typeof(JsonValue).Assembly.GetType("DotGram.Web.Rfc8259", throwOnError: true)!
			.GetMethod("TryParseJson", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(string)])!;

	/// <summary>The shipped parser's answer: its Match read by reflection (the type is internal), and what Parse throws.</summary>
	static Answer Reference(string text)
	{
		var answer = Matched(TryParseJson.Invoke(null, [text])!, static value => value!.ToString()!);

		if (answer.Error is not null)
		{
			var thrown = Assert.Throws<FormatException>(() => JsonValue.Parse(text));

			// The thrown message is the sentence with where it was said before its full stop.
			Assert.Equal(answer.Message, thrown.Message);
		}

		return answer;
	}

	/// <summary>A generated parser's Match, read by reflection, its value written by <paramref name="written"/>.</summary>
	static Answer Matched(object match, Func<object?, string> written)
	{
		var type = match.GetType();

		object? Get(string name)
		{
			return type.GetProperty(name)!.GetValue(match);
		}

		var outcome  = Get("Outcome")!.ToString()!;
		var position = (long)Get("Position")!;
		var length   = (long)(int)Get("Length")!;

		if (outcome == "Success")
			return new Answer(outcome, position, length, written(Get("Value")), null, null);

		var error = (string)Get("Error")!;

		return new Answer(outcome, position, length, null, error, Said(error, position));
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

	/// <summary>An answer of the C# parser over a text, its positions given in the bytes each unit of the text came from.</summary>
	static Answer InBytes(Answer answer, Func<long, long> bytes)
	{
		var at = bytes(answer.Position);

		return answer with
		{
			Position = at,
			Length   = bytes(answer.Position + answer.Length) - at,
			Message  = answer.Error is null ? null : Said(answer.Error, at),
		};
	}

	static string Utf8(string hex)
	{
		return Strict.GetString(Convert.FromHexString(hex));
	}

	static string Units(string hex)
	{
		var text = new StringBuilder();

		for (var at = 0; at < hex.Length; at += 4)
			text.Append((char)int.Parse(hex.AsSpan(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));

		return text.ToString();
	}

	static readonly UTF8Encoding Strict    = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
	static readonly UTF8Encoding Replacing = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

	/// <summary>
	/// The text .NET's replacing decoder makes of bytes, and the byte each of its units comes from, with the end after
	/// them: a rune at a time, each ill-formed part one U+FFFD over the bytes it takes, which is held to the decoder itself.
	/// </summary>
	static (string Text, long[] Sources) Replaced(byte[] bytes)
	{
		var text    = new StringBuilder();
		var sources = new List<long>();

		for (var at = 0; at < bytes.Length;)
		{
			System.Text.Rune.DecodeFromUtf8(bytes.AsSpan(at), out var rune, out var taken);

			for (var unit = 0; unit < rune.Utf16SequenceLength; unit++)
				sources.Add(at);

			text.Append(rune.ToString());
			at += taken;
		}

		sources.Add(bytes.Length);

		Assert.Equal(Replacing.GetString(bytes), text.ToString());

		return (text.ToString(), [.. sources]);
	}

	/// <summary>The forms of a C publication an input is read through, as target.c numbers them.</summary>
	[Flags]
	enum Forms
	{
		Utf8         = 1,
		Utf8Replace  = 2,
		Utf16        = 4,
		Utf16Replace = 8,
		All          = 15,
	}

	/// <summary>An input of the C target: its bytes for the UTF-8 forms, its units for the UTF-16 ones.</summary>
	sealed record Input(Forms Forms, byte[]? Bytes, string? Units);

	/// <summary>What each form of the C target answered for one input, by its mark, with the sets said where it refused.</summary>
	sealed class Answered : Dictionary<string, (Answer Answer, int[]? Said)>;

	/// <summary>
	/// The answers target.c wrote, an input each: by the mark of the form ("" UTF-8, R UTF-8 replacing, U UTF-16, W
	/// UTF-16 replacing), each from that form's lines.
	/// </summary>
	static List<Answered> Answers(string output, Func<string, string> value)
	{
		var answers = new List<Answered>();
		var current = new Answered();
		var fields  = new Dictionary<string, Dictionary<char, string>>(StringComparer.Ordinal);

		foreach (var line in output.Split('\n'))
		{
			if (line == ".")
			{
				foreach (var (form, one) in fields)
					current[form] = (
						new Answer(
							one['O'],
							long.Parse(one['P'], CultureInfo.InvariantCulture),
							long.Parse(one['N'], CultureInfo.InvariantCulture),
							one.TryGetValue('V', out var built) ? value(built) : null,
							one.TryGetValue('E', out var error) ? Utf8(error) : null,
							one.TryGetValue('X', out var message) ? Utf8(message) : null),
						one.TryGetValue('S', out var sets) ? [.. sets.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(static set => int.Parse(set, CultureInfo.InvariantCulture))] : null);

				answers.Add(current);
				current = [];
				fields.Clear();
				continue;
			}

			// A field: the form's mark, one letter, a space. The recording host's log lines (L) are no answer.
			var space = line.IndexOf(' ', StringComparison.Ordinal);

			if (space < 1 || line[space - 1] == 'L')
				continue;

			var mark = line[..(space - 1)];

			if (!fields.TryGetValue(mark, out var named))
				fields.Add(mark, named = []);

			named[line[space - 1]] = line[(space + 1)..];
		}

		return answers;
	}

	/// <summary>
	/// The program printed in C and read through target.c and the product runtime, every input through the forms it
	/// names; host: the host's sources besides (json.c, or the recording host's).
	/// </summary>
	static List<Answered> InC(string name, IrProgram program, string entry, string rule, IReadOnlyList<Input> inputs, bool recording)
	{
		var gcc       = Slices.Gcc;
		var directory = Slices.Workspace(name, "c");

		try
		{
			File.WriteAllText(Path.Combine(directory, "parser.c"), SlicePrinter.Print(program, SliceLanguage.C));
			File.WriteAllText(Path.Combine(directory, "parser.h"), SlicePrinter.PrintHeaderInC(program));
			File.WriteAllText(Path.Combine(directory, "sets.h"), SetsInC(program, "target_sets"));

			List<string> host = recording ? ["fragments.c", "recording.c"] : ["json.c"];

			if (recording)
				File.WriteAllText(Path.Combine(directory, "fragments.c"), SlicePrinter.PrintRecordingHostInC(program));

			using (var writer = new BinaryWriter(File.Create(Path.Combine(directory, "batch.bin"))))
			{
				writer.Write(inputs.Count);

				foreach (var input in inputs)
				{
					writer.Write((int)input.Forms);
					writer.Write(input.Bytes?.Length ?? -1);
					writer.Write(input.Bytes ?? []);
					writer.Write(input.Units?.Length ?? -1);

					foreach (var unit in input.Units ?? "")
						writer.Write((ushort)unit);
				}
			}

			// Under the address and undefined-behaviour sanitizers: a read past the text, or anything else undefined, ends
			// the run rather than passing unseen.
			var (built, _, complaints) = Slices.Run(
				gcc, ["-std=gnu11", "-O2", "-g", "-D_GNU_SOURCE", "-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-o", "target", "target.c", "parser.c", .. host, "dotgram.c"], directory);

			Assert.True(built == 0, "gcc: " + complaints);

			var (exit, output, error) = Slices.Run(Path.Combine(directory, "target"), [entry, rule, "batch.bin"], directory);

			Assert.True(exit == 0, "the C parser: exit " + exit.ToString(CultureInfo.InvariantCulture) + " " + error);

			var answers = Answers(output, static text => text);

			Assert.Equal(inputs.Count, answers.Count);

			return answers;
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>The C# parser's <c>Match&lt;T&gt;</c>, as DotGram.Web's generated code declares it (internal), and its refusal's factory.</summary>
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

	/// <summary>Every refusal the C target said over sets in the words the C# parser's renderer says over the same sets.</summary>
	static void WordsAreTheRenderers(IrProgram program, string rule, IEnumerable<(string Name, string Mark, Answer Answer, int[]? Said)> answers)
	{
		var wrong = new List<string>();
		var held  = 0;

		foreach (var (name, mark, answer, said) in answers)
		{
			if (answer.Error is null || answer.Error.StartsWith("Input is not UTF-", StringComparison.Ordinal) || answer.Error == NotRead)
				continue;

			var words = CSharpWords(answer.Outcome == "Starved", rule, SetsOf(program, said!));

			if (words != answer.Error)
				wrong.Add($"{name} ({mark}): the runtime says {answer.Error}, the C# renderer {words}");

			held++;
		}

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
		Assert.True(held > 0, "no refusal said over sets");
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

	/// <summary>
	/// Of <see cref="WordedOtherwise"/>, those among the inputs <see cref="HeldOutOfC"/>: the rest are worded otherwise
	/// by the C parser too. The difference is in how the tree names lexemes, not in how text is read, so the two
	/// counts add up to the corpus's, and the C parser says every other refusal in the shipped parser's words.
	/// </summary>
	static readonly string[] HeldOutWordedOtherwise = ["n_object_emoji.json", "wide then wrong", "pair then comma"];

	/// <summary>The JavaScript answers, read once for both tests: the C runtime's words are held to them.</summary>
	static readonly Lazy<List<(Answer Answer, int[]? Said)>> JavaScript = new(ReadInJavaScript);

	/// <summary>What the JavaScript runtime is given: the corpus, then the texts .NET's replacing decoder makes of the suite's files that are not UTF-8.</summary>
	static List<string> JavaScriptTexts()
	{
		return [.. Corpus().Select(static one => one.Text), .. InvalidUtf8().Select(static one => Replaced(one.Bytes).Text)];
	}

	static List<(Answer Answer, int[]? Said)> ReadInJavaScript()
	{
		var (node, environment) = Slices.Node;
		var directory = Slices.Workspace("TargetJson", "ts");

		try
		{
			File.Copy(Path.Combine(AppContext.BaseDirectory, "Targets", "JavaScript", "runtime.js"), Path.Combine(directory, "dotgram-runtime.js"));
			File.WriteAllText(Path.Combine(directory, "parser.ts"), SlicePrinter.Print(Json, SliceLanguage.TypeScript, SliceFrames.Recursive));
			Slices.WriteBatch(Path.Combine(directory, "batch.bin"), JavaScriptTexts());

			var (exit, output, error) = Slices.Run("node", [.. node, "target.ts", "parser.ts", "json.ts", "ParseJson", Rule, "batch.bin"], directory, environment);

			Assert.True(exit == 0, "node: " + error);
			Assert.Contains("D TypeError", output.Split('\n'));

			return JavaScriptAnswers(output);
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>The answers target.ts wrote, an input each: its fields, the sets said where it says them (S).</summary>
	static List<(Answer Answer, int[]? Said)> JavaScriptAnswers(string output)
	{
		var answers = new List<(Answer, int[]?)>();
		var fields  = new Dictionary<char, string>();

		foreach (var line in output.Split('\n'))
		{
			if (line == ".")
			{
				answers.Add((
					new Answer(
						fields['O'],
						long.Parse(fields['P'], CultureInfo.InvariantCulture),
						long.Parse(fields['N'], CultureInfo.InvariantCulture),
						fields.TryGetValue('V', out var built) ? Units(built) : null,
						fields.TryGetValue('E', out var error) ? Units(error) : null,
						fields.TryGetValue('X', out var message) ? Units(message) : null),
					fields.TryGetValue('S', out var sets) ? [.. sets.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(static one => int.Parse(one, CultureInfo.InvariantCulture))] : null));
				fields.Clear();
			}
			else if (line.Length > 2 && line[1] == ' ')
				fields[line[0]] = line[2..];
		}

		return answers;
	}

	[Fact]
	public void TheJavaScriptRuntimeAnswersAsTheShippedParser()
	{
		var corpus   = Corpus();
		var expected = corpus.Select(static one => Reference(one.Text)).ToList();
		var answers  = JavaScript.Value.Take(corpus.Count).ToList();
		var refusals = 0;

		// The runtime's words over the sets the reading recorded: the C# parser's renderer's over the same, every one.
		for (var i = 0; i < corpus.Count; i++)
		{
			if (answers[i].Answer.Error is null)
				continue;

			var words = CSharpWords(answers[i].Answer.Outcome == "Starved", Rule, SetsOf(Json, answers[i].Said!));

			Assert.True(answers[i].Answer.Error == words, $"{corpus[i].Name}: the runtime says {answers[i].Answer.Error}, C# says {words}");
			refusals++;
		}

		Assert.True(refusals > 150, "refusals in the corpus: " + refusals.ToString(CultureInfo.InvariantCulture));

		// And everything else the shipped parser's; its words where the tree records the sets it does.
		var otherwise = Enumerable.Range(0, corpus.Count).Where(i => answers[i].Answer.Error != expected[i].Error).ToList();

		Same(corpus, expected, [.. answers.Select(static one => one.Answer)], "JavaScript", i => !otherwise.Contains(i));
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

	/// <summary>
	/// Texts a C# string holds and UTF-16 does not: a lone surrogate. The UTF-16 form refuses each at its first, where
	/// the C# parser reads it as a unit (a stated difference), and replacing, reads what C# reads over the text with each
	/// replaced by U+FFFD.
	/// </summary>
	static readonly (string Name, string Text, long First)[] LoneSurrogates =
	[
		("lone high in a string", "[\"a\uD800b\"]", 3),
		("lone low alone", "\uDC00", 0),
		("high at the end", "[1,\"x\uD83D", 5),
		("halves in the wrong order", "\"\uDE00\uD83D\"", 1),
	];

	[Fact]
	public void TheCRuntimeAnswersAsTheShippedParserFromUtf8AndUtf16()
	{
		var corpus     = Corpus();
		var reference  = corpus.Select(static one => Reference(one.Text)).ToList();
		var javascript = JavaScript.Value;

		// The inputs that hold a character of four bytes are not given to the C reader yet: counted, and named.
		var held     = Enumerable.Range(0, corpus.Count).Where(i => !Slices.ReadableInC(corpus[i].Text)).ToList();
		var readable = Enumerable.Range(0, corpus.Count).Where(i => Slices.ReadableInC(corpus[i].Text)).ToList();

		Assert.Equal(HeldOutOfC, held.Select(i => corpus[i].Name));
		Assert.Equal(293, readable.Count);

		// The suite's files that are not UTF-8; one written here; and texts with a lone surrogate, which only the UTF-16 form is given.
		var broken = InvalidUtf8();

		Assert.True(broken.Count == 25, "JSONTestSuite's files that are not UTF-8: " + broken.Count.ToString(CultureInfo.InvariantCulture));

		byte[] cut = [(byte)'[', (byte)'"', 0xC3, 0x28, (byte)'"', (byte)']'];

		// A file whose repaired text holds a character of four bytes is not read replaced yet.
		var repairedHeld = broken.Where(static one => !Slices.ReadableInC(Replaced(one.Bytes).Text)).Select(static one => one.Name).ToList();

		var inputs = new List<Input>();

		inputs.AddRange(readable.Select(i => new Input(Forms.All, Strict.GetBytes(corpus[i].Text), corpus[i].Text)));
		inputs.Add(new Input(Forms.Utf8 | Forms.Utf8Replace, cut, null));
		inputs.AddRange(broken.Select(one => new Input(Forms.Utf8 | (repairedHeld.Contains(one.Name) ? 0 : Forms.Utf8Replace), one.Bytes, null)));
		inputs.AddRange(LoneSurrogates.Select(static one => new Input(Forms.Utf16 | Forms.Utf16Replace, null, one.Text)));

		var answers = InC("TargetJson", Json, "ParseJson", Rule, inputs, recording: false);

		// Every refusal said over sets, in the words of the C# parser's renderer over the same sets.
		WordsAreTheRenderers(Json, Rule, Enumerable.Range(0, inputs.Count).SelectMany(i => answers[i].Select(form => ($"input {i}", form.Key, form.Value.Answer, form.Value.Said))));

		// The corpus through both forms: the shipped parser's answers, in units through UTF-16 and in bytes through
		// UTF-8; the words the JavaScript runtime's over the same sets; replacing, on well-formed text, as refusing.
		var otherwise = 0;

		foreach (var (i, at) in readable.Select(static (i, at) => (i, at)))
		{
			var one   = answers[at];
			var name  = corpus[i].Name;
			var words = javascript[i].Answer.Error;
			var worded = reference[i] with { Error = words, Message = words is null ? null : Said(words, reference[i].Position) };

			Assert.True(one[""].Answer.Error == words, $"{name}: C from UTF-8 says {one[""].Answer.Error}, JavaScript {words}");
			Assert.True(one["U"].Answer.Error == words, $"{name}: C from UTF-16 says {one["U"].Answer.Error}, JavaScript {words}");
			Same([corpus[i]], [worded], [one["U"].Answer], "C from UTF-16");
			Same([corpus[i]], [InBytes(worded, position => Bytes(corpus[i].Text, position))], [one[""].Answer], "C from UTF-8");
			Assert.True(
				one["R"].Answer == one[""].Answer && one["W"].Answer == one["U"].Answer && Same(one["R"].Said, one[""].Said) && Same(one["W"].Said, one["U"].Said),
				$"{name}: replacing, well-formed text is read as refusing reads it");

			if (words != reference[i].Error)
				otherwise++;
		}

		// The difference in words is the tree's, not the reading's: it does not move with the text the C reader takes.
		var heldOtherwise = held.Where(i => javascript[i].Answer.Error != reference[i].Error).Select(i => corpus[i].Name).ToList();

		Assert.Equal(HeldOutWordedOtherwise, heldOtherwise);
		Assert.Equal(WordedOtherwise - HeldOutWordedOtherwise.Length, otherwise);

		// A string cut by a byte that begins nothing: refused there; replacing, read as the C# parser reads it replaced.
		var cutAnswer = answers[readable.Count];

		Assert.Equal(new Answer("NoMatch", 2, 0, null, "Input is not UTF-8.", "Input is not UTF-8 at 2."), cutAnswer[""].Answer);
		Assert.Equal(ReadReplaced(cut, cutAnswer["R"].Answer), cutAnswer["R"].Answer);

		// The suite's files that are not UTF-8, refusing: where .NET's strict decoder stops, or earlier where the C# parser
		// refuses earlier over the text replaced (the grammar's refusal, in front of the byte). Replacing: as the C# parser
		// reads the text .NET's replacing decoder makes.
		var earlier  = new List<string>();
		var accepted = 0;

		for (var j = 0; j < broken.Count; j++)
		{
			var one = answers[readable.Count + 1 + j];
			var (text, sources) = Replaced(broken[j].Bytes);
			var replaced = InBytes(Reference(text), position => sources[position]);

			if (replaced.Error is not null && replaced.Position < broken[j].At)
			{
				Assert.True(replaced with { Error = one[""].Answer.Error, Message = one[""].Answer.Message } == one[""].Answer, $"{broken[j].Name}: expected {replaced}, answered {one[""].Answer}");
				earlier.Add(broken[j].Name);
			}
			else
			{
				var at = broken[j].At.ToString(CultureInfo.InvariantCulture);

				Assert.True(
					new Answer("NoMatch", broken[j].At, 0, null, "Input is not UTF-8.", "Input is not UTF-8 at " + at + ".") == one[""].Answer,
					$"{broken[j].Name}: expected a refusal at {at}, answered {one[""].Answer}");
			}

			if (one.TryGetValue("R", out var read))
			{
				Assert.Equal(ReadReplaced(broken[j].Bytes, read.Answer), read.Answer);

				if (read.Answer.Outcome == "Success")
					accepted++;
			}
		}

		Assert.Equal(
			(string.Join(", ", RefusedByTheGrammarFirst), string.Join(", ", RepairedHeldOut), AcceptedReplaced),
			(string.Join(", ", earlier), string.Join(", ", repairedHeld), accepted));

		// Texts with a lone surrogate, through UTF-16: refused at the first; replacing, read as C# reads them replaced.
		for (var j = 0; j < LoneSurrogates.Length; j++)
		{
			var (name, text, first) = LoneSurrogates[j];
			var one = answers[readable.Count + 1 + broken.Count + j];
			var at  = first.ToString(CultureInfo.InvariantCulture);

			Assert.Equal(new Answer("NoMatch", first, 0, null, "Input is not UTF-16.", "Input is not UTF-16 at " + at + "."), one["U"].Answer);

			var replaced = Reference(Lone(text));

			Assert.True(replaced with { Error = one["W"].Answer.Error, Message = one["W"].Answer.Error is null ? null : Said(one["W"].Answer.Error!, replaced.Position) } == one["W"].Answer, $"{name}: expected {replaced}, answered {one["W"].Answer}");
		}
	}

	static bool Same(int[]? one, int[]? other)
	{
		return one is null ? other is null : other is not null && one.SequenceEqual(other);
	}

	/// <summary>A text with each lone surrogate replaced by U+FFFD, as the UTF-16 form replaces it.</summary>
	static string Lone(string text)
	{
		var replaced = new StringBuilder();

		for (var at = 0; at < text.Length; at++)
		{
			if (char.IsHighSurrogate(text[at]) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]))
			{
				replaced.Append(text, at, 2);
				at++;
			}
			else
				replaced.Append(char.IsSurrogate(text[at]) ? '\uFFFD' : text[at]);
		}

		return replaced.ToString();
	}

	/// <summary>What the UTF-8 form answers replacing: the C# parser over the text .NET's replacing decoder makes, in the bytes each unit came from; its words held apart, to the renderer.</summary>
	static Answer ReadReplaced(byte[] bytes, Answer answered)
	{
		var (text, sources) = Replaced(bytes);
		var expected        = InBytes(Reference(text), position => sources[position]);

		return answered.Error is null ? expected : expected with { Error = answered.Error, Message = Said(answered.Error, expected.Position) };
	}

	/// <summary>The suite's files that are not UTF-8 where the C# parser, reading them replaced, refuses in front of the first ill-formed byte: the grammar's refusal stands.</summary>
	static readonly string[] RefusedByTheGrammarFirst = ["i_string_utf16BE_no_BOM.json", "i_string_utf16LE_no_BOM.json", "n_array_a_invalid_utf8.json"];

	/// <summary>The suite's files that are not UTF-8 whose repaired text holds a character of four bytes: not read replaced yet.</summary>
	static readonly string[] RepairedHeldOut = [];

	/// <summary>How many of the suite's files that are not UTF-8 the JSON grammar accepts, read replaced.</summary>
	const int AcceptedReplaced = 10;

	/// <summary>
	/// The texts the Unicode grammar is read on (<see cref="TextGrammars.Unicode"/>), by entry: written here, then each with
	/// a character taken out and each with a character put in place of another, from letters of both cases and of one to
	/// three bytes, digits and the grammar's own marks.
	/// </summary>
	static List<(string Entry, string Text)> UnicodeTexts()
	{
		(string Entry, string[] Texts)[] written =
		[
			("ParseStart", [
				"ключ:Слово1;ЁЖ=ёжЁЖ хвост.", "КЛЮЧ:Ab;Q=xQ.", "ȺȾ:Ω;ΣΣ=σςΣΣ.", "ⱥⱦ:ø;Ä=€Ä.", "€uro:x;A=€A.", "КлЮч:слово;Я=яЯ;.",
				"клюш:a;A=aA.", "€urp:a;A=aA.", "ключ:;A=aA.", "ключ:a;ЁЖ=ёжЁЗ.", "ключ:a;ЁЖ=ё", "ключ:a;Ж=5Ж.", "ключ:a;Ж=ж5Ж.",
				"ключ:a;Ж=жЖ", "ⱥȾ:a;Ж=жЖ.", "ⱥ:a;Ж=жЖ.", ""]),
			("ParseExact", ["ключ", "клюш", "клюк", "клю", "кл", "", "ключи", "КЛЮЧ"]),
			("ParseFolded", ["КЛЮЧ", "КлЮш", "клюК", "ключ", "КЛЮ", "клюк"]),
			("ParseEuro", ["€", "₭", "€€", "", "e"]),
		];

		string[] pool = ["я", "Я", "ё", "€", "₭", "a", "A", "5", ";", ".", "=", ":", "ß", "Ⱥ", "ⱥ", " "];

		var texts = new List<(string, string)>();

		foreach (var (entry, each) in written)
		{
			foreach (var text in each)
			{
				texts.Add((entry, text));

				if (entry != "ParseStart")
					continue;

				for (var at = 0; at < text.Length; at++)
				{
					texts.Add((entry, text.Remove(at, 1)));
					texts.Add((entry, text.Remove(at, 1).Insert(at, pool[(at * 7 + text.Length) % pool.Length])));
				}
			}
		}

		return [.. texts.Distinct()];
	}

	/// <summary>
	/// A grammar over text beyond ASCII, through both forms of the C target and the recording host: what the C#
	/// parser answers, outcome, position, length and value, in bytes through UTF-8 and in units through UTF-16.
	/// </summary>
	[Fact]
	public void TheCTargetReadsTextBeyondAsciiAsTheCSharpParser()
	{
		var program = Reading.Program(TextGrammars.Unicode);
		var texts   = UnicodeTexts();
		var checks  = 0;

		Assert.True(texts.All(static one => Slices.ReadableInC(one.Text)));

		foreach (var entry in texts.Select(static one => one.Entry).Distinct())
		{
			var mine     = texts.Where(one => one.Entry == entry).Select(static one => one.Text).ToList();
			var inputs   = mine.Select(static text => new Input(Forms.Utf8 | Forms.Utf16, Strict.GetBytes(text), text)).ToList();
			var answers  = InC("TargetUnicode-" + entry, program, entry, entry[5..], inputs, recording: true);
			var method   = typeof(UnicodeParser).GetMethod("Try" + entry, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!;

			WordsAreTheRenderers(program, entry[5..], Enumerable.Range(0, mine.Count).SelectMany(i => answers[i].Select(form => (Twin.Quoted(mine[i]), form.Key, form.Value.Answer, form.Value.Said))));

			for (var i = 0; i < mine.Count; i++)
			{
				var text     = mine[i];
				var expected = Matched(method.Invoke(null, [text])!, Twin.Canon);

				// The words are the renderer's over the tree's sets (held above); the rest is the C# parser's.
				Answer Worded(Answer one, Answer answered)
				{
					return answered.Error is null ? one : one with { Error = answered.Error, Message = Said(answered.Error, one.Position) };
				}

				var units = answers[i]["U"].Answer;
				var bytes = answers[i][""].Answer;

				Assert.True(Worded(expected, units) == units, $"{entry} on {Twin.Quoted(text)}, from UTF-16: expected {expected}, answered {units}");

				var inBytes = InBytes(expected, position => Bytes(text, position));

				Assert.True(Worded(inBytes, bytes) == bytes, $"{entry} on {Twin.Quoted(text)}, from UTF-8: expected {inBytes}, answered {bytes}");
				checks++;
			}
		}

		Assert.True(checks > 300, "texts read: " + checks.ToString(CultureInfo.InvariantCulture));
	}

	/// <summary>
	/// What the C printer refuses until a character of four bytes is read as its two items: a literal that holds a
	/// surrogate, alone or in a pair, refused with a message that names it, and no C printed. A class whose ranges
	/// cover the surrogates is printed as it is, and reads every text that holds no such character as the evaluator.
	/// </summary>
	[Fact]
	public void TheCPrinterRefusesALiteralThatHoldsASurrogate()
	{
		foreach (var (grammar, literal) in new[] { ("Start = 'a' & '\\uD83D' & eof\n\nparse Start", "\\ud83d"), ("Start = \"a😀\" & eof\n\nparse Start", "a\\ud83d\\ude00") })
		{
			var program = Reading.Program(grammar);
			var refused = Assert.Throws<NotSupportedException>(() => SlicePrinter.Print(program, SliceLanguage.C));

			Assert.Contains(literal, refused.Message, StringComparison.Ordinal);
		}

		var wide   = Reading.Program("Start = [^ 'x']* & 'x' & eof\n\nparse Start");
		var inputs = new List<string> { "", "a", "x", "ax", "ж€x", "\uFFFF\uE000x", "a\uD7FFx", "xx" };

		Assert.Contains("rt_decode", SlicePrinter.Print(wide, SliceLanguage.C), StringComparison.Ordinal);

		var expected = inputs.Select(input => Slices.Evaluated(wide, "ParseStart", input, null)).ToList();
		var read     = Slices.InC("WideClass", wide, "ParseStart", inputs);

		for (var i = 0; i < inputs.Count; i++)
			Assert.True(expected[i].Head == read[i].Head, $"On {Twin.Quoted(inputs[i])}: expected {expected[i].Head}, read {read[i].Head}");
	}

	/// <summary>Short texts of bytes, from a fixed seed: random bytes biased to the edges of UTF-8, and well-formed text mutated.</summary>
	static List<byte[]> RandomTexts(int seed, int count)
	{
		var random = new Random(seed);
		var texts  = new List<byte[]>();

		byte[] edges = [0x00, 0x41, 0x7F, 0x80, 0x8F, 0x90, 0x9F, 0xA0, 0xBF, 0xC0, 0xC1, 0xC2, 0xDF, 0xE0, 0xE1, 0xEC, 0xED, 0xEE, 0xEF, 0xF0, 0xF1, 0xF3, 0xF4, 0xF5, 0xF8, 0xFE, 0xFF];
		string[] words = ["a", "é", "€", "ж", "\uFFFF", "\uD7FF", "\uE000", "😀", "\U0010FFFF", "\u0800", "\u07FF", "\u0080"];

		for (var i = 0; i < count; i++)
		{
			var length = random.Next(0, 13);
			var text   = new List<byte>();

			if (i % 2 == 0)
			{
				for (var j = 0; j < length; j++)
					text.Add(random.Next(3) == 0 ? (byte)random.Next(256) : edges[random.Next(edges.Length)]);
			}
			else
			{
				for (var j = 0; j < length / 2 + 1; j++)
					text.AddRange(Strict.GetBytes(words[random.Next(words.Length)]));

				// One to three mutations: a byte changed, taken out or put in.
				for (var j = random.Next(1, 4); j > 0 && text.Count > 0; j--)
				{
					var at = random.Next(text.Count);

					switch (random.Next(3))
					{
						case 0:  text[at] = edges[random.Next(edges.Length)]; break;
						case 1:  text.RemoveAt(at); break;
						default: text.Insert(at, edges[random.Next(edges.Length)]); break;
					}
				}
			}

			texts.Add([.. text]);
		}

		return texts;
	}

	/// <summary>
	/// The product runtime's UTF-8 against .NET's decoders over random bytes, every length of character included: the
	/// check stops where the strict decoder does; the decode step at every offset is what <see cref="System.Text.Rune"/>
	/// decodes there (a unit and a width for one to three bytes, a width of four for a character of four, nothing where
	/// it is ill-formed); and the repaired copy is the text the replacing decoder makes, each of its characters at the
	/// byte .NET read it from. A failure names its seed.
	/// </summary>
	[Fact]
	public void TheCRuntimeDecodesAsDotNet()
	{
		const int Seed = 3629;

		var gcc       = Slices.Gcc;
		var texts     = RandomTexts(Seed, 20000);
		var directory = Slices.Workspace("TargetUtf8", "c");

		try
		{
			using (var writer = new BinaryWriter(File.Create(Path.Combine(directory, "batch.bin"))))
			{
				writer.Write(texts.Count);

				foreach (var text in texts)
				{
					writer.Write(text.Length);
					writer.Write(text);
				}
			}

			var (built, _, complaints) = Slices.Run(gcc, ["-std=c11", "-O1", "-Wall", "-Wextra", "-Werror", "-fsanitize=address,undefined", "-fno-sanitize-recover=all", "-o", "utf8", "utf8.c", "dotgram.c"], directory);

			Assert.True(built == 0, "gcc: " + complaints);

			var (exit, output, error) = Slices.Run(Path.Combine(directory, "utf8"), ["batch.bin"], directory);

			Assert.True(exit == 0, "utf8: exit " + exit.ToString(CultureInfo.InvariantCulture) + " " + error);

			var records = output.Split(".\n", StringSplitOptions.RemoveEmptyEntries);

			Assert.Equal(texts.Count, records.Length);

			for (var i = 0; i < texts.Count; i++)
			{
				var bytes  = texts[i];
				var fields = records[i].Split('\n', StringSplitOptions.RemoveEmptyEntries).ToDictionary(static line => line[0], static line => line.Length > 1 ? line[2..] : "");
				var what   = $"seed {Seed}, text {i} ({Convert.ToHexString(bytes)})";

				long stops;

				try
				{
					Strict.GetString(bytes);
					stops = bytes.Length;
				}
				catch (DecoderFallbackException refused)
				{
					stops = refused.Index;
				}

				Assert.True(stops == long.Parse(fields['C'], CultureInfo.InvariantCulture), $"{what}: the check says {fields['C']}, the strict decoder {stops}");

				var steps = new List<string>();

				for (var at = 0; at < bytes.Length; at++)
				{
					var status = System.Text.Rune.DecodeFromUtf8(bytes.AsSpan(at), out var rune, out var taken);

					steps.Add(status != System.Buffers.OperationStatus.Done ? "0" : taken == 4 ? "4" : $"{taken}:{rune.Value:x}");
				}

				Assert.True(string.Join(" ", steps) == fields['D'], $"{what}: the decode step says {fields['D']}, .NET {string.Join(" ", steps)}");

				var (text, sources) = Replaced(bytes);
				var starts          = new List<long>();

				for (var unit = 0; unit < text.Length; unit += char.IsHighSurrogate(text[unit]) ? 2 : 1)
					starts.Add(sources[unit]);

				Assert.True(Convert.ToHexString(Strict.GetBytes(text)).Equals(fields['R'], StringComparison.OrdinalIgnoreCase), $"{what}: repaired {fields['R']}, .NET {Convert.ToHexString(Strict.GetBytes(text))}");
				Assert.True(string.Join(" ", starts) == fields['M'], $"{what}: the copy's characters stand at {fields['M']}, .NET read them at {string.Join(" ", starts)}");
			}
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>
	/// The JSON grammar over texts of the corpus mutated into ill-formed UTF-8, from a fixed seed, through the UTF-8 form
	/// both ways. Refusing: where the C# parser, over the text replaced, refuses in front of the first ill-formed byte,
	/// that refusal; otherwise "Input is not UTF-8." at the byte where .NET's strict decoder stops. Replacing: what the C#
	/// parser answers over the text the replacing decoder makes, in the bytes each unit came from. A text that a
	/// character of four bytes would be read in is left out (counted).
	/// </summary>
	[Fact]
	public void TheCTargetReadsIllFormedUtf8AsDotNetDecodesIt()
	{
		const int Seed = 8259;

		var random = new Random(Seed);
		var corpus = Corpus().Where(static one => Slices.ReadableInC(one.Text) && one.Text.Length < 400).Select(static one => Strict.GetBytes(one.Text)).ToList();
		var texts  = new List<byte[]>();
		var left   = 0;

		byte[] edges = [0x80, 0xBF, 0xC0, 0xC1, 0xC2, 0xDF, 0xE0, 0xED, 0xEF, 0xF0, 0xF4, 0xF5, 0xFF];

		while (texts.Count < 3000)
		{
			var text = new List<byte>(corpus[random.Next(corpus.Count)]);

			for (var j = random.Next(1, 3); j > 0; j--)
			{
				var at = random.Next(text.Count + 1);

				if (random.Next(2) == 0 && at < text.Count)
					text[at] = edges[random.Next(edges.Length)];
				else
					text.Insert(at, edges[random.Next(edges.Length)]);
			}

			byte[] bytes = [.. text];

			// Replaced, the reading may come to any character of the text; refusing, to none past the first ill-formed byte.
			if (!Slices.ReadableInC(Replaced(bytes).Text))
			{
				left++;
				continue;
			}

			texts.Add(bytes);
		}

		var answers = InC("TargetMutated", Json, "ParseJson", Rule, [.. texts.Select(static bytes => new Input(Forms.Utf8 | Forms.Utf8Replace, bytes, null))], recording: false);
		var wrong   = new List<string>();
		var earlier = 0;
		var illFormed = 0;

		for (var i = 0; i < texts.Count; i++)
		{
			var bytes = texts[i];
			var what  = $"seed {Seed}, text {i} ({Convert.ToHexString(bytes)})";

			long stops;

			try
			{
				Strict.GetString(bytes);
				stops = bytes.Length;
			}
			catch (DecoderFallbackException refused)
			{
				stops = refused.Index;
				illFormed++;
			}

			var (text, sources) = Replaced(bytes);
			var replaced        = InBytes(Reference(text), position => sources[position]);
			var refusing        = answers[i][""].Answer;
			var replacing       = answers[i]["R"].Answer;

			Answer expected;

			if (stops == bytes.Length || replaced.Error is not null && replaced.Position < stops)
			{
				expected = replaced;
				earlier += stops == bytes.Length ? 0 : 1;
			}
			else
				expected = new Answer("NoMatch", stops, 0, null, "Input is not UTF-8.", "Input is not UTF-8 at " + stops.ToString(CultureInfo.InvariantCulture) + ".");

			if ((expected.Error is null || refusing.Error is null || expected.Error.StartsWith("Input is not", StringComparison.Ordinal) ? expected : expected with { Error = refusing.Error, Message = refusing.Message }) != refusing)
				wrong.Add($"{what}, refusing: expected {expected}, answered {refusing}");

			if ((replacing.Error is null ? replaced : replaced with { Error = replacing.Error, Message = replacing.Message }) != replacing)
				wrong.Add($"{what}, replacing: expected {replaced}, answered {replacing}");

			// A matched text is well-formed in every byte.
			if (refusing.Outcome == "Success" && stops != bytes.Length)
				wrong.Add($"{what}: refusing, an ill-formed text matched");
		}

		Assert.True(wrong.Count == 0, $"{wrong.Count} differ:\n" + string.Join("\n", wrong.Take(20)));
		Assert.True(illFormed > 2000, "ill-formed texts: " + illFormed.ToString(CultureInfo.InvariantCulture));

		WordsAreTheRenderers(Json, Rule, Enumerable.Range(0, texts.Count).SelectMany(i => answers[i].Select(form => ($"seed {Seed}, text {i}", form.Key, form.Value.Answer, form.Value.Said))));

		// The seed is fixed, so what the run read is too: how many the grammar refused in front of the ill-formed byte, and
		// how many were left out for a character of four bytes.
		Assert.Equal((MutatedRefusedFirst, MutatedLeftOut), (earlier, left));
	}

	const int MutatedRefusedFirst = 506;
	const int MutatedLeftOut      = 0;

	/// <summary>The words a C parser refuses a character of four bytes in, until it reads one as the two elements it is.</summary>
	const string NotRead = "Input holds a character of four bytes, which this parser does not read yet.";

	/// <summary>
	/// What a C reading answers on a text that holds a character of four bytes. It cannot pass one, as it decodes every
	/// character it passes, and does not read it yet: so it either stops at the first, answering so (at its byte through
	/// UTF-8, at its first unit through UTF-16), or never decodes it and answers what the C# parser answers, every
	/// look at it the byte test of a class of ASCII, a literal or a door, each of which fails there as on its first unit
	/// in C#. Which of the two, is counted.
	/// </summary>
	static bool FourBytesAnswered(string text, Answer expected, Answer units, Answer bytes, List<string> wrong, string what)
	{
		var first = text.IndexOf(text.First(char.IsSurrogate));
		var stops = units.Error == NotRead;

		if (stops)
		{
			if (units != new Answer("NoMatch", first, 0, null, NotRead, Said(NotRead, first)))
				wrong.Add($"{what}, from UTF-16: a stop expected at {first}, answered {units}");

			var at = Bytes(text, first);

			if (bytes != new Answer("NoMatch", at, 0, null, NotRead, Said(NotRead, at)))
				wrong.Add($"{what}, from UTF-8: a stop expected at {at}, answered {bytes}");

			return true;
		}

		Answer Worded(Answer one, Answer answered)
		{
			return answered.Error is null ? one : one with { Error = answered.Error, Message = Said(answered.Error, one.Position) };
		}

		if (Worded(expected, units) != units)
			wrong.Add($"{what}, from UTF-16: expected {expected} or a stop at {first}, answered {units}");

		var inBytes = InBytes(expected, position => Bytes(text, position));

		if (Worded(inBytes, bytes) != bytes)
			wrong.Add($"{what}, from UTF-8: expected {inBytes} or a stop, answered {bytes}");

		return false;
	}

	/// <summary>
	/// A character of four bytes does not end the host: the C parser refuses it, where its reading comes to one, in words
	/// of its own, through all four forms, and otherwise answers as the C# parser. The JSON corpus's nine such inputs and
	/// the Unicode grammar's texts with one put in.
	/// </summary>
	[Fact]
	public void TheCTargetRefusesACharacterOfFourBytesItDoesNotReadYet()
	{
		var corpus = Corpus().Where(static one => !Slices.ReadableInC(one.Text)).ToList();

		Assert.Equal(HeldOutOfC, corpus.Select(static one => one.Name));

		var answers = InC("TargetFourBytes", Json, "ParseJson", Rule, [.. corpus.Select(static one => new Input(Forms.All, Strict.GetBytes(one.Text), one.Text))], recording: false);
		var wrong   = new List<string>();
		var stopped = new List<string>();

		for (var i = 0; i < corpus.Count; i++)
		{
			var one = answers[i];

			if (one["R"].Answer != one[""].Answer || one["W"].Answer != one["U"].Answer || !Same(one["R"].Said, one[""].Said) || !Same(one["W"].Said, one["U"].Said))
				wrong.Add($"{corpus[i].Name}: replacing, well-formed text is read otherwise than refusing");

			if (FourBytesAnswered(corpus[i].Text, Reference(corpus[i].Text), one["U"].Answer, one[""].Answer, wrong, corpus[i].Name))
				stopped.Add(corpus[i].Name);
		}

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
		Assert.True(stopped.SequenceEqual(StoppedByFourBytes), string.Join(", ", stopped));

		// The Unicode grammar: each written text with a character of four bytes put in at every place.
		var program = Reading.Program(TextGrammars.Unicode);
		var stops   = 0;
		var texts   = 0;

		foreach (var entry in new[] { "ParseStart", "ParseExact", "ParseFolded", "ParseEuro" })
		{
			var mine = UnicodeTexts().Where(one => one.Entry == entry).Select(static one => one.Text).Take(40)
				.SelectMany(static text => Enumerable.Range(0, text.Length + 1).Select(at => text.Insert(at, at % 2 == 0 ? "😀" : "\U0010FFFF"))).Distinct().ToList();

			var read   = InC("TargetFourBytes-" + entry, program, entry, entry[5..], [.. mine.Select(static text => new Input(Forms.Utf8 | Forms.Utf16, Strict.GetBytes(text), text))], recording: true);
			var method = typeof(UnicodeParser).GetMethod("Try" + entry, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!;

			for (var i = 0; i < mine.Count; i++)
			{
				if (FourBytesAnswered(mine[i], Matched(method.Invoke(null, [mine[i]])!, Twin.Canon), read[i]["U"].Answer, read[i][""].Answer, wrong, entry + " on " + Twin.Quoted(mine[i])))
					stops++;

				texts++;
			}
		}

		Assert.True(wrong.Count == 0, $"{wrong.Count} differ:\n" + string.Join("\n", wrong.Take(20)));
		Assert.True((texts, stops) == (UnicodeFourBytesTexts, UnicodeStoppedByFourBytes), $"texts {texts}, stopped {stops}");
	}

	/// <summary>Of <see cref="HeldOutOfC"/>, those whose reading comes to the character of four bytes; the rest the grammar refuses in front of it.</summary>
	static readonly string[] StoppedByFourBytes =
	[
		"y_string_nonCharacterInUTF-8_U+10FFFF.json", "y_string_reservedCharacterInUTF-8_U+1BFFF.json", "y_string_utf8.json",
		"wide then wrong", "pair then comma", "open wide string", "wide value",
	];

	/// <summary>The Unicode grammar's texts with a character of four bytes put in, and those whose reading comes to it.</summary>
	const int UnicodeFourBytesTexts     = 1133;
	const int UnicodeStoppedByFourBytes = 417;

	/// <summary>
	/// The Unicode grammar over its texts mutated into ill-formed UTF-8, from a fixed seed, through the UTF-8 form both
	/// ways, as the JSON grammar is read in <see cref="TheCTargetReadsIllFormedUtf8AsDotNetDecodesIt"/>: literals that
	/// ignore case with spellings of other lengths, <c>any{#q}</c> counted in units, a reference to a bound text, classes
	/// beyond ASCII and their doors, each met with an ill-formed byte. Refusing: the C# parser's refusal over the text
	/// replaced where it stands in front of the first ill-formed byte, otherwise "Input is not UTF-8." there. Replacing:
	/// the C# parser over the text .NET's replacing decoder makes.
	/// </summary>
	[Fact]
	public void TheCTargetReadsTheUnicodeGrammarOnIllFormedUtf8AsDotNetDecodesIt()
	{
		const int Seed = 77;

		var random  = new Random(Seed);
		var program = Reading.Program(TextGrammars.Unicode);
		var wrong   = new List<string>();
		var counts  = new List<(string Entry, int IllFormed, int Earlier, int Accepted)>();

		byte[] edges = [0x80, 0xBF, 0xC0, 0xC1, 0xC2, 0xD0, 0xDF, 0xE0, 0xE2, 0xED, 0xEF, 0xF0, 0xF4, 0xF5, 0xFF];

		foreach (var entry in new[] { "ParseStart", "ParseExact", "ParseFolded", "ParseEuro" })
		{
			var written = UnicodeTexts().Where(one => one.Entry == entry).Select(static one => Strict.GetBytes(one.Text)).ToList();
			var texts   = new List<byte[]>();

			while (texts.Count < 1500)
			{
				var text = new List<byte>(written[random.Next(written.Count)]);

				// One or two bytes changed or put in; among them, a cut into a character of two or three bytes.
				for (var j = random.Next(1, 3); j > 0; j--)
				{
					var at = random.Next(text.Count + 1);

					switch (random.Next(3))
					{
						case 0 when at < text.Count: text[at] = edges[random.Next(edges.Length)]; break;
						case 1 when at < text.Count: text.RemoveAt(at); break;
						default:                     text.Insert(at, edges[random.Next(edges.Length)]); break;
					}
				}

				byte[] bytes = [.. text];

				if (Slices.ReadableInC(Replaced(bytes).Text))
					texts.Add(bytes);
			}

			var answers   = InC("TargetUnicodeMutated-" + entry, program, entry, entry[5..], [.. texts.Select(static bytes => new Input(Forms.Utf8 | Forms.Utf8Replace, bytes, null))], recording: true);
			var method    = typeof(UnicodeParser).GetMethod("Try" + entry, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!;
			var illFormed = 0;
			var earlier   = 0;
			var accepted  = 0;

			for (var i = 0; i < texts.Count; i++)
			{
				var bytes = texts[i];
				var what  = $"seed {Seed}, {entry}, text {i} ({Convert.ToHexString(bytes)})";

				long stops;

				try
				{
					Strict.GetString(bytes);
					stops = bytes.Length;
				}
				catch (DecoderFallbackException refused)
				{
					stops = refused.Index;
					illFormed++;
				}

				var (text, sources) = Replaced(bytes);
				var replaced        = InBytes(Matched(method.Invoke(null, [text])!, Twin.Canon), position => sources[position]);
				var refusing        = answers[i][""].Answer;
				var replacing       = answers[i]["R"].Answer;

				Answer expected;

				if (stops == bytes.Length || replaced.Error is not null && replaced.Position < stops)
				{
					expected = replaced;
					earlier += stops == bytes.Length ? 0 : 1;
				}
				else
					expected = new Answer("NoMatch", stops, 0, null, "Input is not UTF-8.", "Input is not UTF-8 at " + stops.ToString(CultureInfo.InvariantCulture) + ".");

				if ((expected.Error is null || refusing.Error is null || expected.Error.StartsWith("Input is not", StringComparison.Ordinal) ? expected : expected with { Error = refusing.Error, Message = refusing.Message }) != refusing)
					wrong.Add($"{what}, refusing: expected {expected}, answered {refusing}");

				if ((replacing.Error is null ? replaced : replaced with { Error = replacing.Error, Message = replacing.Message }) != replacing)
					wrong.Add($"{what}, replacing: expected {replaced}, answered {replacing}");

				accepted += replacing.Outcome == "Success" ? 1 : 0;
			}

			WordsAreTheRenderers(program, entry[5..], Enumerable.Range(0, texts.Count).SelectMany(i => answers[i].Select(form => ($"seed {Seed}, {entry}, text {i}", form.Key, form.Value.Answer, form.Value.Said))));
			counts.Add((entry, illFormed, earlier, accepted));
		}

		Assert.True(wrong.Count == 0, $"{wrong.Count} differ:\n" + string.Join("\n", wrong.Take(20)));

		// The seed is fixed, so what the run read is too: by entry, the texts ill-formed, those the grammar refused in
		// front of the ill-formed byte, and those accepted replaced.
		var read = string.Join("; ", counts.Select(static one => $"{one.Entry} {one.IllFormed}/{one.Earlier}/{one.Accepted}"));

		Assert.True(read == UnicodeMutated, read);
	}

	const string UnicodeMutated = "ParseStart 1372/508/19; ParseExact 1409/199/5; ParseFolded 1447/109/4; ParseEuro 1376/227/10";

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
