using System;
using System.Linq;
using System.Text;
using System.Threading;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A store grown by a whole reading is still there for the next one, however many small readings
/// of the same class come between them, and whether or not a collection does.
/// </summary>
/// <remarks>
/// <para>
/// A host that reads a whole text and then parts of it from a position (a positional entry, the way
/// a Markdown leaf is read whole and its link tails one at a time) rents the same pools for both. The
/// pools used to count every reading that left a store mostly unused as one idle round, and let the
/// store go weakly at the eighth: so eight small readings between two whole ones, or a whole reading
/// followed by eight small ones of its own, left the store to the collector, and what the next whole
/// reading allocated depended on whether a collection had come in between. It cost 1.6 MB or 39 MB
/// for the same reading of four hundred thousand tokens, and 0.8 MB or 25 MB for twenty thousand
/// words read by the engine.
/// </para>
/// <para>
/// So each reading is measured here after the same history twice, once with a forced collection
/// just before it and once without, and after none, eight or many small readings. Bytes on the
/// reading's own thread, not time: the question is whether the store was built again.
/// </para>
/// </remarks>
public sealed class StoreThroughSmallReadsTests(ITestOutputHelper output)
{
	/// <summary>Read over tokens: the lexer's buffer, the tape and the direct value store.</summary>
	const string Tokens = """
		trivia = { ' '* }
		Start : @int[] = Item* & eof
		Item  : @int   = "ab" => @(2) | "cd" => @(3)
		positional parse Start
		positional parse Item
		""";

	/// <summary>Read over characters by the engine: its arena.</summary>
	const string Characters = """
		trivia = none
		Start : @int[] = Item* & eof
		Item  : @int   = w: { ['a'..'z']+ } => @(w.Length) | { ' '+ } => @(0)
		positional parse Start
		positional parse Item
		""";

	/// <summary>
	/// Within five per cent: the reading builds the same result every time, and what differs is only
	/// whether a store was built again, which costs a multiple and not a few per cent.
	/// </summary>
	const double Within = 0.05;

	/// <summary>
	/// Small readings between whole ones: none, eight and many, with and without a collection just
	/// before the whole reading that is measured.
	/// </summary>
	[Theory]
	[InlineData("engine", 20_000)]
	[InlineData("tokens", 20_000)]
	[InlineData("tokens", 400_000)]
	public void Small_readings_between_whole_ones_do_not_cost_the_store(string reading, int words)
	{
		var (whole, small) = Readings(reading, words);

		var said = new StringBuilder();

		OnItsOwnThread(() =>
		{
			Warmed(whole, small);

			var alone = Spent(whole);

			said.Append($"{reading}, {words} words: {alone / 1e6:F2} MB after none");

			foreach (var between in new[] { 0, 8, 64, words / 4 })
				foreach (var collected in new[] { false, true })
				{
					small(between);

					if (collected)
						Collect();

					var spent = Spent(whole);

					said.Append($", {spent / 1e6:F2} after {between}{(collected ? " and a collection" : "")}");

					Assert.True(
						Math.Abs(spent - alone) <= Within * alone,
						$"{reading}, {words} words: the whole reading after {between} small ones" +
						(collected ? " and a collection" : "") +
						$" allocated {spent / 1e6:F2} MB against {alone / 1e6:F2} MB after none.");
				}
		});

		output.WriteLine(said.ToString());
	}

	/// <summary>
	/// A document read as a host reads one: the whole text, then a small reading at every fourth word.
	/// The small readings are the document's own, so no count of them may let the store go that the
	/// next document's whole reading wants.
	/// </summary>
	[Theory]
	[InlineData("engine", 20_000)]
	[InlineData("tokens", 20_000)]
	[InlineData("tokens", 400_000)]
	public void A_document_read_whole_and_in_parts_costs_the_same_after_a_collection(string reading, int words)
	{
		var (whole, small) = Readings(reading, words);

		void Document()
		{
			whole();
			small(words / 4);
		}

		OnItsOwnThread(() =>
		{
			Warmed(whole, small);
			Document();
			Document();

			var quiet = Spent(Document);

			Collect();

			var collected = Spent(Document);

			output.WriteLine($"{reading}, {words} words: a document {quiet / 1e6:F2} MB, after a collection {collected / 1e6:F2} MB");

			Assert.True(
				Math.Abs(collected - quiet) <= Within * quiet,
				$"{reading}, {words} words: a document after a collection allocated {collected / 1e6:F2} MB " +
				$"against {quiet / 1e6:F2} MB without one.");
		});
	}

