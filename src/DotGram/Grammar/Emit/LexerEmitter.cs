using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The lexical machine, written out: characters in, a token kind and its extent out.
/// </summary>
/// <remarks>
/// <para>
/// One method and one small array. The method is the deterministic machine
/// <see cref="LexicalAutomaton"/> built — a state per case, and per state one test for each
/// way on — and the array says which kind each state accepts. Longest match falls out of
/// running to a stop and remembering the last state that accepted, which is the rule a lexer
/// needs and the only one it needs.
/// </para>
/// <para>
/// <b>Not a dense table, which was measured.</b> <c>SqlStandard92</c> comes to 528 states
/// over an alphabet of 897 atoms: state by atom is 473,616 cells, and merging atoms that
/// neighbour each other leaves 186,342 tests because the atoms alternate — a keyword's
/// letters cut the alphabet everywhere a category is dense. Grouped by target it is 1,034
/// tests, forty-three at the widest state, which is smaller than the syntactic machine it
/// feeds.
/// </para>
/// <para>
/// <b>But a table in front of it, which was measured too.</b> Grouping by target says what a
/// state's ways out <em>are</em>; it does not say they have to be asked one at a time. So
/// each state gets a row of 128 characters — <see cref="Table"/> — and reading a transition
/// is one load of where the row starts, one compare against a constant, and one load of the
/// cell. No call, no switch, no chain, and nothing that depends on which state it is except
/// that first load.
/// </para>
/// <para>
/// <b>The row sits where the state's own alphabet is</b>, not at zero, which is what lets a
/// machine over Cyrillic or Greek have the table a machine over ASCII has. Which window it
/// is, is <see cref="Weigh"/>, and getting that wrong is quiet: a row placed where no input
/// falls is a row that answers nothing and costs its cells anyway.
/// </para>
/// <para>
/// What no window can hold keeps the chain — a category is most of a plane, and no row is
/// most of a plane. But <b>only what the row did not answer is asked</b>: a state's tests
/// are clipped to the outside of its own window before they are written, and what clips to
/// nothing is not written at all. The first state of <c>SqlStandard92</c> wrote forty-four
/// tests and needs one, because the other forty-three are inside its row. What is left is
/// then shared — hundreds of trie states have the same one question left, "is this more of
/// the identifier I am reading", and the same answer to it.
/// </para>
/// <para>
/// <b>No arena.</b> Not as an optimization but as the correctness signal the design asked
/// for: a lexer that wrote one would mean the boundary had been drawn in the wrong place.
/// There is no way back here, nothing is written down, and the whole of the state is three
/// locals.
/// </para>
/// </remarks>
static class LexerEmitter
{
	/// <summary>Writes the scanner for a machine.</summary>
	/// <param name="machine">What to write.</param>
	/// <param name="tag">What to hang on the emitted names, so two may live together.</param>
	/// <param name="utf8">Whether the consumer's C# is 11 or later, so that the cells may be a UTF-8 literal.</param>
	/// <param name="kinds">
	/// By accepting set, the kind the scanner answers with; null where a set's kind is its number
	/// plus one, as the first machine's are. A second machine over fewer patterns answers in the
	/// first one's kinds.
	/// </param>
	/// <param name="runsOut">
	/// Whether to write <c>RunsOut</c> as well, for the machine the tokenizer asks whether the text ends inside a token;
	/// a second machine is never asked, and would carry a method nothing calls.
	/// </param>
	public static string Emit(LexicalAutomaton machine, string tag = "", bool utf8 = false, IReadOnlyList<int>? kinds = null, bool runsOut = true)
	{
		if (machine is null)
			throw new ArgumentNullException(nameof(machine));

		Kinds = kinds;

		Tag  = tag;
		Utf8 = utf8;
		Bounds.Clear();
		Named.Clear();
		Fields.Clear();
		Low.Clear();
		Lows.Clear();
		Edges.Clear();
		Edged.Clear();
		Tests.Clear();
		Placements.Clear();
		Reached = true;
		Wide = false;
		Class = null;

		// The scanner is written first and the sets it asked for after it, because which sets
		// there are is only known once every state has been written.
		var lows         = new int[machine.Next.Count];
		var cancellation = Ambient.Current.Cancellation;

		for (var state = 0; state < lows.Length; state++)
		{
			cancellation.ThrowIfCancellationRequested();

			lows[state] = Placed(machine.From(state));
		}

		Plan(machine, lows);

		var body = new Writer();

		Scanner(body, machine, tag, lows, runsOut);

		// Known only now: which sets past ASCII the scanner asked for, each eight kilobytes of bits.
		Spelt = utf8 && (machine.Next.Count >= SpeltStates || Bounds.Count > 0);

		var text = new Writer();

		Runs(text, machine, tag);
		Accepting(text, machine, tag);
		text.Line();
		Table(text, tag);
		Sets(text, tag);

		if (Spelt)
			Decoders(text, tag);

		text.Line();
		text.Add(body);

		return text.ToString();
	}

	/// <summary>
	/// Whether the tables beside the cells — each state's row, what it accepts, what it runs over,
	/// the bits of the sets past ASCII — are written as the cells are, in letters, and decoded when
	/// the class is first used (<see cref="SpelledNumbers"/>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Written as numbers they were a tenth of what SQL-92's parser is written in, and nearly half
	/// of a small tokenized grammar's: a set past ASCII is 8,192 bytes, nearly all of them 0 or
	/// 255, at three or four characters each. In letters a run of one number is written once, and
	/// a state's row is said by its number among the rows, which are all one width, and not by
	/// where its cells begin.
	/// </para>
	/// <para>
	/// Where the cells are a UTF-8 literal (<see cref="Utf8"/>), and the machine is large enough
	/// that the three methods that read the letters cost less than the letters save: one with a
	/// set past ASCII, or of <see cref="SpeltStates"/> states.
	/// </para>
	/// </remarks>
	[ThreadStatic] static bool Spelt;

	/// <summary>The states from which a machine's tables are written in letters whatever else it has (<see cref="Spelt"/>).</summary>
	const int SpeltStates = 64;

	/// <summary>What reads the tables written in letters: numbers, the same as bytes, and the rows of the states.</summary>
	static void Decoders(Writer text, string tag)
	{
		text.Line();
		text.Line("/// <summary>The numbers a table is written as, out of the letters, once, when the class is first used.</summary>");

		using (text.Braces($"static int[] Lex_DotGram{tag}_Numbers(global::System.ReadOnlySpan<byte> spelled, int count)"))
		{
			text.Line("var decoded = new int[count];");
			text.Line("var at      = 0;");
			text.Line("var value   = 0;");
			text.Line("var times   = 0;");
			text.Line();

			using (text.Braces("for (var i = 0; i < spelled.Length; i++)"))
			{
				text.Line("var one = spelled[i];");
				text.Line();
				text.Line("// A digit: how many times the number written after it stands.");

				using (text.Braces($"if (one < 0x{SpelledNumbers.Letter:X2})"))
				{
					text.Line("times = times * 10 + one - '0';");
					text.Line();
					text.Line("continue;");
				}

				text.Line();
				text.Line($"// A letter: a digit of the number plus one, in base {SpelledNumbers.Radix}; an upper-case one is its last.");
				text.Line($"value = value * {SpelledNumbers.Radix} + (one & 31) - 1;");
				text.Line();

				using (text.Braces($"if (one < 0x{SpelledNumbers.More:X2})"))
				{
					text.Line("decoded[at++] = value - 1;");
					text.Line();
					text.Line("for (; times > 1; times--)");

					using (text.Indent())
						text.Line("decoded[at++] = value - 1;");

					text.Line();
					text.Line("value = 0;");
					text.Line("times = 0;");
				}
			}

			text.Line();
			text.Line("return decoded;");
		}

		text.Line();
		text.Line("/// <summary>The same for a table of bytes.</summary>");

		using (text.Braces($"static byte[] Lex_DotGram{tag}_Bytes(global::System.ReadOnlySpan<byte> spelled, int count)"))
		{
			text.Line($"var numbers = Lex_DotGram{tag}_Numbers(spelled, count);");
			text.Line("var decoded = new byte[count];");
			text.Line();
			text.Line("for (var i = 0; i < count; i++)");

			using (text.Indent())
				text.Line("decoded[i] = (byte)numbers[i];");

			text.Line();
			text.Line("return decoded;");
		}

		text.Line();
		text.Line("/// <summary>Each state's row: where its cells begin, from its number among the rows, and the character it begins from.</summary>");

		using (text.Braces($"static long[] Lex_DotGram{tag}_Rows(global::System.ReadOnlySpan<byte> rows, global::System.ReadOnlySpan<byte> lows, int count, int width)"))
		{
			text.Line($"var row     = Lex_DotGram{tag}_Numbers(rows, count);");
			text.Line($"var low     = Lex_DotGram{tag}_Numbers(lows, count);");
			text.Line("var decoded = new long[count];");
			text.Line();
			text.Line("for (var i = 0; i < count; i++)");

			using (text.Indent())
				text.Line("decoded[i] = (uint)(row[i] * width) | ((long)low[i] << 32);");

			text.Line();
			text.Line("return decoded;");
		}
	}

