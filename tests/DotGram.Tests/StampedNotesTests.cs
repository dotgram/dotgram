using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using DotGram.Grammar;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The notes a replay keeps for a repetition it found stamped (<c>Ways_DotGram.Notes</c>), beside the rows
/// of <see cref="FinishedTurnStepTests"/> that read them: what they take however often a parse reads its
/// repetitions again, what a replay reads where they are full, and that nothing another parse, another
/// thread or a parse given up left behind in them is ever read.
/// </summary>
/// <remarks>
/// Every answer is held to the reader that calls every turn again (<c>Machine.CallsOpeningTurnsAgain</c>),
/// which keeps no notes: whether, how far, the value and the message.
/// </remarks>
public sealed class StampedNotesTests
{
	/// <summary>
	/// Each of a choice's alternatives reads a list and then itself, and the text is refused after the last
	/// of them: the choice reads every list again from the first for each alternative below it, so the
	/// parse reads 2^n lists in n levels (GRAM4016), each a repetition the replays find stamped.
	/// </summary>
	const string Exponential = """
		trivia = none

		Start : string = E & eof
		E     : string = '[' & L & E & ']' | '[' & L & E & '}' | '.'
		L     : string = (' ' & Item)*
		Item  = Name & (' '? & '=' & Name)?
		Name  : string = ['a'..'z']+
		""";

	/// <summary>The same where the readings build, so that a replay that builds takes its notes back.</summary>
	const string ExponentialBuilding = """
		trivia = none

		Start : @string = e: E & eof => @(e)
		E     : @string = '[' & l: L & e: E & ']' => @(l + e) | '[' & l: L & e: E & '}' => @(l + e) | '.' => @(".")
		L     : @string = (' ' & i: Item)* => @(string.Join(",", i))
		Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + v)
		Name  : string = ['a'..'z']+
		""";

	/// <summary>
	/// A list whose items may hold a list of their own: the repetitions of every level stand at one place on
	/// the tape where the text opens them, and a replay that comes back through all of them writes all of
	/// their notes down at once.
	/// </summary>
	const string Recursive = """
		trivia = none

		Start : @string = v: Value & eof => @(v)
		Value : @string = n: Name => @(n) | '(' & (' ' & i: Item)* & ')' => @("(" + string.Join(",", i) + ")")
		Item  : @string = n: Name & (' '? & '=' & v: Value)? => @(n + "=" + v)
		Name  : string = ['a'..'z']+
		""";

	/// <summary>A list whose items ask the host, which can give the parse up in the middle of a turn.</summary>
	const string Guarded = """
		trivia = none

		Start : @string = l: List & eof => @(l)
		List  : @string = '(' & (' ' & i: Item)* & ')' => @(string.Join(",", i))
		Item  : @string = n: Name & when @(Grammar.Pass()) & (' '? & '=' & v: Name)? => @(n + "=" + v)
		Name  : string = ['a'..'z']+
		""";

	/// <summary>What <see cref="Guarded"/> asks: it throws when the count it is given runs out.</summary>
	const string GuardMembers = """
		internal static int Left = -1;

		internal static bool Pass()
		{
			if (Left > 0 && --Left == 0)
				throw new global::System.InvalidOperationException("given up");

			return true;
		}
		""";

	static readonly CarrierKind[] Carriers = [CarrierKind.Immediate, CarrierKind.Deferred];

