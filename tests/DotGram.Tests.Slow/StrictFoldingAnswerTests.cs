using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading.Tasks;

using DotGram.Generation;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every text of a small alphabet up to a length, read by the four strict address readers, with the readers of the
/// folding whitespace, the comment and its content counting their answers: no rule answers one position twice at one
/// end. The generator says so of those rules (<c>Machine.Doom.Apart.cs</c>, the shared run); this looks at what the
/// readers do, and leans on nothing the pins say.
/// </summary>
/// <remarks>
/// <para>
/// <b>An answer</b> is a reading of the rule handed back to its caller. A retry reads the tape again from where it
/// moved a way, so a rule read again on the way there hands back the reading it handed back before: that is a replay,
/// told by the tape still being replayed when the rule returns, and not counted. A rule entered where nothing is being
/// replayed begins afresh, and its answers from that position and that place on the tape are counted from nothing.
/// Within that, each answer must end where no earlier one did; one that does is what a place costs.
/// </para>
/// <para>
/// The counts are written into the generated reader, and the test shows first that they see two readings end together
/// where a grammar has them. <c>DOTGRAM_FOLDING_LONGEST</c> lengthens the texts and <c>DOTGRAM_FOLDING_ALPHABET</c> names
/// other characters; the default keeps the run short (six characters, twenty seconds), where nine took fourteen minutes
/// on eight threads.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
public sealed class StrictFoldingAnswerTests(ITestOutputHelper output)
{
	/// <summary>Folding whitespace, a comment, a quoted pair, an address: every character the rules tell apart.</summary>
	const string Alphabet = " \t\r\n(a)\\@";

	static int Longest => int.TryParse(Environment.GetEnvironmentVariable("DOTGRAM_FOLDING_LONGEST"), out var longest) ? longest : 6;

	/// <summary>The counter each counted reader calls, compiled beside it.</summary>
	const string Counter =
		"""
		namespace DotGram.Probes
		{
			public static class Answers
			{
				// The first end answered from each entry, and where there were more, all of them.
				[global::System.ThreadStatic] static global::System.Collections.Generic.Dictionary<(string, int, int), int> _first;
				[global::System.ThreadStatic] static global::System.Collections.Generic.Dictionary<(string, int, int), global::System.Collections.Generic.HashSet<int>> _more;
				[global::System.ThreadStatic] static global::System.Collections.Generic.Dictionary<string, long[]> _counts;

				public static void Begin()
				{
					_first?.Clear();
					_more?.Clear();
				}

				public static void Answer(string rule, int entry, int segment, bool afresh, bool replayed, int end)
				{
					if (replayed)
						return;

					_first  ??= new global::System.Collections.Generic.Dictionary<(string, int, int), int>();
					_more   ??= new global::System.Collections.Generic.Dictionary<(string, int, int), global::System.Collections.Generic.HashSet<int>>();
					_counts ??= new global::System.Collections.Generic.Dictionary<string, long[]>();

					if (!_counts.TryGetValue(rule, out var count))
						_counts[rule] = count = new long[3];

					var key = (rule, entry, segment);

					count[0]++;

					if (afresh || !_first.TryGetValue(key, out var first))
					{
						count[1]++;
						_first[key] = end;
						_more.Remove(key);

						return;
					}

					if (!_more.TryGetValue(key, out var ends))
						_more[key] = ends = new global::System.Collections.Generic.HashSet<int> { first };

					if (!ends.Add(end))
						count[2]++;
				}

				public static global::System.Collections.Generic.Dictionary<string, long[]> Take()
				{
					var taken = _counts ?? new global::System.Collections.Generic.Dictionary<string, long[]>();

					_counts = null;
					_first  = null;
					_more   = null;

					return taken;
				}
			}
		}
		""";