	/// <summary>One table as letters behind the method that reads them: <c>= Lex_DotGram_Bytes("…"u8, 8192);</c>.</summary>
	static void Spelled(Writer text, string declared, string reader, IReadOnlyList<int> numbers)
	{
		var line = text.OpenLine();

		line.Append(declared).Append(" = ").Append(reader).Append('(');
		SpelledNumbers.AppendRuns(line, numbers, utf8: true);
		line.Append(", ").Append(numbers.Count.ToString(CultureInfo.InvariantCulture)).Append(");");
		text.CloseLine();
	}

	/// <summary>
	/// The bound arrays the wide tests search, one static field each.
	/// </summary>
	/// <remarks>
	/// Written as fields and not inline, which is not a matter of taste. Inline they were
	/// <c>new char[] { … }</c> inside the scanning loop — an allocation per character per
	/// test — and the generated lexer came out seventeen times slower than the hand-written
	/// one it replaced, slow enough to make the whole split a loss. The first run of it said
	/// 8,997 nanoseconds where the hand tokenizer said 510.
	/// </remarks>
	static void Sets(Writer text, string tag)
	{
		if (Bounds.Count == 0)
			return;

		foreach (var (bits, at) in Low.Select((one, at) => (one, at)))
			text.Line($"static readonly ulong[] Lex_DotGram{tag}_Low{at} = {{ {bits} }};");

		foreach (var (bounds, at) in Edges.Select((one, at) => (one, at)))
			text.Line(
				bounds.Length == 0
					? $"static readonly char[] Lex_DotGram{tag}_Bounds{at} = new char[0];"
					: $"static readonly char[] Lex_DotGram{tag}_Bounds{at} = {{ {bounds} }};");

		text.Line();

		if (Edges.Count > 0)
		{
			text.Line("/// <summary>Whether a character is inside a set given as alternating bounds.</summary>");
			text.Line("/// <remarks>");
			text.Line("/// The bounds alternate: a range's first character and one past its last. So a");
			text.Line("/// character is inside exactly where the number of bounds at or below it is odd,");
			text.Line("/// which a search answers in a handful of steps. This is what a set too small to");
			text.Line("/// be worth eight kilobytes of bitmap costs instead.");
			text.Line("/// </remarks>");
			text.Line($"static bool Lex_DotGram{tag}_Between(char c, char[] bounds)");

			using (text.Braces())
			{
				text.Line("var low  = 0;");
				text.Line("var high = bounds.Length;");
				text.Line();

				using (text.Braces("while (low < high)", ""))
				{
					text.Line("var middle = (low + high) / 2;");
					text.Line();
					text.Line("if (bounds[middle] <= c)");

					using (text.Indent())
						text.Line("low = middle + 1;");

					text.Line("else");

					using (text.Indent())
						text.Line("high = middle;");
				}

				text.Line();
				text.Line("return (low & 1) != 0;");
			}

			text.Line();
		}

		foreach (var (bits, at) in Bounds.Select((one, at) => (one, at)))
		{
			if (Spelt)
			{
				Spelled(
					text, $"static readonly byte[] Lex_DotGram{tag}_High{at}", $"Lex_DotGram{tag}_Bytes",
					[.. bits.Split(',').Select(static cell => int.Parse(cell, CultureInfo.InvariantCulture))]);

				continue;
			}

			text.Line($"static readonly byte[] Lex_DotGram{tag}_High{at} =");

			using (text.Braces("", ";"))
			{
				var line = new StringBuilder("	");

				foreach (var cell in bits.Split(','))
				{
					line.Append(cell).Append(',');

					if (line.Length < 96)
						continue;

					text.Line(line.ToString());
					line.Clear().Append('	');
				}

				if (line.Length > 1)
					text.Line(line.ToString());
			}
		}

		text.Line();
	}

	// One scanner is written at a time and these are its scratch, held apart from the
	// signatures of the two dozen methods that reach for them. They are per-thread and not
	// per-process because a compiler runs generators over several compilations at once, and
	// two scanners sharing one of these lists write each other's tables.
	[ThreadStatic] static List<string>?            _bounds;
	[ThreadStatic] static Dictionary<string, int>? _named;
	[ThreadStatic] static List<string>?            _low;
	[ThreadStatic] static Dictionary<string, int>? _lows;
	[ThreadStatic] static List<string>?            _edges;
	[ThreadStatic] static Dictionary<string, int>? _edged;

	static List<string>            Bounds => _bounds ??= [];
	static Dictionary<string, int> Named  => _named  ??= [];

	// What `Field` has already declared, by the bits themselves, and the bits it is filling
	// in now — so that a field already there is found without being printed first.
	[ThreadStatic] static Dictionary<byte[], int>? _fields;
	[ThreadStatic] static byte[]?                  _filling;

	static Dictionary<byte[], int> Fields  => _fields  ??= new(SameBytes.Instance);
	static byte[]                  Filling => _filling ??= new byte[8192];
	static List<string>            Low     => _low    ??= [];
	static Dictionary<string, int> Lows    => _lows   ??= [];
	static List<string>            Edges   => _edges  ??= [];
	static Dictionary<string, int> Edged   => _edged  ??= [];

	/// <summary>Whether any state is numbered past what a <c>short</c> holds.</summary>
	[ThreadStatic] static bool Wide;

	/// <summary>Whether a character below ASCII can reach the case being written.</summary>
	/// <remarks><see cref="Emit"/> sets it, so the thread it is new on does not have to.</remarks>
	[ThreadStatic] static bool Reached;

	/// <summary>
	/// How wide one state's row may be.
	/// </summary>
	/// <remarks>
	/// A budget and not a place. The row begins at the state's own first character, so what
	/// this bounds is how far apart the characters a state admits may be before it stops
	/// being worth a table — a machine over Greek or Cyrillic gets one exactly as a machine
	/// over ASCII does, shifted to where its alphabet actually is. What no budget can hold is
	/// a Unicode category, which is most of a plane; that keeps the chain, and a character
	/// reaching it was never going to be answered by a row.
	/// </remarks>
	const int Reach = 128;

	/// <summary>
	/// Where every state goes for every character below <see cref="Reach"/>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// One array for the whole machine and one descriptor per state, packed into an
	/// <c>int</c>: the low byte is how far the state's row reaches and the rest is where it
	/// begins. So reading a transition is a load, a mask, a compare and a load — against a
	/// chain of range tests behind a call behind a switch, which is what a state used to be.
	/// </para>
	/// <para>
	/// A row stops at the state's own last character rather than at 128 where that is
	/// shorter, which costs nothing: a character past it is one the state refuses, and the
	/// chain it falls to says so. And two states that go to the same places share one row —
	/// a keyword trie has a great many states that admit exactly the letters continuing a
	/// word.
	/// </para>
	/// </remarks>
	/// <summary>
	/// Every state's row, and which column of one each character reads.
	/// </summary>
	/// <remarks>
	/// Worked out before anything is written, because the scanning loop is written first and
	/// has to know whether it indexes a row by character or by class.
	/// </remarks>
	static void Plan(LexicalAutomaton machine, IReadOnlyList<int> lows)
	{
		Wide = machine.Next.Count > short.MaxValue;
		Rows.Clear();

		var cancellation = Ambient.Current.Cancellation;

		for (var state = 0; state < machine.Next.Count; state++)
		{
			cancellation.ThrowIfCancellationRequested();

			var found = lows[state];

			// A state with no way out has nowhere to put a row, and is given one at zero that
			// refuses everything — which is what it does. Anywhere else would be as true and
			// would leave a state's descriptor holding a negative character, which the shift
			// that packs it would smear into the rest of it.
			var low = Math.Max(found, 0);
			var row = new int[Reach];

			for (var at = 0; at < Reach; at++)
				row[at] = -1;

			// Every way out leads somewhere different and no character takes two of them, so
			// a cell is written once however the ranges are ordered.
			if (found >= 0)
				foreach (var (on, to) in machine.From(state))
					foreach (var range in on)
						for (var c = Math.Max(range.From, low); c <= range.To && c - low < Reach; c++)
							row[c - low] = to;

			Rows.Add((low, row));
		}

		// Characters that lead to the same place from every state are one character as far as
		// the machine is concerned, and a row need hold a cell for each *class* rather than
		// for each of the 128. `SqlStandard92` has 47: every letter is its own, both cases
		// together, and everything that begins nothing at all is one.
		//
		// It is not free — the class is a third load on a chain that is already two, and the
		// chain is what the loop waits on, so it measured five percent. So it is spent where
		// it is needed and not where it merely helps: a table under `Roomy` stays direct and
		// fast, and one above it would rather be a quarter the size.
		//
		// And only where every row sits at the same place, since a class is a column of the
		// table and two differently placed rows have no column in common.
		var distinct = new HashSet<int[]>(Rows.Select(static one => one.Row), SameInts.Instance)
			.Count;

		Class = distinct * Reach > Roomy && Rows.All(one => one.Low == Rows[0].Low)
			? Classes(Rows.Select(one => one.Row))
			: null;
	}