	/// <summary>
	/// The exponential grammar's refused text at n levels: the repetitions are read again 2^n times, and
	/// the notes the replays begin for them stay within the bound the tape sets them, the larger of 128
	/// repetitions and half the places beside the tape — where they once took a record for every reading,
	/// 2^(n+1) - 2 of them. The answers are those of the reader that keeps no notes.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void The_notes_of_a_parse_that_reads_its_repetitions_again_exponentially_stay_within_the_tape(bool building)
	{
		var grammar = (building ? ExponentialBuilding : Exponential) + "\nparse Start\n";
		var stamped = 0;

		foreach (var carrier in Carriers)
		{
			var source = OpeningTurnStepTests.Source(grammar, carrier, counts: false, stepped: true);

			if (!source.Contains("ways.Stamped(", StringComparison.Ordinal))
				continue;

			stamped++;

			var parser = EmittedCode.Compile(source);
			var plain  = EmittedCode.Compile(OpeningTurnStepTests.Source(grammar, carrier, counts: false, stepped: false));

			foreach (var n in new[] { 4, 8, 12, 14 })
			{
				var input = Nested(n);

				Assert.Equal(Answer(plain, input), Answer(parser, input));

				var (noted, notes, stamps) = Notes(parser);
				var bound                  = Math.Max(1024, 4 * stamps);

				TestContext.Current.SendDiagnosticMessage($"{carrier}, building {building}, n {n}: {noted} notes taken, room for {notes / 8}, {stamps} places");

				Assert.True(noted * 8 <= notes, $"{carrier}, n {n}: {noted} notes taken in room for {notes / 8}");
				Assert.True(notes <= bound, $"{carrier}, n {n}: the notes hold {notes} integers, past the bound of {bound}");

				// Without the bound a parse of this many levels took more records than the bound holds.
				Assert.True(n < 12 || (2L << n) - 2 > bound / 8, $"{carrier}, n {n}: the text no longer reads past the bound, so it proves nothing");
			}
		}

		Assert.True(stamped > 0, "no carrier stamps the list");
	}

	/// <summary>
	/// With room for no more than eight notes, replays of a recursion as deep as twenty lists, every one of
	/// them at one place on the tape and being written down at once, find the notes full: they are handed
	/// the notes nobody finds, read every turn again and answer as the reader that keeps none.
	/// </summary>
	[Fact]
	public void A_replay_that_finds_the_notes_full_reads_every_turn_again_and_answers_alike()
	{
		var inputs = new List<string>();

		for (var depth = 1; depth <= 20; depth++)
		{
			foreach (var end in new[] { "", " k", " k)", ")", "?", " k=", " k=v" })
			{
				inputs.Add(string.Concat(Enumerable.Repeat("( k=", depth)) + "v" + new string(')', depth) + end);
				inputs.Add(string.Concat(Enumerable.Repeat("( k =v k=", depth)) + "v" + new string(')', depth - 1) + end);
			}
		}

		var shapes = new (string Grammar, List<string> Inputs)[] { (Recursive, inputs), (Exponential, [.. new[] { 2, 4, 6, 8 }.Select(Nested)]) };

		foreach (var (grammar, given) in shapes)
		{
			var text = grammar + "\nparse Start\n";

			foreach (var carrier in Carriers)
			{
				var source = OpeningTurnStepTests.Source(text, carrier, counts: true, stepped: true);

				if (!source.Contains("ways.Stamped(", StringComparison.Ordinal))
					continue;

				var parser = EmittedCode.Compile(source, "Grammar", symbols: ["DOTGRAM_COUNTS"]);
				var plain  = EmittedCode.Compile(OpeningTurnStepTests.Source(text, carrier, counts: false, stepped: false));
				var ways   = WaysType(parser);

				ways.GetField("NotesMost", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, 8);

				var differ = given.Where(input => Answer(plain, input) != Answer(parser, input)).Take(10).ToList();
				var notes  = Notes(parser).Notes;

				Assert.True(differ.Count == 0, $"{carrier}: " + string.Join("\n", differ.Select(input => $"\"{input}\": {Answer(plain, input)} | {Answer(parser, input)}")));
				Assert.True(notes <= 64, $"{carrier}: the notes grew to {notes} integers past the room for eight");

				if (grammar == Recursive)
				{
					var unfound   = (long)ways.GetField("CountUnfound", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
					var reclaimed = (long)ways.GetField("CountReclaimed", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

					TestContext.Current.SendDiagnosticMessage($"{carrier}: {unfound} replays found the notes full, {reclaimed} reclaims");

					Assert.True(unfound > 0, $"{carrier}: no replay found the notes full, so this proves nothing");
					Assert.True(reclaimed > 0, $"{carrier}: the notes were never reclaimed");
				}
			}
		}
	}

	/// <summary>
	/// Another parse on the same thread leaves its stamps and notes where they were, kept with the tape for
	/// the next: every input is read right after a long text that wrote notes at many places, and answers
	/// as the reader that keeps none.
	/// </summary>
	[Fact]
	public void Notes_another_parse_left_are_never_found()
	{
		var text   = Recursive + "\nparse Start\n";
		var inputs = Inputs();
		var wide   = new[]
		{
			string.Concat(Enumerable.Repeat("( k =v k=", 12)) + "v" + new string(')', 11) + " k",
			"(" + string.Concat(Enumerable.Repeat(" k =v k=( k =v)", 40)) + " k=",
			string.Concat(Enumerable.Repeat("( k=", 30)) + "v",
		};

		foreach (var carrier in Carriers)
		{
			var parser = EmittedCode.Compile(OpeningTurnStepTests.Source(text, carrier, counts: false, stepped: true));
			var plain  = EmittedCode.Compile(OpeningTurnStepTests.Source(text, carrier, counts: false, stepped: false));
			var differ = new List<string>();

			for (var i = 0; i < inputs.Count; i++)
			{
				var before = wide[i % wide.Length];

				Assert.Equal(Answer(plain, before), Answer(parser, before));

				var got      = Answer(parser, inputs[i]);
				var expected = Answer(plain, inputs[i]);

				if (got != expected && differ.Count < 10)
					differ.Add($"{carrier}, \"{inputs[i]}\" after \"{before}\": without the step {expected} | with it {got}");
			}

			Assert.True(differ.Count == 0, string.Join("\n", differ));
		}
	}

	/// <summary>
	/// Sixteen threads at once, each reading the inputs in an order of its own, answer each as one thread
	/// reading them one after another does: the stamps and notes are each thread's own.
	/// </summary>
	[Fact]
	public void Threads_reading_at_once_answer_as_one_does()
	{
		var text   = Recursive + "\nparse Start\n";
		var inputs = Inputs();

		foreach (var carrier in Carriers)
		{
			var parser = EmittedCode.Compile(OpeningTurnStepTests.Source(text, carrier, counts: false, stepped: true));
			var serial = inputs.Select(input => Answer(parser, input)).ToArray();
			var plain  = EmittedCode.Compile(OpeningTurnStepTests.Source(text, carrier, counts: false, stepped: false));
			var wrong  = 0;

			Assert.Equal(inputs.Select(input => Answer(plain, input)), serial);

			Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 8 }, worker =>
			{
				var random = new Random(worker);

				for (var i = 0; i < inputs.Count; i++)
				{
					var at = random.Next(inputs.Count);

					if (Answer(parser, inputs[at]) != serial[at])
						Interlocked.Increment(ref wrong);
				}
			});

			Assert.Equal(0, wrong);
		}
	}