	/// <summary>
	/// The same document read eight times in a row, once with a collection between every two readings
	/// and once without: where a collection lands between documents, as a server's do, it costs no
	/// document a rebuild, which is to say that no document ends with a store held only weakly.
	/// </summary>
	[Theory]
	[InlineData("engine", 20_000)]
	[InlineData("tokens", 20_000)]
	[InlineData("tokens", 400_000)]
	public void A_document_read_again_after_every_collection_costs_no_rebuild(string reading, int words)
	{
		var (whole, small) = Readings(reading, words);

		void Document()
		{
			whole();
			small(words / 4);
		}

		long Eight(bool collected)
		{
			var spent = 0L;

			for (var document = 0; document < 8; document++)
			{
				if (collected && document > 0)
					Collect();

				spent += Spent(Document);
			}

			return spent;
		}

		OnItsOwnThread(() =>
		{
			Warmed(whole, small);
			Document();

			var quiet     = Eight(collected: false);
			var collected = Eight(collected: true);

			output.WriteLine($"{reading}, {words} words: eight documents {quiet / 1e6:F2} MB, with a collection between every two {collected / 1e6:F2} MB");

			Assert.True(
				collected <= (1 + Within) * quiet,
				$"{reading}, {words} words: eight documents with a collection between every two allocated {collected / 1e6:F2} MB " +
				$"against {quiet / 1e6:F2} MB without.");
		});
	}

	/// <summary>
	/// The same rule of the same publication read from a position, eight times over a short text,
	/// between two whole readings of a long one: a form of its own, so its readings do not cost the
	/// whole reading's store either.
	/// </summary>
	[Theory]
	[InlineData("engine", 20_000)]
	[InlineData("tokens", 400_000)]
	public void The_same_rule_read_from_a_position_does_not_cost_the_whole_readings_store(string reading, int words)
	{
		ThroughEightPieces(reading, words, windowed: false);
	}

	/// <summary>
	/// And read in a window, the twin of the form from a position: eight windows over a short text
	/// between two whole readings of a long one cost the whole reading's store nothing either.
	/// </summary>
	[Theory]
	[InlineData("engine", 20_000)]
	[InlineData("tokens", 400_000)]
	public void The_same_rule_read_in_a_window_does_not_cost_the_whole_readings_store(string reading, int words)
	{
		ThroughEightPieces(reading, words, windowed: true);
	}

	/// <summary>
	/// What a whole reading of <paramref name="words"/> words costs after eight pieces of the same rule
	/// read from a position or in a window, with and without a collection, against what it costs alone.
	/// </summary>
	void ThroughEightPieces(string reading, int words, bool windowed)
	{
		var grammar = Compiled(reading);
		var text    = Text(words);
		var form    = windowed ? "in a window" : "from a position";
		var said    = new StringBuilder();

		OnItsOwnThread(() =>
		{
			grammar.Whole(text);
			grammar.Whole(text);

			var alone = Spent(() => grammar.Whole(text));

			foreach (var collected in new[] { false, true })
			{
				for (var read = 0; read < 8; read++)
				{
					if (windowed)
						grammar.WindowedStart("ab cd", 0, 5);
					else
						grammar.PlacedStart("ab cd", 0);
				}

				if (collected)
					Collect();

				var spent = Spent(() => grammar.Whole(text));

				said.Append($"{reading}, {words} words: {alone / 1e6:F2} MB alone, {spent / 1e6:F2} MB after eight {form}{(collected ? " and a collection" : "")}; ");

				Assert.True(
					Math.Abs(spent - alone) <= Within * alone,
					$"{reading}, {words} words: the whole reading after eight of the same rule {form}" +
					(collected ? " and a collection" : "") +
					$" allocated {spent / 1e6:F2} MB against {alone / 1e6:F2} MB.");
			}
		});

		output.WriteLine(said.ToString());
	}

