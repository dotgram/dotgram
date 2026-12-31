using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A reading's recorder, given back on its thread once what it said is copied out, is taken by the next reading of the
/// grammar there: what any reading says is what it says with a recorder of its own, whatever was read before it on the
/// thread, kept, thrown or left half done.
/// </summary>
[Collection(typeof(RefusalParityTests.WebGraphReaders))]
public sealed class RefusalRecorderReuseTests
{
	/// <summary>
	/// Lexemes, a look and a rule that recurses through it: every part of a recorder a reading may leave set; and the same
	/// read element by element, each element recording as it is read.
	/// </summary>
	const string Grammar =
		"trivia = none\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'z']+\n" +
		"}\n" +
		"Start : @string = v: V & eof => @(v)\n" +
		"Item : @string = v: V & ';' => @(v)\n" +
		"Items : @string[] = Item*\n" +
		"V : @string = '[' & ('!' & ?=S)? & s: S & ']' => @(\"[\" + s + \"]\") | n: Lexical.Name => @(n)\n" +
		"S : @string = n: Lexical.Name & ('/' & v: V)? => @(v is null ? n : n + \"/\" + v)\n" +
		"parse Start\n" +
		"parse Items as Each yield : @string\n";

	/// <summary>Refused and accepted, at the start, inside the look, inside a lexeme, and where the input runs out.</summary>
	static readonly string[] Inputs =
	[
		"", "]", "[", "a/", "[a/b", "[a/b]", "[!a/[b", "[!a/", "[!a/[!b/c]]", "[!ab/[!c/d]", "[!a b]", "a b", "[!", "[a/[b/[c/]]]",
		"[!a/[!b/[!c/",
	];

	/// <summary>Refusals kept as matches, each read after every other was made: each says what it says read at once, alone.</summary>
	[Fact]
	public void A_refusal_kept_says_what_it_said_after_other_readings_on_the_thread()
	{
		CollectibleContext.Run(nameof(RefusalRecorderReuseTests), Image(depth: null), assembly =>
		{
			var alone = Inputs.Select(input => Alone(assembly, input)).ToList();
			var kept  = Inputs.Select(input => Try(assembly, input)).ToList();

			Assert.Equal(alone, kept.Select(Said).ToList());
			Assert.Contains(alone, static one => one.StartsWith("NoMatch", StringComparison.Ordinal));
			Assert.Contains(alone, static one => one.StartsWith("ok", StringComparison.Ordinal));
		});
	}

	/// <summary>
	/// A recorder given back with every count and mark set as a reading half done would leave them, and a reading that
	/// threw inside a look: the readings after either say what a recorder of their own says.
	/// </summary>
	[Fact]
	public void A_recorder_given_back_in_any_state_and_a_reading_that_threw_leave_nothing_behind()
	{
		CollectibleContext.Run(nameof(RefusalRecorderReuseTests), Image(depth: 4), assembly =>
		{
			var alone  = Inputs.Select(input => Alone(assembly, input)).ToList();
			var tables = Tables(assembly);
			var dirty  = tables.GetType().GetMethod("Recorder", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tables, [0, -1L])!;

			foreach (var (name, value) in new (string, object)[]
			{
				("Furthest", 7L), ("Starved", true), ("Cut", true), ("Quiet", 2), ("Negative", 1), ("Publication", 5), ("_count", 3),
				("_made", 1000L), ("_marked", 999L), ("_scope", 3), ("_opened", 9), ("_lookedCount", 2), ("_looks", 2), ("_lookAt", 4L),
				("_kept", 6L),
			})
				dirty.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.SetValue(dirty, value);

			tables.GetType().GetMethod("Return", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tables, [dirty]);

			Assert.Equal(alone, Inputs.Select(input => Said(Try(assembly, input))).ToList());

			// Deeper than the grammar may go, inside the look: the reading throws, after a refusal gave a recorder back.
			var deep = string.Concat(Enumerable.Repeat("[!a/", 6)) + "a" + new string(']', 6);

			Assert.StartsWith("Incomplete", Said(Try(assembly, "[!a/[b")), StringComparison.Ordinal);

			var thrown = Assert.Throws<TargetInvocationException>(() => Try(assembly, deep));

			Assert.IsType<InsufficientExecutionStackException>(thrown.InnerException);
			Assert.Equal(alone, Inputs.Select(input => Said(Try(assembly, input))).ToList());
		});
	}