	[Fact]
	public void Two_runs_that_split_alike_are_seen_answering_twice()
	{
		const string source =
			"""
			namespace DotGram.Probes.Split { [DotGram.Gram(@"
				Start = P & '!'
				P     = '(' & P & ')' | Bs & Cs
				Bs    = 'b'*
				Cs    = 'b'*
				parse Start
				")] public static partial class G { } }
			""";

		var parse       = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
		var compilation = CSharpCompilation.Create(
			"DotGram.Probes.Split",
			[CSharpSyntaxTree.ParseText(source, parse, "Split.cs", cancellationToken: TestContext.Current.CancellationToken)],
			EmittedCode.References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		CSharpGeneratorDriver
			.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parse)
			.RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _, TestContext.Current.CancellationToken);

		string[] texts  = ["((bb))z", "bbbz"];
		var      counts = Run(generated, ".G.g.cs", static name => name == "P", "DotGram.Probes.Split.G", ["TryParseStart"], (texts.Length, index => texts[(int)index]));

		Assert.True(counts.TryGetValue("P", out var p) && p[2] > 0, "The counter saw no rule answer a position twice at one end where two runs split alike.");
	}

	[Fact]
	public void No_strict_reader_answers_a_position_twice_at_one_end()
	{
		var generated = MemoUnitGrammars.Generate(new MemoUnitGrammars.Shipped("Web", "DotGram.Web", null, "Rfc5322"), units: null);
		var texts     = Texts(Environment.GetEnvironmentVariable("DOTGRAM_FOLDING_ALPHABET") is { Length: > 0 } alphabet ? alphabet : Alphabet, Longest);
		var counts    = Run(
			generated.Output,
			".Rfc5322.g.cs",
			static name => name == "CurrentFws" || name.StartsWith("Comment_With", StringComparison.Ordinal) || name.StartsWith("Ccontent_With", StringComparison.Ordinal),
			"DotGram.Web.Rfc5322",
			["TryParseStrictAddrSpec", "TryParseStrictMailbox", "TryParseStrictMailboxList", "TryParseStrictAddressList"],
			texts);

		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{texts.Count:N0} texts up to {Longest} characters, each read by the four strict readers"));

		foreach (var (rule, count) in counts.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
			output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{rule}: {count[0]:N0} answers from {count[1]:N0} fresh entries, {count[2]:N0} at an end answered before"));

		// The whitespace is one rule of the grammar in every reader; the comment and its content are a copy a reader.
		Assert.Equal(9, counts.Count);
		Assert.All(counts, static pair => Assert.True(pair.Value[0] > 0, $"{pair.Key} never answered."));
		Assert.All(counts, static pair => Assert.True(pair.Value[2] == 0, $"{pair.Key} answered a position twice at one end {pair.Value[2]:N0} times."));
	}

	/// <summary>Every text of the alphabet up to the length, the empty one with them: how many, and the text at each index.</summary>
	static (long Count, Func<long, string> Text) Texts(string alphabet, int longest)
	{
		var count = 0L;
		var width = 1L;

		for (var length = 0; length <= longest; length++, width *= alphabet.Length)
			count += width;

		return (count, Text);

		string Text(long index)
		{
			var length = 0;

			for (var size = 1L; index >= size; size *= alphabet.Length)
			{
				index -= size;
				length++;
			}

			var text = new char[length];

			for (var i = length - 1; i >= 0; i--, index /= alphabet.Length)
				text[i] = alphabet[(int)(index % alphabet.Length)];

			return new string(text);
		}
	}

	/// <summary>
	/// The generated parser with the rules named counting their answers, compiled and read over every text by every
	/// entry named; the counts by rule: answers, fresh entries, answers at an end answered before.
	/// </summary>
	static Dictionary<string, long[]> Run(
		Compilation generated, string parserFile, Func<string, bool> counted, string host, string[] entries, (long Count, Func<long, string> Text) texts)
	{
		var tree    = generated.SyntaxTrees.Single(one => one.FilePath.EndsWith(parserFile, StringComparison.Ordinal));
		var patched = Counted(tree.ToString(), counted);
		var output  = generated
			.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(patched, (CSharpParseOptions)tree.Options, tree.FilePath))
			.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Counter, (CSharpParseOptions)tree.Options, "Answers.cs"));

		using var stream = new MemoryStream();

		var emitted = output.Emit(stream);

		Assert.True(emitted.Success, "The counted parser did not compile:\n" + string.Join("\n", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(20)));

		var counts = new Dictionary<string, long[]>(StringComparer.Ordinal);

		CollectibleContext.Run("StrictFoldingAnswers", context =>
		{
			var assembly = context.LoadFromStream(new MemoryStream(stream.ToArray()));
			var answers  = assembly.GetType("DotGram.Probes.Answers", throwOnError: true)!;
			var begin    = answers.GetMethod("Begin")!.CreateDelegate<Action>();
			var take     = answers.GetMethod("Take")!.CreateDelegate<Func<Dictionary<string, long[]>>>();
			var type     = assembly.GetType(host, throwOnError: true)!;
			var reads    = entries.Select(name => Reader(type, name)).ToList();
			var gather   = new object();

			Parallel.For(0L, texts.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, () => 0, (index, _, local) =>
			{
				var text = texts.Text(index);

				foreach (var read in reads)
				{
					begin();
					read(text);
				}

				return local;
			},
			_ =>
			{
				var taken = take();

				lock (gather)
					foreach (var (rule, count) in taken)
					{
						if (!counts.TryGetValue(rule, out var total))
							counts[rule] = total = new long[3];

						for (var i = 0; i < total.Length; i++)
							total[i] += count[i];
					}
			});
		});

		return counts;
	}

	/// <summary>A publication of the form <c>bool Name(string, out T)</c>, as a delegate.</summary>
	static Func<string, bool> Reader(Type type, string name)
	{
		var method = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
			.Single(one => one.Name == name && one.GetParameters() is [{ ParameterType: var text }, { ParameterType.IsByRef: true }] && text == typeof(string));
		var input  = Expression.Parameter(typeof(string));
		var value  = Expression.Variable(method.GetParameters()[1].ParameterType.GetElementType()!);

		return Expression.Lambda<Func<string, bool>>(Expression.Block([value], Expression.Call(method, input, value)), input).Compile();
	}

	/// <summary>
	/// The parser with each rule's reader, where the rule is one counted, telling the counter every reading it hands
	/// back: where it was entered, whether the tape was being replayed there and whether it still is.
	/// </summary>
	static string Counted(string parser, Func<string, bool> counted)
	{
		const string head  = "public int Read_";
		const string start = "var s  = ways.Cursor;";
		const string found = "if (q >= 0)";
		const string given = "return q;";

		var text    = new System.Text.StringBuilder(parser.Length + 4096);
		var at      = 0;
		var patched = 0;

		for (var method = parser.IndexOf(head, StringComparison.Ordinal); method >= 0; method = parser.IndexOf(head, method + 1, StringComparison.Ordinal))
		{
			var name = parser.Substring(method + head.Length, parser.IndexOf('(', method) - method - head.Length);

			if (!counted(name))
				continue;

			var next    = parser.IndexOf("\n\t\t\tpublic ", method + 1, StringComparison.Ordinal);
			var begins  = parser.IndexOf(start, method, StringComparison.Ordinal);
			var answers = begins < 0 ? -1 : parser.IndexOf(found, begins, StringComparison.Ordinal);
			var returns = answers < 0 ? -1 : parser.IndexOf(given, answers, StringComparison.Ordinal);

			Assert.True(returns > 0 && (next < 0 || returns < next), $"Read_{name} is not written as the counter expects: a cursor kept at entry, then the answer returned.");

			text.Append(parser, at, begins + start.Length - at);
			text.Append(" var afresh_ = ways.Cursor == ways.Count;");
			text.Append(parser, begins + start.Length, returns - begins - start.Length);
			text.Append(CultureInfo.InvariantCulture, $"{{ global::DotGram.Probes.Answers.Answer(\"{name}\", pos, s, afresh_, ways.Cursor < ways.Count, q); return q; }}");

			at = returns + given.Length;
			patched++;
		}

		text.Append(parser, at, parser.Length - at);

		Assert.True(patched > 0, "No reader was counted.");

		return text.ToString();
	}
}