	/// <summary>
	/// How many cells a table may hold before it is worth compacting.
	/// </summary>
	/// <remarks>
	/// <para>
	/// 131,072 cells is 256 kilobytes of <c>short</c>. Under it the direct table is kept,
	/// because reading it is two loads where a compacted one is three and the loop waits on
	/// exactly that chain — the state's row, then the cell, then the next state's row, each
	/// address known only once the last has arrived. No prefetcher helps with that, and the
	/// measured difference is five percent.
	/// </para>
	/// <para>
	/// Over it, compacting wins by more than five percent is worth. A lexical machine has
	/// about five and a half states per keyword, so this is a grammar of some six hundred
	/// words; the classes do not grow with it — they are bounded by what the machine can tell
	/// apart, which is thirty-odd for anything written in Latin letters — so the compacted
	/// table stays about a quarter of the direct one however large the grammar gets.
	/// </para>
	/// </remarks>
	const int Roomy = 131072;

	[ThreadStatic] static List<(int Low, int[] Row)>? _rows;

	static List<(int Low, int[] Row)> Rows => _rows ??= [];

	[ThreadStatic] static byte[]? Class;

	static void Table(Writer text, string tag)
	{
		var cells  = new List<int>();
		var shared = new Dictionary<int[], int>(SameInts.Instance);
		var states = new List<long>();
		var order  = Class?.Distinct().OrderBy(one => one).ToList();

		foreach (var (low, row) in Rows)
		{
			int[] kept = order is null
				? row
				: [.. order.Select(one => row[Array.IndexOf(Class!, one)])];

			if (!shared.TryGetValue(kept, out var at))
			{
				shared[kept] = at = cells.Count;
				cells.AddRange(kept);
			}

			// Unsigned, because a row index is a place in an array and not a number that could
			// be negative — signed, the shift below it would smear its top bit across the low.
			states.Add((uint)at | ((long)low << 32));
		}

		if (Class is { } classes)
		{
			text.Line("/// <summary>Which column of a row each character reads.</summary>");
			text.Line("/// <remarks>");
			text.Line("/// Characters leading to the same state from every state of the machine are one");
			text.Line("/// character as far as it is concerned. Naming them once is what turns a row of");
			text.Line("/// 128 cells into a row of as many as the machine can tell apart.");
			text.Line("/// </remarks>");
			text.Line($"static readonly byte[] Lex_DotGram{tag}_Class =");

			using (text.Braces("", ";"))
				Numbers(text, classes);

			text.Line();
		}

		text.Line("/// <summary>Where each state goes, for the characters its row holds.</summary>");

		var type = Wide ? "int" : "short";

		if (!Utf8)
		{
			text.Line($"static readonly {type}[] Lex_DotGram{tag}_Cells =");

			using (text.Braces("", ";"))
				Numbers(text, cells);
		}
		else
		{
			text.Line($"static readonly {type}[] Lex_DotGram{tag}_Cells = Lex_DotGram{tag}_Decode(");

			using (text.Indent())
				Spell(text, cells);

			text.Line();
			text.Line("/// <summary>The cells out of the bytes they are written in, once, when the class is first used.</summary>");

			using (text.Braces($"static {type}[] Lex_DotGram{tag}_Decode(global::System.ReadOnlySpan<byte> cells, int count)"))
			{
				text.Line($"var decoded = new {type}[count];");
				text.Line("var at      = 0;");
				text.Line("var value   = 0;");
				text.Line("var times   = 0;");
				text.Line();

				using (text.Braces("for (var i = 0; i < cells.Length; i++)"))
				{
					text.Line("var one = cells[i];");
					text.Line();
					text.Line("// A digit: how many times the cell written after it stands.");

					using (text.Braces($"if (one < 0x{SpelledNumbers.Letter:X2})"))
					{
						text.Line("times = times * 10 + one - '0';");
						text.Line();
						text.Line("continue;");
					}

					text.Line();
					text.Line($"// A letter: a digit of the cell plus one, in base {SpelledNumbers.Radix}; an upper-case one is its last.");
					text.Line($"value = value * {SpelledNumbers.Radix} + (one & 31) - 1;");
					text.Line();

					using (text.Braces($"if (one < 0x{SpelledNumbers.More:X2})"))
					{
						text.Line(Wide ? "var cell = value - 1;" : "var cell = (short)(value - 1);");
						text.Line();
						text.Line("decoded[at++] = cell;");
						text.Line();
						text.Line("for (; times > 1; times--)");

						using (text.Indent())
							text.Line("decoded[at++] = cell;");

						text.Line();
						text.Line("value = 0;");
						text.Line("times = 0;");
					}
				}

				text.Line();
				text.Line("return decoded;");
			}
		}

		text.Line();
		text.Line("/// <summary>Each state's row: where it begins in the cells, how wide, and from");
		text.Line("/// which character.</summary>");

		if (Spelt)
		{
			// Every row is as wide as every other, so where one begins is its number among them times
			// that width: the number is what is written, a letter or two shorter for every state.
			var width = Rows.Count == 0 ? 1 : order?.Count ?? Rows[0].Row.Length;

			if (width == 0 || states.Exists(state => (state & uint.MaxValue) % width != 0))
				width = 1;

			var line = text.OpenLine();

			line.Append("static readonly long[] Lex_DotGram").Append(tag).Append("_States = Lex_DotGram").Append(tag).Append("_Rows(");
			SpelledNumbers.AppendRuns(line, [.. states.Select(state => (int)((state & uint.MaxValue) / width))], utf8: true);
			line.Append(", ");
			SpelledNumbers.AppendRuns(line, [.. states.Select(static state => (int)(state >> 32))], utf8: true);
			line.Append(", ").Append(states.Count.ToString(CultureInfo.InvariantCulture))
				.Append(", ").Append(width.ToString(CultureInfo.InvariantCulture)).Append(");");
			text.CloseLine();
			text.Line();

			return;
		}

		text.Line($"static readonly long[] Lex_DotGram{tag}_States =");

		using (text.Braces("", ";"))
			Numbers(text, states);

		text.Line();
	}

	/// <summary>
	/// Whether the cells may be written as a UTF-8 string literal: the consumer's C# is 11 or
	/// later (<see cref="Emit"/>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// An array of numbers is what the cells cost the C# compiler most as: an initializer of
	/// half a million constants, which T-SQL's is, is bound and lowered as one expression of
	/// the class's static constructor, on one thread, and it was a tenth of the time it took to
	/// build the SQL parsers. A string literal is one token.
	/// </para>
	/// <para>
	/// UTF-8 and not UTF-16: an ordinary string literal goes into the assembly's heap of user
	/// strings, which is sixteen megabytes for the whole assembly and every literal of the
	/// consumer's beside ours, and an assembly past it does not compile. A UTF-8 literal is
	/// data in the image, as an array initializer's is, and has no such bound. Below C# 11 the
	/// cells are written as numbers, as they always were; both are decoded into the same array.
	/// </para>
	/// </remarks>
	[ThreadStatic] static bool Utf8;

	/// <summary>By accepting set, the kind written for it; null where it is the set's number plus one.</summary>
	[ThreadStatic] static IReadOnlyList<int>? Kinds;

	/// <summary>
	/// The cells as one UTF-8 string literal, each the cell plus one in letters, a run of one cell
	/// written once behind its length, and then how many cells there are.
	/// </summary>
	/// <remarks>
	/// The spelling is <see cref="SpelledNumbers"/>'s: exact for every cell, narrow or wide.
	/// </remarks>
	static void Spell(Writer text, List<int> cells)
	{
		var line = text.OpenLine();

		SpelledNumbers.AppendRuns(line, cells, utf8: true);

		line.Append(", ").Append(cells.Count.ToString(CultureInfo.InvariantCulture)).Append(");");
		text.CloseLine();
	}