	/// <summary>
	/// A parse given up in the middle of a turn — the host throws from a guard — leaves the notes of the
	/// repetitions it was writing down unfinished. Given up at every guard a refused text asks, in turn, and
	/// then made to read every input: each answers as the reader that keeps no notes.
	/// </summary>
	[Fact]
	public void A_parse_given_up_in_the_middle_of_a_turn_leaves_nothing_the_next_one_reads()
	{
		var text    = Guarded + "\nparse Start\n";
		var inputs  = new List<string>();
		var refused = "(" + string.Concat(Enumerable.Repeat(" k =v k", 8)) + " =";

		foreach (var end in new[] { "", ")", " )", " =)", " k )", "=)", " k=)", " k =v)", " k ", " k = v" })
		{
			for (var turns = 0; turns <= 6; turns++)
			{
				inputs.Add("(" + string.Concat(Enumerable.Repeat(" k =v", turns)) + end);
				inputs.Add("(" + string.Concat(Enumerable.Repeat(" k k=v", turns)) + end);
			}
		}

		var stamped = 0;

		foreach (var carrier in Carriers)
		{
			var source = OpeningTurnStepTests.Source(text, carrier, counts: false, stepped: true);

			if (!source.Contains("ways.Stamped(", StringComparison.Ordinal))
				continue;

			stamped++;

			var parser = EmittedCode.Compile(source, declarationMembers: GuardMembers);
			var plain  = EmittedCode.Compile(OpeningTurnStepTests.Source(text, carrier, counts: false, stepped: false), declarationMembers: GuardMembers);
			var left   = parser.GetType("Grammar")!.GetField("Left", BindingFlags.NonPublic | BindingFlags.Static)!;
			var asked  = Asked(parser, left, refused);
			var differ = new List<string>();

			Assert.True(asked > 20, $"{carrier}: the refused text asks the guard only {asked} times");

			for (var at = 1; at <= asked; at++)
			{
				left.SetValue(null, at);

				var given = Assert.Throws<TargetInvocationException>(() => EmittedCode.Match(parser, "Grammar", "TryParseStart", refused));

				Assert.IsType<InvalidOperationException>(given.InnerException);
				left.SetValue(null, -1);

				foreach (var input in inputs.Where((_, index) => index % 7 == at % 7))
				{
					var got      = Answer(parser, input);
					var expected = Answer(plain, input);

					if (got != expected && differ.Count < 10)
						differ.Add($"{carrier}, \"{input}\" after giving up at guard {at}: without the step {expected} | with it {got}");
				}
			}

			Assert.True(differ.Count == 0, string.Join("\n", differ));
		}

		Assert.True(stamped > 0, "no carrier stamps the list");
	}