	/// <summary>
	/// The SAME entry's small readings still let the store go at the eighth: a store grown once by a
	/// huge reading is not kept through a run of small ones of that reading, which is what a thread
	/// whose work has shrunk for good looks like.
	/// </summary>
	[Theory]
	[InlineData("engine", 20_000)]
	[InlineData("tokens", 400_000)]
	public void The_same_entrys_small_readings_let_the_store_go_at_the_eighth(string reading, int words)
	{
		var grammar = Compiled(reading);
		var text    = Text(words);
		var said    = new StringBuilder();

		OnItsOwnThread(() =>
		{
			grammar.Whole(text);
			grammar.Whole(text);

			var alone = Spent(() => grammar.Whole(text));

			for (var read = 0; read < 8; read++)
				grammar.Whole("ab cd");

			Collect();

			var spent = Spent(() => grammar.Whole(text));

			said.Append($"{reading}, {words} words: {alone / 1e6:F2} MB alone, {spent / 1e6:F2} MB after eight small whole readings and a collection");

			Assert.True(
				spent > 4 * alone,
				$"{reading}, {words} words: the whole reading after eight small ones of its own and a collection " +
				$"allocated {spent / 1e6:F2} MB against {alone / 1e6:F2} MB: the store was kept.");
		});

		output.WriteLine(said.ToString());
	}

	/// <summary>
	/// The first reading from a position in a text cuts the whole text into tokens and keeps them for
	/// the next such reading: into a buffer of its own, and not the one the whole reading grew, which
	/// it would keep out of the pool for good. Each round is a new text, so what is measured is not a
	/// first time.
	/// </summary>
	[Fact]
	public void The_first_reading_from_a_position_takes_nothing_from_the_whole_readings_store()
	{
		var grammar = Compiled("tokens");
		var said    = new StringBuilder();
		var worse   = 0;

		OnItsOwnThread(() =>
		{
			for (var round = 1; round <= 3; round++)
			{
				var text = Text(400_000);

				grammar.Whole(text);
				grammar.Whole(text);

				var alone = Spent(() => grammar.Whole(text));

				grammar.Placed(text, 0);

				var spent = Spent(() => grammar.Whole(text));

				said.Append($"round {round}: {alone / 1e6:F2} MB alone, {spent / 1e6:F2} MB after the first reading from a position; ");

				if (Math.Abs(spent - alone) > Within * alone)
					worse++;
			}
		});

		output.WriteLine(said.ToString());

		// Every round is read before the verdict, so that a failure says whether it was a first time.
		Assert.True(worse == 0, said.ToString());
	}

	/// <summary>
	/// The first small readings of a text from a position, read twice in one process, each time over a
	/// new text: what the whole reading after them costs above the same reading alone. The first time
	/// may pay for what is made once (the tables, the first cutting's own buffer); the second may not:
	/// within half a megabyte or five per cent of the reading alone. They once cost nine megabytes on
	/// every new text, the whole reading's tokens, taken by the first cutting out of the pool for good.
	/// </summary>
	[Fact]
	public void The_first_small_readings_of_a_new_text_cost_the_next_whole_reading_nothing_the_second_time()
	{
		var grammar = Compiled("tokens");
		var above   = new long[2];
		var alone   = new long[2];

		OnItsOwnThread(() =>
		{
			for (var run = 0; run < 2; run++)
			{
				var text = Text(400_000);

				grammar.Whole(text);
				grammar.Whole(text);

				alone[run] = Spent(() => grammar.Whole(text));

				for (var read = 0; read < 8; read++)
					grammar.Placed(text, 3 * read);

				above[run] = Spent(() => grammar.Whole(text)) - alone[run];
			}
		});

		var said = $"the whole reading after the first eight small ones: {above[0] / 1e6:F2} MB over {alone[0] / 1e6:F2} MB alone the first time, " +
			$"{above[1] / 1e6:F2} MB over {alone[1] / 1e6:F2} MB the second";

		output.WriteLine(said);

		Assert.True(above[1] <= Math.Max(500_000, Within * alone[1]), said);
	}