	/// <summary>
	/// Which column of a row each of the 128 characters reads, or null where there is
	/// nothing to gain.
	/// </summary>
	/// <remarks>
	/// Two characters that lead to the same state from <em>every</em> state are one character
	/// to the machine, and one column of the table. Numbered in the order they first appear,
	/// so the commonest — everything that begins nothing — comes out as class zero.
	/// </remarks>
	static byte[]? Classes(IEnumerable<int[]> rows)
	{
		var all   = rows.ToList();
		var named = new Dictionary<int[], byte>(SameInts.Instance);
		var map   = new byte[Reach];

		for (var at = 0; at < Reach; at++)
		{
			var column = new int[all.Count];

			for (var row = 0; row < all.Count; row++)
				column[row] = all[row][at];

			if (!named.TryGetValue(column, out var which))
			{
				if (named.Count == byte.MaxValue)
					return null;

				named[column] = which = (byte)named.Count;
			}

			map[at] = which;
		}

		return named.Count < Reach ? map : null;
	}

	/// <summary>
	/// <see cref="Window"/>, worked out once for each shape of ways out in the machine being
	/// written.
	/// </summary>
	/// <remarks>
	/// Where a row goes depends on the characters of each way out and on which way holds them, and
	/// not on where the ways lead. A keyword trie's states are thousands that differ in where they
	/// go and hardly ever in that: each is the letters its words continue with and every other
	/// letter of an identifier — hundreds of ranges, which every one of them weighed again.
	/// </remarks>
	static int Placed(IReadOnlyList<(IReadOnlyList<CharRange> On, int To)> ways)
	{
		var length = ways.Count;

		foreach (var way in ways)
			length += way.On.Count * 2;

		var shape = new int[length];
		var at    = 0;

		foreach (var way in ways)
		{
			shape[at++] = way.On.Count;

			foreach (var range in way.On)
			{
				shape[at++] = range.From;
				shape[at++] = range.To;
			}
		}

		if (!Placements.TryGetValue(shape, out var low))
			Placements[shape] = low = Window(ways);

		return low;
	}

	/// <summary>Where each shape of ways out put its row (<see cref="Placed"/>).</summary>
	[ThreadStatic] static Dictionary<int[], int>? _placements;

	static Dictionary<int[], int> Placements => _placements ??= new(SameInts.Instance);

	/// <summary>
	/// Where to put one state's row.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Anywhere, not at the state's first character. A state that admits <c>'='</c> and a
	/// Cyrillic letter has an alphabet a thousand apart, and a row anchored at the <c>'='</c>
	/// answers for one character and sends every letter to the chain.
	/// </para>
	/// <para>
	/// <b>Counted in ways out and not in ranges, which took a second look.</b> A range is an
	/// artefact of how a set is written; a way out is a decision the machine makes. Counting
	/// ranges put 440 of <c>SqlStandard92</c>'s 528 rows at <c>U+0B25</c> — a window that
	/// holds more <em>pieces</em> of <c>\p{L}</c> than the whole of ASCII holds, and one
	/// single way out. Every ASCII character in those states missed the table and took the
	/// chain, which is to say the table was working for eighty-eight states out of five
	/// hundred.
	/// </para>
	/// <para>
	/// A way out counts where any part of it falls inside, because the row is filled by
	/// clipping and half a way out is half a row that answers. Characters break the tie, and
	/// then the window is slid as far down as it can go without dropping any way it was
	/// chosen for — the room below is free, since those cells refuse exactly as the chain
	/// would, and it is where the characters that end a token live.
	/// </para>
	/// </remarks>
	static int Window(IReadOnlyList<(IReadOnlyList<CharRange> On, int To)> ways)
	{
		if (ways.Count == 0)
			return -1;

		// Two candidates and no more: ASCII, or the best place above it. A row is 128 wide
		// and the characters that *end* a token — the space, the comma, the operator — are
		// all below 128 in every language there is, so a window that begins part way up
		// ASCII is never the right answer: it buys Latin-1 letters and sells the space.
		var best  = (Low: 0, Ways: 0L, Chars: 0);
		var ranks = Ranked.Of(ways);

		Weigh(ref best, ranks, 0);

		// Every place above ASCII a range of a way out begins, in the order the ways have them,
		// each once. Where the ways are disjoint — a deterministic state's always are — no two
		// ranges begin at one place, and there is nothing to tell apart.
		var tried = ranks.Disjoint ? null : new HashSet<int>();

		foreach (var way in ways)
			foreach (var range in way.On)
				if (range.From >= Reach && (tried is null || tried.Add(range.From)))
					Weigh(ref best, ranks, range.From);

		return best.Ways == 0 ? -1 : best.Low;
	}

	/// <summary>
	/// Every range of every way out, in one list ordered by where it begins.
	/// </summary>
	/// <remarks>
	/// A state over <c>\p{L}</c> has hundreds of ranges and as many candidate windows, and
	/// weighing each candidate against every range was the most expensive thing the lexer's
	/// emitter did. In order, a window only has to look at the ranges that reach it: they
	/// start at the first one that ends inside or past it and stop at the first one that
	/// begins past its top. Where the ranges are disjoint — which ways out of a deterministic
	/// state always are — the first of them is a binary search; where they are not, the walk
	/// starts at the beginning and reads the same ranges.
	/// </remarks>
	sealed class Ranked
	{
		public int[] From = [];
		public int[] To   = [];
		public int[] Way  = [];
		public bool  Disjoint;

		public static Ranked Of(IReadOnlyList<(IReadOnlyList<CharRange> On, int To)> ways)
		{
			var count = 0;

			foreach (var way in ways)
				count += way.On.Count;

			// Sorted by where each range begins, the range carried along by its place in the
			// ways. Ranges that begin at one place — only where the ways overlap, which a
			// deterministic state's do not — may come out in either order: nothing read off the
			// ranking depends on which, since a window sums, bounds and sets bits over them.
			var from  = new int[count];
			var order = new int[count];
			var to    = new int[count];
			var owner = new int[count];
			var at    = 0;

			for (var i = 0; i < ways.Count; i++)
				foreach (var range in ways[i].On)
				{
					from[at]  = range.From;
					to[at]    = range.To;
					owner[at] = i;
					order[at] = at;
					at++;
				}

			Array.Sort(from, order);

			var ranked = new Ranked
			{
				From     = from,
				To       = new int[count],
				Way      = new int[count],
				Disjoint = true,
			};

			for (var i = 0; i < count; i++)
			{
				ranked.To[i]  = to[order[i]];
				ranked.Way[i] = owner[order[i]];

				if (i > 0 && from[i] <= ranked.To[i - 1])
					ranked.Disjoint = false;
			}

			return ranked;
		}

		/// <summary>The first range that could reach a window beginning at <paramref name="low"/>.</summary>
		public int FirstReaching(int low)
		{
			if (!Disjoint)
				return 0;

			int lo = 0, hi = To.Length;

			while (lo < hi)
			{
				var mid = (lo + hi) >> 1;

				if (To[mid] < low)
					lo = mid + 1;
				else
					hi = mid;
			}

			return lo;
		}
	}

	/// <summary>One candidate window, scored and kept if it is the best so far.</summary>
	/// <remarks>
	/// <para>
	/// Scored by <em>which</em> ways out it admits and not by how many, which is the
	/// distinction the third wrong answer turned on. Two windows admitting the same ways are
	/// the same answer, and the lower one is the better of two same answers: what the higher
	/// one holds extra belongs to a way the row already answers for, and the chain answers
	/// for it exactly as well. That is a state whose only way out is "any identifier
	/// character" — ASCII holds sixty-three of them and a window up in Latin-1 holds a
	/// hundred and twenty-eight, and the sixty-three are the ones anybody types.
	/// </para>
	/// <para>
	/// Where the ways differ the count decides, and then the characters — which is what tells
	/// a row over Cyrillic letters from a row over the single <c>'='</c> standing beside
	/// them. A window above ASCII is slid down as far as it goes without losing a character
	/// it holds, so that it sits on its alphabet rather than one reach past it.
	/// </para>
	/// </remarks>
	static void Weigh(
		ref (int Low, long Ways, int Chars) best,
		Ranked ways,
		int low)
	{
		var high  = low + Reach - 1;
		var taken = 0L;
		var held  = 0;
		var least = int.MaxValue;
		var most  = -1;

		for (var i = ways.FirstReaching(low); i < ways.From.Length && ways.From[i] <= high; i++)
		{
			var from = Math.Max(ways.From[i], low);
			var to   = Math.Min(ways.To[i], high);

			if (from > to)
				continue;

			held  += to - from + 1;
			least  = Math.Min(least, from);
			most   = Math.Max(most, to);

			// Sixty-four ways out is more than any state here has, and a state with more
			// simply shares one bit between two of them — which costs a worse window and
			// never a wrong one.
			taken |= 1L << (ways.Way[i] & 63);
		}

		if (taken == 0)
			return;

		var at2 = low == 0 ? 0 : Math.Max(Reach, Math.Min(least, most - Reach + 1));

		if (best.Ways != 0)
		{
			// The same ways: keep whichever sits lower. Different ways: more of them, and
			// then more characters.
			if (taken == best.Ways)
			{
				if (at2 >= best.Low)
					return;
			}
			else
			{
				var mine  = Count(taken);
				var found = Count(best.Ways);

				if (mine < found || mine == found && held <= best.Chars)
					return;
			}
		}

		best = (at2, taken, held);
	}