	/// <summary>How many times reading <paramref name="input"/> asks the guard.</summary>
	static int Asked(Assembly parser, FieldInfo left, string input)
	{
		left.SetValue(null, int.MaxValue);
		EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

		var asked = int.MaxValue - (int)left.GetValue(null)!;

		left.SetValue(null, -1);

		return asked;
	}

	/// <summary>n levels of the exponential grammar's lists, and a text after them that refuses them all.</summary>
	static string Nested(int n)
	{
		return string.Concat(Enumerable.Repeat("[ k =v k", n)) + "." + new string(']', n) + "?";
	}

	/// <summary>Values nested and side by side under every ending, and random runs of the pieces.</summary>
	static List<string> Inputs()
	{
		var pieces = new[] { " ", "k", "=", "v", " k", " k=v", " k =v", " k = v", "(", ")", " k=(", " k=( k)", " k =( k =v)", ")) k)" };
		var ends   = new[] { "", ")", " )", "))", " =)", " k ))", " k =v)", ")) k)" };
		var random = new Random(20261225);
		var made   = new HashSet<string>(StringComparer.Ordinal) { "", "(" };

		foreach (var end in ends)
		{
			foreach (var a in pieces)
			{
				made.Add("(" + a + end);

				foreach (var b in pieces)
					made.Add("(" + a + b + end);
			}
		}

		for (var i = 0; i < 1000; i++)
		{
			var built = new StringBuilder(random.Next(10) == 0 ? "" : "(");

			for (var length = random.Next(1, 12); length > 0; length--)
				built.Append(pieces[random.Next(pieces.Length)]);

			built.Append(ends[random.Next(ends.Length)]);
			made.Add(built.ToString());
		}

		return [.. made];
	}

	/// <summary>Everything a publication answers, as one line: whether, how far, the value and the message.</summary>
	static string Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return $"{match.IsSuccess} {match.Position} {match.Value} {match.Error}";
	}

	static Type WaysType(Assembly assembly)
	{
		return assembly.GetTypes().Single(static type => type.Name == "Ways_DotGram");
	}

	/// <summary>
	/// The notes this thread's last parse kept with its tape: how many it took, the integers they have
	/// room for, and the places the stamps have room for. The tape a parse gives back is kept for the next
	/// in one of two slots, by its size.
	/// </summary>
	static (int Noted, int Notes, int Stamps) Notes(Assembly assembly)
	{
		var type  = WaysType(assembly);
		var all   = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
		var found = (Noted: 0, Notes: 0, Stamps: 0);

		foreach (var slot in new[] { "_spare", "_large" })
		{
			var ways = type.GetField(slot, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);

			if (ways is null)
				continue;

			var notes = ((int[])type.GetField("Notes", all)!.GetValue(ways)!).Length;

			if (notes > found.Notes)
				found = ((int)type.GetField("Noted", all)!.GetValue(ways)!, notes, ((int[])type.GetField("Stamps", all)!.GetValue(ways)!).Length);
		}

		Assert.True(found.Notes > 0, "no tape was kept with notes");

		return found;
	}
}