	/// <summary>The elements of one enumeration take turns with one recorder: an element more costs no recorder more.</summary>
	[Fact]
	public void An_enumeration_takes_one_recorder_for_all_its_elements()
	{
		CollectibleContext.Run(nameof(RefusalRecorderReuseTests), Image(depth: null), assembly =>
		{
			var tables   = Tables(assembly);
			var recorder = tables.GetType().GetMethod("Recorder", BindingFlags.Instance | BindingFlags.NonPublic)!;
			var make     = (Func<int, long, object>)Delegate.CreateDelegate(typeof(Func<int, long, object>), tables, recorder);
			var few      = string.Concat(Enumerable.Repeat("a;", 100));
			var many     = string.Concat(Enumerable.Repeat("a;", 200));

			Forget(assembly);
			make(0, -1);
			Forget(assembly);

			var before = GC.GetAllocatedBytesForCurrentThread();

			make(0, -1);

			var one = GC.GetAllocatedBytesForCurrentThread() - before;

			Assert.Equal(100, Each(assembly, few).Count);
			Assert.Equal(200, Each(assembly, many).Count);

			before = GC.GetAllocatedBytesForCurrentThread();
			Each(assembly, few);

			var fewBytes = GC.GetAllocatedBytesForCurrentThread() - before;

			before = GC.GetAllocatedBytesForCurrentThread();
			Each(assembly, many);

			var manyBytes = GC.GetAllocatedBytesForCurrentThread() - before;

			// A recorder an element would be a recorder's bytes an element at least.
			Assert.True(one > 0, "a recorder made costs bytes");
			Assert.True((manyBytes - fewBytes) / 100 < one, $"an element costs {(manyBytes - fewBytes) / 100} B, a recorder {one} B");
		});
	}

	/// <summary>
	/// An enumeration read element by element by the methods, which take its recorder for the enumeration's life: with refused
	/// readings of the same grammar between its elements, and finished on another thread. Every element, and the refusal the
	/// last one ends in, is what the enumeration read at once, alone, says.
	/// </summary>
	[Fact]
	public void An_enumeration_says_what_it_says_alone_with_other_readings_between_its_elements_and_on_another_thread()
	{
		string[] lists = ["a;[b/c];[!d/e];", "a;[b/c];[d/", "a;[!b/[c];", "a;b;c", "a;]", "[a/b];;"];

		var options = RefusalParityMatrix.Options(RefusalParityMatrix.Methods, buffered: false);
		var result  = GramCompiler.Compile(Grammar, options);

		// The enumeration is read by the methods, which rent one recorder for it, and not by the sets of old.
		Assert.Contains("RefusalPlaces_DotGram.Tables.Recorder(", result.Sources[0].Text, StringComparison.Ordinal);

		CollectibleContext.Run(nameof(RefusalRecorderReuseTests), Image(depth: null), assembly =>
		{
			var alone = lists.Select(list =>
			{
				Forget(assembly);

				return Stepped(assembly, list, between: null, moveAfter: -1);
			}).ToList();

			var inside  = Alone(assembly, "[!a/[b");
			var after   = Alone(assembly, "a/");
			var answers = new List<string>();

			string Between(string input)
			{
				var said = Said(Try(assembly, input));

				answers.Add(said == (input == "a/" ? after : inside) ? "same" : input + " said " + said);

				return said;
			}

			var between = lists.Select(list => Stepped(assembly, list, between: () => Between("[!a/[b"), moveAfter: -1)).ToList();
			var moved   = lists.Select(list => Stepped(assembly, list, between: () => Between("a/"), moveAfter: 1)).ToList();

			Assert.Equal(alone, between);
			Assert.Equal(alone, moved);
			Assert.True(answers.Count > lists.Length, $"{answers.Count} readings between elements");
			Assert.All(answers, static one => Assert.Equal("same", one));
			Assert.Contains(alone, static one => one.Contains("refused: ", StringComparison.Ordinal));
			Assert.Contains(alone, static one => !one.Contains("refused: ", StringComparison.Ordinal));
		});
	}