	static int Count(long bits)
	{
		var many = 0;

		while (bits != 0)
		{
			bits &= bits - 1;
			many++;
		}

		return many;
	}

	// A table's numbers, a row of them to a line. One overload per element type the tables
	// have, each written straight into the file: these run to hundreds of thousands of
	// numbers, and a builder per line, a boxed value per number and two strings per line to
	// trim it was work for nothing.

	static void Numbers(Writer text, byte[] values)
	{
		var row = new Row(text);

		foreach (var value in values)
			row.Add(value);

		row.End();
	}

	static void Numbers(Writer text, List<int> values)
	{
		var row = new Row(text);

		foreach (var value in values)
			row.Add(value);

		row.End();
	}

	static void Numbers(Writer text, List<long> values)
	{
		var row = new Row(text);

		foreach (var value in values)
			row.Add(value);

		row.End();
	}

	/// <summary>
	/// A line of numbers being written: a tab in, <c>1, 2, 3,</c>, and a new line once the line
	/// with its separator would reach 92 characters.
	/// </summary>
	struct Row(Writer text)
	{
		StringBuilder? _line;
		int            _width;

		public void Add(long value)
		{
			if (_line is null)
			{
				_line  = text.OpenLine().Append('	');
				_width = 1;
			}
			else
			{
				_line.Append(' ');
			}

			var before = _line.Length;

			_line.Append(value).Append(',');

			// Counted with the space that follows, as the line was measured when it carried one.
			_width += _line.Length - before + 1;

			if (_width >= 92)
				End();
		}

		public void End()
		{
			if (_line is null)
				return;

			text.CloseLine();
			_line = null;
		}
	}

	/// <summary>
	/// What a state that goes back to itself carries on with: one row of two hundred and
	/// fifty-six bytes for each such state, and where each state's row is.
	/// </summary>
	/// <remarks>
	/// The run first read the state table, which is what the loop above reads: a window
	/// into tens of thousands of <c>short</c> cells, and a load that misses where a small
	/// one would not. Measured, that was 1.2 ns a character against the 0.58 the trivia
	/// seam pays for its own two hundred and fifty-six bytes. So a run gets a row of its
	/// own, and there are as many rows as there are states that run — five or ten in a
	/// language, against five hundred states.
	/// </remarks>
	static void Runs(Writer text, LexicalAutomaton machine, string tag)
	{
		var at   = new byte[machine.Next.Count];
		var rows = new List<byte[]>();

		for (var state = 0; state < machine.Next.Count; state++)
		{
			var row = default(byte[]);

			foreach (var (on, to) in machine.From(state))
			{
				if (to != state)
					continue;

				row = new byte[Reach * 2];

				foreach (var range in on)
					for (int c = range.From; c <= range.To && c < row.Length; c++)
						row[c] = 1;
			}

			// Rows are shared by content: a language has one idea of what a word carries on
			// with, and every state of its keyword trie that loops has the same one.
			if (row is null)
				continue;

			var same = rows.FindIndex(one => one.AsSpan().SequenceEqual(row));

			if (same < 0)
			{
				if (rows.Count == byte.MaxValue)
					continue;

				same = rows.Count;
				rows.Add(row);
			}

			at[state] = (byte)same;
		}

		text.Line("/// <summary>Which row of Scan_Running each state runs over.</summary>");
		Bytes(text, $"Lex_DotGram{tag}_Runs", at);
		text.Line();
		text.Line("/// <summary>What each run carries on with, a row of 256 bytes each.</summary>");
		Bytes(text, $"Lex_DotGram{tag}_Running", [.. rows.SelectMany(one => one)]);
		text.Line();
	}

	/// <summary>One byte array, wrapped at a readable width.</summary>
	static void Bytes(Writer text, string name, IReadOnlyList<byte> values)
	{
		if (Spelt)
		{
			Spelled(text, $"static readonly byte[] {name}", $"Lex_DotGram{Tag}_Bytes", [.. values.Select(static one => (int)one)]);

			return;
		}

		text.Line($"static readonly byte[] {name} =");

		using (text.Braces("", ";"))
		{
			var row = new StringBuilder("\t");

			foreach (var one in values)
			{
				row.Append(one).Append(", ");

				if (row.Length < 92)
					continue;

				text.Line(row.ToString().TrimEnd());
				row.Clear().Append('\t');
			}

			if (row.Length > 1)
				text.Line(row.ToString().TrimEnd());
		}
	}

	static void Accepting(Writer text, LexicalAutomaton machine, string tag)
	{
		text.Line("/// <summary>The kind each state accepts, one-based; 0 where it accepts none.</summary>");

		if (Spelt)
		{
			var kinds = new List<int>(machine.Next.Count);

			for (var state = 0; state < machine.Next.Count; state++)
				kinds.Add(machine.Accepts[state] < 0 ? 0 : Kinds is null ? machine.Accepts[state] + 1 : Kinds[machine.Accepts[state]]);

			Spelled(text, $"static readonly int[] Lex_DotGram{tag}_Accepts", $"Lex_DotGram{tag}_Numbers", kinds);

			return;
		}

		text.Line($"static readonly int[] Lex_DotGram{tag}_Accepts =");

		using (text.Braces("", ";"))
		{
			var row = new StringBuilder("\t");

			for (var state = 0; state < machine.Next.Count; state++)
			{
				var accepts = machine.Accepts[state];

				row.Append(accepts < 0 ? 0 : Kinds is null ? accepts + 1 : Kinds[accepts]).Append(", ");

				if (row.Length < 92)
					continue;

				text.Line(row.ToString().TrimEnd());
				row.Clear().Append('\t');
			}

			if (row.Length > 1)
				text.Line(row.ToString().TrimEnd());
		}
	}

	/// <summary>
	/// How many states one method may hold.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Not a size in lines but a size in basic blocks, which is the measure the JIT reads.
	/// Written as one method, <c>SqlStandard92</c>'s scanner came to 26,637 bytes of IL and
	/// the runtime said what it thought of that: <c>Tier-0 switched MinOpts</c> — never
	/// optimized, and re-compiled worse rather than better — while the syntactic machine
	/// beside it, four thousand bytes after its own division, reached <c>Tier1 with
	/// Synthesized PGO</c>.
	/// </para>
	/// <para>
	/// Direct code was chosen over a table on the strength of 1,034 tests against 473,616
	/// table cells. The 1,034 was right and the conclusion wrong: a test is not a block, and
	/// 528 <c>case</c> labels are a great many blocks. So the states are divided the way the
	/// syntactic machine's are, and each part is a method the JIT will look at.
	/// </para>
	/// </remarks>
	const int Held = 4096;

	/// <summary>Blocks a part of the chain is divided under.</summary>
	/// <remarks>
	/// <para>
	/// <see cref="Held"/> counts states, which is not what the JIT counts. A grammar whose
	/// keywords are a trie has hundreds of states asking the same question and sharing one
	/// body, and a grammar with a wider alphabet has few states each asking a great many —
	/// so four thousand states can be a hundred blocks or three thousand, and only one of
	/// those fits under the limit. Sixty words added to T-SQL's <c>DROP</c> put
	/// <c>Scan_Part0</c> at 2,266 blocks with nothing left to divide, which is the wall a
	/// language with a thousand keywords walks into on its way in.
	/// </para>
	/// <para>
	/// So the cut is by size and the state count is the ceiling rather than the measure.
	/// Same budget the syntactic machine divides under (Machine.Parts.cs), and for the same
	/// reason: under it a method is optimized, over it the JIT gives up on the whole method.
	/// </para>
	/// </remarks>
	const int Budget = 1500;

