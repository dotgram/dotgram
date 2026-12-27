using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DotGram.Grammar.Emit;

/// <summary>
/// Every set of items a refusal of one parser class can name, by number: the items written once
/// for the whole class, and each set as the numbers of its items.
/// </summary>
/// <remarks>
/// <para>
/// A set was a property of its own, a <c>new string[] { … }</c> of string literals built the first
/// time a refusal asked for it. A grammar the size of T-SQL's has thousands of them, hundreds
/// naming every keyword, and they were a large part of what the C# compiler was given to read.
/// Written as numbers in one literal they are one token, and the items they share are written once.
/// </para>
/// <para>
/// And a set is written as the runs it is made of, where that is the shorter: the items are
/// numbered in the order the sets first name them, and a set that names every keyword names them
/// in that order, so nearly all of such a set is one number after another. A run is its first
/// number and how many more follow it — T-SQL's sets, 276,000 letters item by item, are 20,000. A
/// grammar whose sets hold few runs keeps them item by item, and the shorter reader that goes with it.
/// </para>
/// <para>
/// A set is still one array for the life of the process, built where a refusal first asks for it
/// and never in the parser class's initializer (D17): a refusal tells two sets apart by reference
/// (<c>Refuse_DotGram</c> drops a tie it holds already, <c>Refuse_DotGram_Over</c> removes the set a
/// longer one covers), and a trace build's explanation finds a refusal by the same reference.
/// </para>
/// <para>
/// What every set shares — the items, where each set begins and the slots the built sets are kept
/// in — is held by a class of its own nested in the parser class (<see cref="Holder"/>), so that
/// the runtime builds it once, on the first use, and every thread sees one of each. It has no
/// static constructor, which leaves it <c>beforefieldinit</c>. A set of its own is the one thing
/// built later, and so the one that takes an atomic: two threads that decode the same number must
/// leave with the same array, since refusals tell sets apart by reference.
/// </para>
/// <para>
/// Numbers are given by whoever owns the list a set is looked up in, not here: machines that share
/// a list share a number for the same items, and a machine with a list of its own gets numbers of
/// its own for items another list holds too. So two sets that were separate references stay
/// separate, whichever machines they come from; what every machine of the class shares is the
/// items, which nothing tells apart by reference.
/// </para>
/// </remarks>
sealed class ExpectedSets
{
	/// <summary>The accessor a site calls with a set's number, which a refusal passes on as it is.</summary>
	public const string Accessor = "ExpectedSet_DotGram";

	/// <summary>
	/// The class nested in the parser class that holds what the sets are built from and in. Not
	/// <c>Expected_DotGram</c>, which is a method of the recovery's.
	/// </summary>
	const string Holder = "ExpectedSets_DotGram";

	/// <summary>
	/// What a site calls to record a refusal of a numbered set where a quiet reading writes down
	/// how far it got: <c>Refused_DotGram</c> with the set built only where it is recorded.
	/// </summary>
	public const string Refused = "RefusedSet_DotGram";

	/// <summary>What a site calls to record a refusal of a numbered set: <c>Refuse_DotGram</c> with the set built only where it is recorded.</summary>
	public const string Refuse = "RefuseSet_DotGram";

	/// <summary>Whether a site passes a set to <see cref="Refused"/> by its number, so that it is written beside the accessor.</summary>
	/// <remarks>
	/// A set built as the argument of a refusal was built whether the refusal recorded it or not:
	/// inside a look, in a quiet reading and behind the furthest refusal nothing is recorded, and
	/// those are most of the refusals a parse that succeeds makes. Its first call then compiled the
	/// decoder and the list of every item the class names, which the parse never read. Passed as a
	/// number, a set is built where it is recorded and nowhere else; what is recorded is the same
	/// array as before, so sets are still told apart by reference.
	/// </remarks>
	public bool CallsRefused { get; set; }

	/// <summary>Whether a site passes a set to <see cref="Refuse"/> by its number (<see cref="CallsRefused"/>).</summary>
	public bool CallsRefuse { get; set; }

	/// <summary>Each set's items, escaped for a string literal, in the order the set names them.</summary>
	readonly List<IReadOnlyList<string>> _sets = [];

	/// <summary>
	/// The calls something wrote into a state. A set asked for and not written is not built at
	/// run time, and its items are left out of the list unless a written set names them too.
	/// </summary>
	public HashSet<string> Used { get; } = new(StringComparer.Ordinal);

	/// <summary>A new number for <paramref name="items"/>, however many numbers the same items have already.</summary>
	public int Add(IReadOnlyList<string> items)
	{
		_sets.Add(items);

		return _sets.Count - 1;
	}