	/// <summary>
	/// The elements the enumeration of <paramref name="list"/> gives, and the refusal it ends in, as one line: read one element
	/// at a time, with <paramref name="between"/> read after each, and the rest read on another thread past the element
	/// numbered <paramref name="moveAfter"/>.
	/// </summary>
	static string Stepped(Assembly assembly, string list, Func<string>? between, int moveAfter)
	{
		var each    = (IEnumerable<string>)assembly.GetType("Grammar")!.GetMethod("Each", [typeof(string)])!.Invoke(null, [list])!;
		var read    = new List<string>();
		var walker  = each.GetEnumerator();
		var refused = (string?)null;

		void Step(int count)
		{
			try
			{
				for (var i = 0; i < count && walker.MoveNext(); i++)
				{
					read.Add(walker.Current);
					between?.Invoke();
				}
			}
			catch (FormatException thrown)
			{
				refused = thrown.Message;
			}
		}

		if (moveAfter < 0)
			Step(int.MaxValue);
		else
		{
			Step(moveAfter + 1);

			if (refused is null)
			{
				var other = new System.Threading.Thread(() => Step(int.MaxValue));

				other.Start();
				other.Join();
			}
		}

		walker.Dispose();

		return string.Join(" ", read) + (refused is null ? "" : " refused: " + refused);
	}