	static void Scanner(Writer text, LexicalAutomaton machine, string tag, IReadOnlyList<int> lows, bool runsOut)
	{
		// Before anything is written, because the dispatch names the cuts and the parts are
		// the cuts: what a part costs is what its bodies come to, and the bodies are made
		// once here for both.
		var chain = Chained(machine, lows);
		var parts = chain.Count;

		text.Line("/// <summary>");
		text.Line("/// One token: its kind by way of <paramref name=\"kind\"/>, and where it ends.");
		text.Line("/// </summary>");
		text.Line("/// <remarks>");
		text.Line("/// Longest match. The machine is run until it can go no further and the last state");
		text.Line("/// that accepted is the answer, which is why a keyword beats the identifier it starts");
		text.Line("/// and <c>&gt;=</c> beats <c>&gt;</c> without either being written down as a rule.");
		text.Line("/// </remarks>");
		text.Line("/// <returns>Where the token ends, or <paramref name=\"pos\"/> where none begins here.</returns>");

		// The grammar's own scanner keeps its plain name and is internal: the kind it answers
		// with is the grammar's own numbering, which no constant names and which changes with
		// the grammar, so it is no contract to publish. A host that wants token boundaries
		// writes a method of its own over it. A tagged machine scans for a continuation or an
		// unbound terminal on the generated code's behalf, and keeps the accessibility of the
		// other members whose names carry the mark.
		text.Line(tag.Length == 0
			? "internal static int Scan(global::System.ReadOnlySpan<char> text, int pos, out int kind)"
			: $"static int Lex_DotGram{tag}(global::System.ReadOnlySpan<char> text, int pos, out int kind)");

		// Two loops. The first reads the characters the rows hold, which is every character of an
		// ordinary input, and has no call in it: what it reads from — the tables, taken into locals
		// once — and what it keeps — the state, the place, the last accept — then all stay in
		// registers. Written as one loop, the call a character outside its state's row makes (the
		// chains of `Part`) stood inside it, and across a call only five registers survive: the
		// place and the accept went to the stack on every character, and the four tables were
		// loaded from their fields again on every character. A character no row holds hands the
		// reading on, as it stands, to the second loop, which is the loop as it was.
		var table = $"Lex_DotGram{tag}";
		var on    = $"{table}_On";
		var zero  = Rows.All(static one => one.Low == 0);

		using (text.Braces())
		{
			text.Line("// A place before the text is left to the loop that reads it there, and is refused by the text.");
			text.Line("if (pos < 0)");

			using (text.Indent())
				text.Line($"return {on}(text, pos, 0, pos, 0, out kind);");

			text.Line();
			text.Line($"var states    = {table}_States;");
			text.Line($"var cells     = {table}_Cells;");

			if (Class is not null)
				text.Line($"var classes   = {table}_Class;");

			text.Line($"var accepting = {table}_Accepts;");
			text.Line($"var running   = {table}_Running;");
			text.Line("var state     = 0;");
			text.Line("var end       = pos;");
			text.Line("var found     = 0;");
			text.Line("var p         = pos;");
			text.Line();

			using (text.Braces("while ((uint)p < (uint)text.Length)", ""))
			{
				text.Line("var c = text[p];");

				// Where every row sits at zero, which is every machine over ASCII, the row's place
				// is not read at all: the character is its own column.
				var column = zero ? "c" : "at";

				if (!zero)
				{
					text.Line("var row = states[state];");
					text.Line("var at  = c - (int)(row >> 32);");
				}

				text.Line();
				text.Line("// A character its state's row does not hold: the reading goes on where a state may ask anything of it.");
				text.Line(zero ? $"if (c >= {Reach})" : $"if ((uint)at >= {Reach}u)");

				using (text.Indent())
					text.Line($"return {on}(text, p, state, end, found, out kind);");

				text.Line();
				text.Line(
					$"var next = cells[{(zero ? "(int)states[state]" : "(int)row")} + " +
					$"{(Class is null ? column : $"classes[{column}]")}];");
				text.Line();
				text.Line("if (next < 0)");

				using (text.Indent())
					text.Line("break;");

				text.Line();
				text.Line("p++;");
				text.Line();

				// A transition back where it came from is a run of one class, and the table says
				// the same thing about every character of it — the same next state, and so the
				// same accept. Taken here, the row is read once instead of once a character and
				// the accept written once instead of overwritten at each: one load a character
				// where the loop above waits on three that depend on one another.
				//
				// The compare is not free and there is no way to have the run without it: it was
				// tried as a table of which states run, as a call, and written out with the row
				// already in hand, and all three measure alike (docs/internal/next.md). A branch in a loop
				// that waits on a dependent chain costs two to ten per cent, and a run entered
				// and left at once is all cost. The trade is against how long a token is: a name
				// of one letter pays it, and `customer_id` is read a fifth faster, `1000` and a
				// quoted string likewise. Four or five characters is where it turns.
				text.Line("// A run of one class, which the row above already decided.");
				text.Line("if (next == state)");

				using (text.Braces())
				{
					text.Line($"var over = {table}_Runs[state] << 8;");
					text.Line();

					using (text.Braces("while ((uint)p < (uint)text.Length)", ""))
					{
						text.Line("var ahead = text[p];");
						text.Line();
						text.Line($"if (ahead > {Reach * 2 - 1} || running[over + ahead] == 0)");

						using (text.Indent())
							text.Line("break;");

						text.Line();
						text.Line("p++;");
					}
				}

				text.Line("else");

				using (text.Indent())
					text.Line("state = next;");

				text.Line();
				text.Line("var accepts = accepting[state];");
				text.Line();
				text.Line("if (accepts != 0)");

				using (text.Braces())
				{
					text.Line("end   = p;");
					text.Line("found = accepts;");
				}
			}

			text.Line();
			text.Line("kind = found;");
			text.Line();
			text.Line("return end;");
		}

		text.Line();
		text.Line("/// <summary>");
		text.Line("/// The same token read on from a character outside its state's row: every state's every way on.");
		text.Line("/// </summary>");
		text.Line($"static int {on}(global::System.ReadOnlySpan<char> text, int p, int state, int end, int found, out int kind)");

		using (text.Braces())
		{
			using (text.Braces("while (p < text.Length)", ""))
			{
				Step();

				text.Line();
				text.Line("if (next < 0)");

				using (text.Indent())
					text.Line("goto Done;");

				text.Line();
				text.Line("var again = next == state;");
				text.Line();
				text.Line("state = next;");
				text.Line("p++;");
				text.Line();
				text.Line("// A run of one class, which the row above already decided.");
				text.Line("if (again)");

				using (text.Braces())
				{
					text.Line($"var over = Lex_DotGram{tag}_Runs[state] << 8;");
					text.Line();

					using (text.Braces("while (p < text.Length)", ""))
					{
						text.Line("var ahead = text[p];");
						text.Line();
						text.Line($"if (ahead > {Reach * 2 - 1} || Lex_DotGram{tag}_Running[over + ahead] == 0)");

						using (text.Indent())
							text.Line("break;");

						text.Line();
						text.Line("p++;");
					}
				}
				text.Line();
				text.Line($"var accepts = Lex_DotGram{tag}_Accepts[state];");
				text.Line();
				text.Line("if (accepts != 0)");

				using (text.Indent())
					text.Line("(end, found) = (p, accepts);");
			}

			text.Line();
			text.Line("Done:");
			text.Line("kind = found;");
			text.Line();
			text.Line("return end;");
		}

		// Asked only where Scan found nothing, so the loop above is not touched: what it costs is
		// paid once, at the end of a text that ends inside a token, and never per character.
		if (runsOut)
		{
			text.Line();
			text.Line("/// <summary>");
			text.Line("/// Whether the text ends inside a token: the machine, run from <paramref name=\"pos\"/>,");
			text.Line("/// is still on its way to one where the characters run out.");
			text.Line("/// </summary>");
			text.Line("/// <remarks>");
			text.Line("/// Asked where <c>Scan</c> found no token, to tell a character no token begins with from");
			text.Line("/// one whose token is cut short by the end of the text or the window: an unclosed string");
			text.Line("/// or a half-written operator, which more input could still complete. Every state the");
			text.Line("/// machine reaches leads on to an accepting one, so being in one at the end is enough.");
			text.Line("/// </remarks>");

			using (text.Braces($"static bool Lex_DotGram{tag}_RunsOut(global::System.ReadOnlySpan<char> text, int pos)"))
			{
				text.Line("var state = 0;");
				text.Line();

				using (text.Braces("for (var p = pos; p < text.Length; p++)", ""))
				{
					Step();

					text.Line();
					text.Line("if (next < 0)");

					using (text.Indent())
						text.Line("return false;");

					text.Line();
					text.Line("state = next;");
				}

				text.Line();
				text.Line("return true;");
			}
		}

		// One transition: where `state` goes on `text[p]`, into `next`.
		void Step()
		{
			text.Line("var c    = text[p];");
			text.Line($"var row  = Lex_DotGram{tag}_States[state];");
			text.Line("var at   = c - (int)(row >> 32);");
			text.Line("int next;");
			text.Line();

			// One compare against a constant, because every row is the same width — what
			// varies is where it starts, and that is the half of the descriptor worth
			// loading. What falls outside is what the chains were always for: a Unicode
			// category, and the gap on either side of what one state admits. Both are off
			// the path an ordinary input takes.
			text.Line($"if ((uint)at < {Reach}u)");

			using (text.Indent())
				text.Line(
					Class is null
						? $"next = Lex_DotGram{tag}_Cells[(int)row + at];"
						: $"next = Lex_DotGram{tag}_Cells[(int)row + Lex_DotGram{tag}_Class[at]];");

			text.Line("else");

			using (text.Braces())
			{
				text.Line("next =");

				using (text.Indent())
					for (var part = 0; part < parts; part++)
						text.Line(
							part == parts - 1
								? $"Lex_DotGram{tag}_Part{part}(state, c);"
								: $"state <= {chain[part].Last} ? Lex_DotGram{tag}_Part{part}(state, c) :");
			}
		}

		for (var part = 0; part < chain.Count; part++)
		{
			var (first, last, states) = chain[part];

			text.Line();
			text.Line($"/// <summary>Where states {first} to {last} go, or -1 for nowhere.</summary>");

			using (text.Braces($"static int Lex_DotGram{tag}_Part{part}(int state, char c)"))
			using (text.Braces("switch (state)", ""))
			{
				var shared = new Dictionary<string, List<int>>();

				foreach (var (state, body) in states)
				{
					if (!shared.TryGetValue(body, out var together))
						shared[body] = together = [];

					together.Add(state);
				}

				// Written once for however many states ask it. What is left of a state after
				// its row has answered is usually one question — "is this a letter, and is it
				// therefore more of the identifier I am reading" — and a keyword trie has
				// hundreds of states asking exactly that and going to the same place.
				foreach (var one in shared)
				{
					foreach (var state in one.Value)
						text.Line($"case {state}:");

					using (text.Indent())
						foreach (var line in one.Key.Split('\n'))
							text.Line(line);
				}

				text.Line("default: return -1;");
			}
		}
	}