	/// <summary>
	/// The grammar compiled for <paramref name="reading"/>, and its two readings over a text of
	/// <paramref name="words"/> words: the whole text, and a given number of single words read from
	/// a position, walking along it.
	/// </summary>
	static (Action Whole, Action<int> Small) Readings(string reading, int words)
	{
		var grammar = Compiled(reading);
		var text    = Text(words);
		var next    = 0;

		void Whole()
		{
			grammar.Whole(text);
		}

		void Small(int count)
		{
			for (var read = 0; read < count; read++)
			{
				grammar.Placed(text, 3 * next);

				next = (next + 1) % words;
			}
		}

		return (Whole, Small);
	}

	/// <summary>A text of <paramref name="words"/> words, a new string each time.</summary>
	static string Text(int words)
	{
		return string.Concat(Enumerable.Repeat("ab ", words));
	}

	/// <summary>
	/// The grammar compiled for <paramref name="reading"/>, read whole, from a position as an item or as
	/// the start, and in a window as the start.
	/// </summary>
	static (Action<string> Whole, Action<string, int> Placed, Action<string, int> PlacedStart, Action<string, int, int> WindowedStart) Compiled(string reading)
	{
		var tokens   = reading == "tokens";
		var compiled = GramCompiler.Compile(tokens ? Tokens : Characters, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Carrier       = CarrierKind.Deferred,
			Direct        = tokens,
			Lexical       = tokens,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity != GramSeverity.Info);

		var owner  = EmittedCode.Compile(Assert.Single(compiled.Sources).Text).GetType("Grammar")!;
		var whole  = owner.GetMethod("TryParseStart", [typeof(string)])!;
		var start  = owner.GetMethod("TryParseStart", [typeof(string), typeof(int)])!;
		var placed = owner.GetMethod("TryParseItem", [typeof(string), typeof(int)])!;
		var window = owner.GetMethod("TryParseStart", [typeof(string), typeof(int), typeof(int)])!;

		void Whole(string text)
		{
			Assert.True(Succeeded(whole.Invoke(null, [text])!));
		}

		void Placed(string text, int at)
		{
			Assert.True(Succeeded(placed.Invoke(null, [text, at])!));
		}

		void PlacedStart(string text, int at)
		{
			Assert.True(Succeeded(start.Invoke(null, [text, at])!));
		}

		void WindowedStart(string text, int at, int length)
		{
			Assert.True(Succeeded(window.Invoke(null, [text, at, length])!));
		}

		return (Whole, Placed, PlacedStart, WindowedStart);
	}

	static bool Succeeded(object match)
	{
		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!;
	}

	/// <summary>
	/// Every store grown and every table published, and the small readings' first time behind: the
	/// first small reading of a text costs what it costs once, and that is not the question here.
	/// </summary>
	static void Warmed(Action whole, Action<int> small)
	{
		whole();
		small(8);
		whole();
		whole();
	}

	static long Spent(Action what)
	{
		var before = GC.GetAllocatedBytesForCurrentThread();

		what();

		return GC.GetAllocatedBytesForCurrentThread() - before;
	}

	static void Collect()
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();
	}

	/// <summary>A thread of its own: the pools are the thread's, and the measure is of one thread.</summary>
	static void OnItsOwnThread(Action what)
	{
		Exception? failed = null;
		var thread = new Thread(
			() =>
			{
				try
				{
					what();
				}
				catch (Exception error)
				{
					failed = error;
				}
			},
			16 * 1024 * 1024);

		thread.Start();
		thread.Join();

		if (failed is not null)
			throw failed;
	}
}