	/// <summary>
	/// A search tries its rule at every place until one reads it: an attempt that fails is not said, and costs no recorder,
	/// so a hundred more of them cost less than one.
	/// </summary>
	[Fact]
	public void A_search_makes_no_recorder_for_an_attempt_that_fails()
	{
		var options = RefusalParityMatrix.Options(RefusalParityMatrix.Methods, buffered: false);
		var result  = GramCompiler.Compile(Grammar + "find Item as Found\n", options);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var image = EmittedCode.Image(result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		CollectibleContext.Run(nameof(RefusalRecorderReuseTests), image, assembly =>
		{
			var tables   = Tables(assembly);
			var recorder = tables.GetType().GetMethod("Recorder", BindingFlags.Instance | BindingFlags.NonPublic)!;
			var make     = (Func<int, long, object>)Delegate.CreateDelegate(typeof(Func<int, long, object>), tables, recorder);
			var found    = assembly.GetType("Grammar")!.GetMethod("Found", [typeof(string)])!;
			var few      = new string('-', 100) + "a;";
			var many     = new string('-', 200) + "a;";

			int Count(string input)
			{
				return ((System.Collections.IEnumerable)found.Invoke(null, [input])!).Cast<object>().Count();
			}

			Forget(assembly);
			make(0, -1);
			Forget(assembly);

			var before = GC.GetAllocatedBytesForCurrentThread();

			make(0, -1);

			var one = GC.GetAllocatedBytesForCurrentThread() - before;

			Assert.Equal(1, Count(few));
			Assert.Equal(1, Count(many));

			before = GC.GetAllocatedBytesForCurrentThread();
			Count(few);

			var fewBytes = GC.GetAllocatedBytesForCurrentThread() - before;

			before = GC.GetAllocatedBytesForCurrentThread();
			Count(many);

			var manyBytes = GC.GetAllocatedBytesForCurrentThread() - before;

			Assert.True(one > 0, "a recorder made costs bytes");
			Assert.True(manyBytes - fewBytes < one, $"a hundred attempts more cost {manyBytes - fewBytes} B, a recorder {one} B");
		});
	}

	/// <summary>
	/// The web package's methods read over a spread of the review harness's inputs, every form, three times in one process:
	/// in order, in a shuffled order, and with no recorder kept between readings. Every answer and message is the same.
	/// </summary>
	[Fact]
	public void The_web_messages_are_the_same_with_recorders_given_back_or_not_and_in_any_order()
	{
		var build = RefusalParityTests.WebBuilds.Value.First(static one => one.Machine == RefusalParityMatrix.Methods && one.PrefixTables && one.WordTables);
		var asks  = RefusalParity.Web
			.SelectMany(static entry => RefusalParityCorpus.Spread(RefusalParity.Inputs(entry.Seeds, 5000), 40).Select(input => (entry.Host, entry.Method, Input: input)))
			.ToList();

		CollectibleContext.Run(nameof(RefusalRecorderReuseTests), build.Image, assembly =>
		{
			string Read((string Host, string Method, string Input) ask)
			{
				var cells = RefusalParityMatrix.Ask(assembly.GetType(ask.Host)!, build.Plans[ask.Host], ask.Input, [null, 1], ask.Method);

				return string.Join("\n", cells.Select(static cell => $"{cell.Form} {cell.Ran} {cell.Outcome}@{cell.Position}: {cell.Error} = {cell.Value}"));
			}

			var inOrder  = asks.ToDictionary(static ask => ask, Read);
			var random   = new Random(7);
			var shuffled = asks.OrderBy(_ => random.Next()).ToDictionary(static ask => ask, Read);
			var alone    = asks.ToDictionary(static ask => ask, ask =>
			{
				Forget(assembly);

				return Read(ask);
			});

			var differ = asks
				.Where(ask => inOrder[ask] != shuffled[ask] || inOrder[ask] != alone[ask])
				.Select(ask => $"{ask.Host}.{ask.Method} \"{RefusalParity.Escape(ask.Input)}\":\n  in order {inOrder[ask]}\n  shuffled {shuffled[ask]}\n  alone {alone[ask]}")
				.Take(10)
				.ToList();

			Assert.True(asks.Count > 100, $"{asks.Count} readings");
			Assert.True(differ.Count == 0, string.Join("\n", differ));
		});
	}

	/// <summary>The grammar compiled for the methods, counted to the depth given.</summary>
	static byte[] Image(int? depth)
	{
		var options = RefusalParityMatrix.Options(RefusalParityMatrix.Methods, buffered: false);

		options.Depth = depth;

		var result = GramCompiler.Compile(Grammar, options);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return EmittedCode.Image(result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	/// <summary>The tables of the grammar's methods, which give its recorders out and take them back.</summary>
	static object Tables(Assembly assembly)
	{
		var places = assembly.GetTypes().Single(static type => type.Name == "RefusalPlaces_DotGram");

		return places.GetField("Tables", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null)!;
	}

	/// <summary>No recorder kept on this thread by any tables of the assembly: the next reading makes its own.</summary>
	static void Forget(Assembly assembly)
	{
		foreach (var type in assembly.GetTypes().Where(static type => type.Name == "RefusalTables_DotGram"))
			type.GetField("_spare", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, null);
	}

	/// <summary>The elements the enumeration of the input gives, every one.</summary>
	static List<string> Each(Assembly assembly, string input)
	{
		var each = (IEnumerable<string>)assembly.GetType("Grammar")!.GetMethod("Each", [typeof(string)])!.Invoke(null, [input])!;

		return [.. each];
	}

	/// <summary>The match the grammar answers the input with, kept and not yet asked anything.</summary>
	static object Try(Assembly assembly, string input)
	{
		return assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;
	}

	/// <summary>What the input is answered with read by a reading with a recorder of its own, at once.</summary>
	static string Alone(Assembly assembly, string input)
	{
		Forget(assembly);

		return Said(Try(assembly, input));
	}

	/// <summary>The answer as one line: the value, or the outcome, where and the message.</summary>
	static string Said(object match)
	{
		object? Read(string member)
		{
			return match.GetType().GetProperty(member)!.GetValue(match);
		}

		return (bool)Read("IsSuccess")!
			? $"ok {Read("Value")}"
			: $"{Read("Outcome")}@{Read("Position")}: {Read("Error")}";
	}
}