	/// <summary>
	/// The chain divided into parts, each under <see cref="Budget"/> blocks.
	/// </summary>
	/// <remarks>
	/// The bodies are made here rather than inside each part, because what a part costs is
	/// what its bodies come to and a body is shared by however many states ask it — so the
	/// cut cannot be made before they are written and the parts cannot be written before the
	/// cut. A body that two parts both need is written into both, which is the price of the
	/// division and a small one: the states that share a body are almost always adjacent,
	/// being the middle of one keyword's trie.
	/// </remarks>
	static List<(int First, int Last, List<(int State, string Body)> States)> Chained(
		LexicalAutomaton machine, IReadOnlyList<int> lows)
	{
		var chain = new List<(int, int, List<(int, string)>)>();
		var states = new List<(int, string)>();
		var seen   = new HashSet<string>(StringComparer.Ordinal);
		var first  = 0;
		var cost   = 0;

		var cancellation = Ambient.Current.Cancellation;

		for (var state = 0; state < machine.Next.Count; state++)
		{
			cancellation.ThrowIfCancellationRequested();

			// Only what the row does not answer for reaches here, so only that is asked.
			// Everything a state admits inside its own window was decided before this method
			// was called, and a test for it is a line that cannot run — which was most of
			// them: the first state of `SqlStandard92` wrote forty-four and needed one.
			var outside = new List<(IReadOnlyList<CharRange> On, int To)>();

			foreach (var (on, to) in machine.From(state))
			{
				var kept = Beyond(on, lows[state]);

				if (kept.Count > 0)
					outside.Add((kept, to));
			}

			if (outside.Count == 0)
				continue;

			// Whether a character below ASCII can reach this case at all. It cannot where
			// the state's row begins at zero: the row is 128 wide, so every such character
			// was answered before the chain was called, and a set test here may read the
			// half above ASCII and nothing else.
			Reached = lows[state] != 0;

			var body = string.Join(
				"\n",
				outside.Select(one => $"if ({Test(one.On)}) return {one.To};").Append("return -1;"));

			// A label is a block, and a body is its tests. A body already written in this
			// part costs nothing more; one that is new costs what it is.
			var more = 1 + (seen.Add(body) ? Blocks(body) : 0);

			if (cost + more > Budget && states.Count > 0)
			{
				chain.Add((first, states[states.Count - 1].Item1, states));

				states = [];
				seen   = new HashSet<string>(StringComparer.Ordinal);
				first  = state;
				cost   = 0;

				seen.Add(body);
				more = 1 + Blocks(body);
			}

			states.Add((state, body));
			cost += more;

			if (state - first + 1 >= Held)
			{
				chain.Add((first, state, states));

				states = [];
				seen   = new HashSet<string>(StringComparer.Ordinal);
				first  = state + 1;
				cost   = 0;
			}
		}

		chain.Add((first, Math.Max(first, machine.Next.Count - 1), states));

		return chain;
	}

	/// <summary>What a body comes to, counted the way the JIT counts.</summary>
	/// <remarks>
	/// A `return` is a block and every `||` inside a test is another, which is the same
	/// arithmetic <c>Machine.Parts.cs</c> does over rendered code. A searched array is one
	/// call and one branch however wide the set it stands for, which is most of the point
	/// of having it.
	/// </remarks>
	static int Blocks(string body)
	{
		var count = 0;

		foreach (var line in body.Split('\n'))
		{
			count++;

			for (var at = line.IndexOf("||", StringComparison.Ordinal); at >= 0;
				at = line.IndexOf("||", at + 2, StringComparison.Ordinal))
			{
				count++;
			}
		}

		return count;
	}

	/// <summary>What is left of a set once the state's own row has answered for it.</summary>
	/// <remarks>
	/// A row is <see cref="Reach"/> wide and holds every answer inside it, so a chain reached
	/// after it can only ever be asked about a character outside — and asking about one
	/// inside is a line that cannot run. A state with no row at all keeps everything.
	/// </remarks>
	static List<CharRange> Beyond(IReadOnlyList<CharRange> ranges, int low)
	{
		var kept = new List<CharRange>();

		if (low < 0)
			return [.. ranges];

		var high = low + Reach - 1;

		foreach (var range in ranges)
		{
			if (range.From < low)
				kept.Add(new CharRange(range.From, (char)Math.Min((int)range.To, low - 1)));

			if (range.To > high)
				kept.Add(new CharRange((char)Math.Max((int)range.From, high + 1), range.To));
		}

		return kept;
	}

	/// <summary>
	/// A test over <c>c</c> for a set of ranges.
	/// </summary>
	/// <remarks>
	/// Comparisons while there are few enough to read, and a searched array of bounds beyond
	/// that — which is what a Unicode category comes to, and what most of the wide sets here
	/// are. The same two shapes the character machine uses, for the same reason: below the
	/// threshold the branches predict and above it the search is shorter than the branches.
	/// </remarks>
	static string Test(IReadOnlyList<CharRange> ranges)
	{
		// Hundreds of states ask about one set — every state of a keyword trie whether a character
		// is more of the identifier it is reading — and while one machine is written the test is
		// the same each time, the fields it names included: worked out once. Whether a character
		// below ASCII can arrive is part of the question (Searched).
		var key = new char[ranges.Count * 2 + 1];

		key[0] = Reached ? '1' : '0';

		for (var i = 0; i < ranges.Count; i++)
		{
			key[i * 2 + 1] = ranges[i].From;
			key[i * 2 + 2] = ranges[i].To;
		}

		var asked = new string(key);

		if (Tests.TryGetValue(asked, out var known))
			return known;

		return Tests[asked] = ranges.Count > Written ? Searched(ranges) : Compared(ranges);
	}

	/// <summary>A set's ranges compared one at a time.</summary>
	static string Compared(IReadOnlyList<CharRange> ranges)
	{
		return string.Join(
			" || ",
			ranges.Select(range =>
				range.From == range.To
					? $"c == {CSharpEmitter.Char(range.From)}"
					: $"c >= {CSharpEmitter.Char(range.From)} && c <= {CSharpEmitter.Char(range.To)}"));
	}

	/// <summary>
	/// Each test written for the machine being written, by its set and <see cref="Reached"/>.
	/// </summary>
	[ThreadStatic] static Dictionary<string, string>? _tests;

	static Dictionary<string, string> Tests => _tests ??= new(StringComparer.Ordinal);

	/// <summary>How many ranges are worth writing out before a search is shorter.</summary>
	const int Written = 4;

	[ThreadStatic] static string? _tag;

	static string Tag
	{
		get => _tag ?? "";
		set => _tag = value;
	}