	/// <summary>The call a site writes for the set numbered <paramref name="id"/>.</summary>
	public static string Call(int id)
	{
		return Accessor + "(" + id.ToString(CultureInfo.InvariantCulture) + ")";
	}

	/// <summary>The number <paramref name="call"/> asks for, where it is a call <see cref="Call"/> wrote.</summary>
	public static bool TryId(string call, out int id)
	{
		id = -1;

		return
			call.StartsWith(Accessor + "(", StringComparison.Ordinal) &&
			call.EndsWith(")", StringComparison.Ordinal) &&
			int.TryParse(
				call.Substring(Accessor.Length + 1, call.Length - Accessor.Length - 2),
				NumberStyles.None,
				CultureInfo.InvariantCulture,
				out id);
	}

	/// <summary>
	/// The accessor and what it reads, for the sets something wrote a call to; empty where nothing
	/// did.
	/// </summary>
	/// <param name="utf8">
	/// Whether the consumer's C# is 11 or later, so that the numbers may be a UTF-8 literal, which is
	/// data in the image. Below it they are an ordinary string, which goes to the heap of user
	/// strings: a T-SQL-sized grammar puts a few hundred kilobytes there, against the sixteen
	/// megabytes the whole assembly has (<see cref="SpelledNumbers"/>).
	/// </param>
	public string Render(bool utf8)
	{
		var count = 0;

		for (var id = 0; id < _sets.Count; id++)
			if (Used.Contains(Call(id)))
				count = id + 1;

		if (count == 0)
			return "";

		// The items in the order the written sets first name them, each once; a set is the
		// numbers of its own items in its own order, never sorted, because that order is the
		// order its message names them in.
		var items   = new List<string>();
		var indices = new Dictionary<string, int>(StringComparer.Ordinal);

		// Written two ways, and the shorter kept: item by item, and as runs — for each run of items
		// numbered one after another, in the order the set names them, the first of them and how
		// many more follow it. Each way with where its sets begin, counted in its own letters.
		var plain = new Written(count);
		var runs  = new Written(count);

		var cancellation = Ambient.Current.Cancellation;

		for (var id = 0; id < count; id++)
		{
			cancellation.ThrowIfCancellationRequested();

			if (!Used.Contains(Call(id)))
			{
				plain.Starts[id] = -1;
				runs.Starts[id]  = -1;

				continue;
			}

			plain.Begin(id, _sets[id].Count);
			runs.Begin(id, _sets[id].Count);

			var first = -1;
			var more  = 0;

			foreach (var item in _sets[id])
			{
				if (!indices.TryGetValue(item, out var index))
				{
					index = items.Count;
					indices.Add(item, index);
					items.Add(item);
				}

				plain.Put(index);

				if (first >= 0 && index == first + more + 1)
				{
					more++;

					continue;
				}

				if (first >= 0)
				{
					runs.Put(first);
					runs.Put(more);
				}

				first = index;
				more  = 0;
			}

			if (first >= 0)
			{
				runs.Put(first);
				runs.Put(more);
			}
		}

		// The reader of runs is longer than the reader of items by about this many characters.
		var inRuns  = plain.Width - runs.Width > RunsReader;
		var written = inRuns ? runs : plain;
		var numbers = new List<int>(written.Starts.Length + written.Bodies.Count);

		numbers.AddRange(written.Starts);
		numbers.AddRange(written.Bodies);

		var size = count.ToString(CultureInfo.InvariantCulture);
		var file = new Writer(0);

		// The refusals by number: what Refuse_DotGram and Refused_DotGram do with a set, asking for
		// it only where they read it. Neither reads it inside a look, nor behind the furthest
		// refusal, and Refused_DotGram not in a quiet reading either; there they are given null,
		// which they read nowhere that the set would have been read. Inlined, as Refused_DotGram is: the
		// T-SQL stand's refusing rows read a few per cent slower through one call more at every site.
		if (CallsRefused || CallsRefuse)
		{
			file.Line("// A refusal of a numbered set: the set is built only where the refusal records it, so that a");
			file.Line("// parse that succeeds, which records next to nothing, never decodes a set.");
		}

		if (CallsRefused)
		{
			file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
			using (file.Block($"static void {Refused}(ref Failure failure, int at, int id)"))
				file.Line($"Refused_DotGram(ref failure, at, failure.Quiet || failure.Looking > 0 || at < failure.Position ? null : {Accessor}(id));");

			file.Line();
		}

		if (CallsRefuse)
		{
			file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
			using (file.Block($"static void {Refuse}(ref Failure failure, int at, int id)"))
				file.Line($"Refuse_DotGram(ref failure, at, failure.Looking > 0 || at < failure.Position ? null : {Accessor}(id));");

			file.Line();
		}

		file.Line("// The sets a refusal names, by number: built the first time a refusal asks for one, never in the");
		file.Line("// parser class's initializer, and then the same array for as long as the process lives, because");
		file.Line("// refusals tell sets apart by reference.");

		using (file.Block($"static string[] {Accessor}(int id)"))
			file.Line($"return {Holder}.Built[id] ?? ExpectedDecoded_DotGram(id);");

		file.Line();

		// What the numbers say: where each set begins, after the starts, then each set as how many
		// items it has and the number of each in the list — or, written as runs, the number of
		// each run's first item and how many of the items numbered after it follow. Every number
		// is SpelledNumbers': the number plus one in letters, a lower-case one wherever more of it
		// follows.
		using (file.Block("static string[] ExpectedDecoded_DotGram(int id)"))
		{
			file.Line($"var data  = {Holder}.Data;");
			file.Line($"var items = {Holder}.Items;");
			file.Line($"var at    = {Holder}.Starts[id];");
			file.Line("int value;");
			file.Line();
			Read(file);
			file.Line();
			file.Line("var set = new string[value];");
			file.Line();

			if (inRuns)
			{
				using (file.Block("for (var i = 0; i < set.Length;)"))
				{
					Read(file);
					file.Line("var item = value;");
					Read(file);
					file.Line();
					file.Line("for (var last = item + value; item <= last; item++)");
					file.Then("set[i++] = items[item];");
				}
			}
			else
			{
				using (file.Block("for (var i = 0; i < set.Length; i++)"))
				{
					Read(file);
					file.Line("set[i] = items[value];");
				}
			}

			file.Line();
			file.Line("// Atomic, so that two threads decoding one number leave with the same array.");
			file.Line($"return global::System.Threading.Interlocked.CompareExchange(ref {Holder}.Built[id], set, null) ?? set;");
		}

		file.Line();
		file.Line("// What the sets are built from and in: initialized by the runtime once, on the first use, which");
		file.Line("// is a parser's first recorded refusal. With no static constructor the class is beforefieldinit,");
		file.Line("// which lets the runtime initialize it earlier in principle; CoreCLR and NativeAOT do not here.");

		using (file.Block($"private static class {Holder}"))
		{
			// A property, not a constant: a constant is a second copy of the text in the metadata.
			var line = new StringBuilder(utf8
				? "public static global::System.ReadOnlySpan<byte> Data => "
				: "public static string Data => ");

			SpelledNumbers.Append(line, numbers, utf8);
			line.Append(';');
			file.Line(line.ToString());
			file.Line();
			file.Line($"public static readonly string[]?[] Built = new string[]?[{size}];");
			file.Line();
			file.Line("public static readonly string[] Items = new string[]");
			file.Line("{");

			using (file.Indent())
				foreach (var item in items)
					file.Line($"\"{item}\",");

			file.Line("};");
			file.Line();
			file.Line("public static readonly int[] Starts = DecodedStarts();");
			file.Line();

			using (file.Block("private static int[] DecodedStarts()"))
			{
				file.Line("var data   = Data;");
				file.Line($"var starts = new int[{size}];");
				file.Line("var at     = 0;");
				file.Line("int value;");
				file.Line();

				using (file.Block("for (var i = 0; i < starts.Length; i++)"))
				{
					Read(file);
					file.Line("starts[i] = value;");
				}

				file.Line();
				file.Line("for (var i = 0; i < starts.Length; i++)");
				file.Then("starts[i] += at;");
				file.Line();
				file.Line("return starts;");
			}
		}

		return file.ToString();

		// One number into `value`, from `at` on.
		static void Read(Writer file)
		{
			file.Line("value = 0;");
			file.Line($"while (data[at] >= 0x{SpelledNumbers.More:X2})");
			file.Then($"value = value * {SpelledNumbers.Radix} + data[at++] - 'a';");
			file.Line($"value = value * {SpelledNumbers.Radix} + data[at++] - 'A' - 1;");
		}
	}

	/// <summary>
	/// How many characters the reader of sets written as runs is longer by than the reader of sets
	/// written item by item: what the runs have to save before they are what is written.
	/// </summary>
	const int RunsReader = 256;

	/// <summary>The sets one way of writing them gives: where each begins, in letters from the first, and their numbers.</summary>
	sealed class Written(int count)
	{
		public readonly int[]     Starts = new int[count];
		public readonly List<int> Bodies = [];

		/// <summary>How many letters the bodies are spelled in.</summary>
		public int Width { get; private set; }

		/// <summary>A set begins: where, and how many items it has.</summary>
		public void Begin(int id, int items)
		{
			Starts[id] = Width;
			Put(items);
		}

		public void Put(int number)
		{
			Bodies.Add(number);
			Width += SpelledNumbers.Width(number);
		}
	}
}