	/// <summary>
	/// A wide set, cut at the top of ASCII so that its halves can be shared apart.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Whole, these sets are what a generated lexer is mostly made of: <c>SqlStandard92</c>
	/// had sixty-seven of them and they were <b>65% of the file</b>. They are that many
	/// because a keyword trie has a state per prefix and each one's "any letter that is not
	/// one I branch on" is a set of its own — four hundred ranges, written out again for
	/// every state.
	/// </para>
	/// <para>
	/// And they are nearly the same set. A trie branches on the letters that begin the words
	/// of a language, which are ASCII in every language that has keywords; above ASCII all
	/// sixty-seven are the same Unicode letters. Cut at <c>U+0080</c> there are <b>three</b>
	/// distinct upper halves among the sixty-seven, one of which covers sixty-four — so the
	/// half that is enormous is written three times and the half that differs is a handful of
	/// characters.
	/// </para>
	/// <para>
	/// Nothing about the reading changes: the halves are searched by the same parity rule,
	/// and which one to search is a comparison against a constant.
	/// </para>
	/// </remarks>
	static string Searched(IReadOnlyList<CharRange> ranges)
	{
		var low  = new List<CharRange>();
		var high = new List<CharRange>();

		foreach (var range in ranges)
		{
			if (range.From < Ascii)
				low.Add(new CharRange(range.From, (char)Math.Min((int)range.To, Ascii - 1)));

			if (range.To >= Ascii)
				high.Add(new CharRange((char)Math.Max((int)range.From, Ascii), range.To));
		}

		// A bitmap is eight kilobytes whatever it holds, so it is spent only where it is
		// paid for: on a set with hundreds of ranges, which is what a Unicode category is.
		// A smaller one keeps the parity search — a set of thirty-six ranges is 144 bytes of
		// bounds against eight kilobytes, and a grammar naming many small classes would
		// otherwise put a bitmap in the assembly for each of them.
		var above = high.Count > Bitmapped
			? $"(Lex_DotGram{Tag}_High{Field(high)}[c >> 3] & (1 << (c & 7))) != 0"
			: $"Lex_DotGram{Tag}_Between(c, Lex_DotGram{Tag}_Bounds{Edge(high)})";

		// Written out rather than called: behind a method taking a span, every character
		// pays for materializing the half it will not read, which measured as a fifth of the
		// time on an input that is all keywords. And where ASCII cannot arrive there is
		// nothing to choose between, so the test is what is left of it.
		return Reached
			? $"(c < {Ascii} ? (Lex_DotGram{Tag}_Low{Below(low)}[c >> 6] & (1UL << (c & 63))) != 0 : {above})"
			: above;
	}

	/// <summary>
	/// How many ranges make a bitmap worth eight kilobytes.
	/// </summary>
	/// <remarks>
	/// A Unicode category is four hundred ranges and a class somebody wrote out is a dozen;
	/// there is no continuum here to cut in the middle of, so the number only has to fall
	/// between them. Sixty-four, which is also about where the parity search stops being six
	/// steps and starts being ten.
	/// </remarks>
	const int Bitmapped = 64;

	/// <summary>The field holding one run of alternating bounds.</summary>
	static int Edge(IReadOnlyList<CharRange> ranges)
	{
		var bounds = string.Join(
			", ",
			ranges.SelectMany(range =>
				new[] { CSharpEmitter.Char(range.From), CSharpEmitter.Char((char)(range.To + 1)) }));

		if (!Edged.TryGetValue(bounds, out var at))
		{
			Edged[bounds] = at = Edges.Count;
			Edges.Add(bounds);
		}

		return at;
	}

	/// <summary>The ASCII half, as the 128 bits it is.</summary>
	/// <remarks>
	/// Two numbers, because that is all 128 characters take. This is the half a keyword
	/// trie's states disagree about — they branch on the letters that begin words — so there
	/// are as many of these as there are states asking, and each is sixteen bytes.
	/// </remarks>
	static int Below(IReadOnlyList<CharRange> ranges)
	{
		var bits = new ulong[2];

		foreach (var range in ranges)
			for (var c = (int)range.From; c <= range.To && c < Ascii; c++)
				bits[c >> 6] |= 1UL << (c & 63);

		var text = $"0x{bits[0]:X16}UL, 0x{bits[1]:X16}UL";

		if (!Lows.TryGetValue(text, out var at))
		{
			Lows[text] = at = Low.Count;
			Low.Add(text);
		}

		return at;
	}

	/// <summary>Where ASCII stops and the categories begin.</summary>
	const int Ascii = 0x80;

	/// <summary>
	/// The half above ASCII, worked out here and printed as the bits it is.
	/// </summary>
	/// <remarks>
	/// Eight kilobytes covering the whole sixteen-bit alphabet — every script of the plane
	/// and not one of them, which is what a set named by a Unicode category holds. Printed
	/// as a byte literal behind a <c>ReadOnlySpan&lt;byte&gt;</c>, which the compiler puts
	/// in the assembly's own data rather than in an array: nothing is allocated, nothing
	/// runs when the type is loaded, and reading it is a load and a bit test.
	/// </remarks>
	static int Field(IReadOnlyList<CharRange> ranges)
	{
		var bits = Filling;

		Fill(bits, ranges);

		// Nearly every field asked for is one already declared. Printed, eight thousand bytes
		// are eight thousand strings and one of twenty-odd kilobytes, and that was paid to be
		// told so; the bits say it without any of that.
		if (Fields.TryGetValue(bits, out var at))
			return at;

		var text = string.Join(",", bits);

		if (!Named.TryGetValue(text, out at))
		{
			Named[text] = at = Bounds.Count;
			Bounds.Add(text);
		}

		Fields[(byte[])bits.Clone()] = at;

		return at;
	}

	/// <summary>Sets range interiors a byte at a time, with masks only at the boundaries.</summary>
	static void Fill(byte[] bits, IReadOnlyList<CharRange> ranges)
	{
		Array.Clear(bits, 0, bits.Length);

		for (var i = 0; i < ranges.Count; i++)
		{
			var range = ranges[i];
			if (range.To < range.From)
				continue;

			var first = range.From >> 3;
			var last = range.To >> 3;
			var startMask = (byte)(0xff << (range.From & 7));
			var endMask = (byte)(0xff >> (7 - (range.To & 7)));

			if (first == last)
				bits[first] |= (byte)(startMask & endMask);
			else
			{
				bits[first] |= startMask;
				for (var at = first + 1; at < last; at++)
					bits[at] = 0xff;
				bits[last] |= endMask;
			}
		}
	}

	/// <summary>Two runs of numbers are the same when every number is.</summary>
	sealed class SameInts : IEqualityComparer<int[]>
	{
		public static readonly SameInts Instance = new();

		public bool Equals(int[]? left, int[]? right)
		{
			if (ReferenceEquals(left, right))
				return true;

			if (left is null || right is null || left.Length != right.Length)
				return false;

			for (var i = 0; i < left.Length; i++)
				if (left[i] != right[i])
					return false;

			return true;
		}

		public int GetHashCode(int[] numbers)
		{
			var hash = unchecked((int)2166136261);

			foreach (var one in numbers)
				hash = (hash ^ one) * 16777619;

			return hash;
		}
	}

	/// <summary>Two runs of bytes are the same when every byte is.</summary>
	sealed class SameBytes : IEqualityComparer<byte[]>
	{
		public static readonly SameBytes Instance = new();

		public bool Equals(byte[]? left, byte[]? right)
		{
			if (ReferenceEquals(left, right))
				return true;

			if (left is null || right is null || left.Length != right.Length)
				return false;

			for (var i = 0; i < left.Length; i++)
				if (left[i] != right[i])
					return false;

			return true;
		}

		public int GetHashCode(byte[] bytes)
		{
			var hash = unchecked((int)2166136261);

			foreach (var one in bytes)
				hash = (hash ^ one) * 16777619;

			return hash;
		}
	}

	/// <summary>The smallest writer that will do, so this file owes the emitter nothing.</summary>
	sealed class Writer
	{
		readonly StringBuilder _text = new();
		int _depth;

		/// <summary>What a line loses from its end — one array, where `TrimEnd(' ', '\t')` makes one a call.</summary>
		static readonly char[] Blanks = [' ', '\t'];

		public void Line(string line = "")
		{
			// As the emitter's own writer does: nothing ends in whitespace, and a blank line
			// is an ending rather than an indentation followed by one.
			line = line.TrimEnd(Blanks);

			if (line.Length > 0)
				_text.Append('\t', _depth);

			_text.Append(line).Append("\r\n");
		}

		/// <summary>
		/// A line to write into directly, its indentation already there; <see cref="CloseLine"/>
		/// ends it. Nothing written here may end in whitespace, and an opened line is not left empty.
		/// </summary>
		public StringBuilder OpenLine()
		{
			return _text.Append('\t', _depth);
		}

		/// <summary>Ends a line <see cref="OpenLine"/> began.</summary>
		public void CloseLine()
		{
			_text.Append("\r\n");
		}

		public IDisposable Indent()
		{
			return new Block(this, null, null);
		}

		public IDisposable Braces(string head = "", string? tail = null)
		{
			return new Block(this, head, tail ?? "");
		}

		public void Add(Writer other)
		{
			_text.Append(other._text);
		}

		public override string ToString()
		{
			return _text.ToString();
		}

		sealed class Block : IDisposable
		{
			readonly Writer  _writer;
			readonly string? _tail;

			public Block(Writer writer, string? head, string? tail)
			{
				_writer = writer;
				_tail   = tail;

				if (head is not null)
				{
					if (head.Length > 0)
						writer.Line(head);

					writer.Line("{");
				}

				writer._depth++;
			}

			public void Dispose()
			{
				_writer._depth--;

				if (_tail is not null)
					_writer.Line("}" + _tail);
			}
		}
	}
}
