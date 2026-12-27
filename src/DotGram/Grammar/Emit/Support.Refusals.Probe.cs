using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

// A throwaway emission for measuring size, never merged: the recorder by use and the tables of the refusal facts in
// every host the methods read (DOTGRAM_PROBE_RECORDER=1 where the generator runs).
static partial class CSharpEmitter
{
#pragma warning disable RS1035 // A throwaway probe switch, read from the environment on purpose.
	internal static bool ProbeRecorderOn => Environment.GetEnvironmentVariable("DOTGRAM_PROBE_RECORDER") == "1";
#pragma warning restore RS1035

	internal const string ProbeRecorderSupport = """
		/// <summary>
		/// The refusals of one reading: where the furthest stands, whether the input ran out there, and what was recorded
		/// there, each record by its place and the scope of the lexeme it was made in.
		/// </summary>
		internal sealed class Refusals_DotGram
		{
			/// <summary>What a place names can begin only with spacing: said after every other item.</summary>
			internal const byte Spacing = 1;

			/// <summary>A guard that said no: the weakest item, said only where nothing else is.</summary>
			internal const byte Guard = 2;

			/// <summary>A rule's own words: the whole answer.</summary>
			internal const byte Words = 4;

			/// <summary>The end of the input: said last.</summary>
			internal const byte End = 8;

			private struct Record_DotGram
			{
				public int  Place;
				public int  Scope;
				public long Made;
				public bool Quiet;
				public bool Starved;
			}

			/// <summary>The furthest place a refusal counted at, or -1 where none did.</summary>
			public long Furthest = -1;

			/// <summary>Whether a refusal counted at the furthest place was where the input ran out.</summary>
			public bool Starved;

			// <quiet>
			/// <summary>Inside a rule that can begin nothing, how deep: a record places the refusal and names nothing.</summary>
			public int Quiet;
			// </quiet>

			// <negative>
			/// <summary>Inside a negative look, how deep: nothing is recorded.</summary>
			public int Negative;
			// </negative>

			// <trivia>
			/// <summary>Inside the trivia, how deep: a refusal is recorded only where the input ran out.</summary>
			public int Trivia;
			// </trivia>

			private Record_DotGram[] _records = new Record_DotGram[8];
			private int _count;

			// <look>
			private Record_DotGram[] _looked = new Record_DotGram[4];
			private int _lookedCount;
			private int _looks;
			private long _lookAt;
			// </look>

			private long _made;
			private int _scope;
			private int _opened;

			/// <summary>A refusal of the place <paramref name="place"/> at <paramref name="at"/>.</summary>
			public void Record(long at, int place, bool starved)
			{
				// <negative>
				if (Negative > 0)
					return;
				// </negative>
				// <trivia>
				if (Trivia > 0 && !starved)
					return;
				// </trivia>

				var record = new Record_DotGram { Place = place, Scope = _scope, Made = ++_made, Starved = starved };
				// <quiet>
				record.Quiet = Quiet > 0;
				// </quiet>
				// <noquiet>
				record.Quiet = false;
				// </noquiet>
				// <look>
				if (_looks > 0)
				{
					Add(ref _looked, ref _lookedCount, record);

					return;
				}
				// </look>

				Stand(at, record);
			}

			private void Stand(long at, Record_DotGram record)
			{
				if (at > Furthest)
				{
					Furthest = at;
					Starved  = record.Starved;
					_count   = 0;
				}
				else if (at < Furthest)
					return;
				else
					Starved |= record.Starved;

				Add(ref _records, ref _count, record);
			}

			private static void Add(ref Record_DotGram[] records, ref int count, Record_DotGram record)
			{
				if (count == records.Length)
					global::System.Array.Resize(ref records, count * 2);

				records[count++] = record;
			}

			// <look>
			/// <summary>A positive look begun at <paramref name="at"/>: what is recorded inside it until it ends is said where the outermost began.</summary>
			/// <returns>What <c>Looked</c> is handed where the look ends.</returns>
			public long Look(long at)
			{
				if (_looks++ == 0)
					_lookAt = at;

				return _made;
			}

			/// <summary>A positive look ended: where it held, what it recorded is gone; where the outermost ended, what stands is recorded.</summary>
			public void Looked(long mark, bool held)
			{
				if (held)
				{
					var kept = 0;

					for (var i = 0; i < _lookedCount; i++)
						if (_looked[i].Made <= mark)
							_looked[kept++] = _looked[i];

					_lookedCount = kept;
				}

				if (--_looks > 0)
					return;

				for (var i = 0; i < _lookedCount; i++)
					Stand(_lookAt, _looked[i]);

				_lookedCount = 0;
			}
			// </look>

			/// <summary>A call of a lexeme: the outermost opens its scope.</summary>
			/// <returns>The scope it opened, or 0 where it is inside another and opened none.</returns>
			public int Open()
			{
				if (_scope != 0)
					return 0;

				_scope = ++_opened;

				return _scope;
			}

			/// <summary>
			/// The lexeme of <paramref name="scope"/> matched and ended at <paramref name="end"/>: what it recorded at its end or
			/// before is not said; what it read past its end and gave back stands. Its scope is closed until it is reopened.
			/// </summary>
			public void Matched(int scope, long end)
			{
				if (scope == 0)
					return;

				if (Furthest <= end)
					Drop(_records, ref _count, scope);

				// <look>
				if (_looks > 0 && _lookAt <= end)
					Drop(_looked, ref _lookedCount, scope);
				// </look>

				_scope = 0;
			}

			/// <summary>A reading gone back into the lexeme of <paramref name="scope"/>, which records in its scope again.</summary>
			public void Reopen(int scope)
			{
				if (scope != 0)
					_scope = scope;
			}

			/// <summary>The lexeme of <paramref name="scope"/> refused: its scope is closed.</summary>
			public void Refused(int scope)
			{
				if (scope != 0)
					_scope = 0;
			}

			private static void Drop(Record_DotGram[] records, ref int count, int scope)
			{
				var kept = 0;

				for (var i = 0; i < count; i++)
					if (records[i].Scope != scope || records[i].Quiet)
						records[kept++] = records[i];

				count = kept;
			}

			// <unread>
			/// <summary>Where a call begins: what <c>Unread</c> tells its own records by.</summary>
			public long Mark()
			{
				return _made;
			}

			/// <summary>
			/// A call of a lexeme, or of a rule with its own words, that read nothing, at <paramref name="at"/>: where its records
			/// since <paramref name="mark"/> stand where it began and none further, they are replaced by its place,
			/// <paramref name="place"/>, which names it.
			/// </summary>
			public void Unread(long mark, long at, int place)
			{
				// <look>
				if (_looks > 0)
				{
					Name(ref _looked, ref _lookedCount, mark, place);

					return;
				}
				// </look>

				if (Furthest == at)
					Name(ref _records, ref _count, mark, place);
			}

			private void Name(ref Record_DotGram[] records, ref int count, long mark, int place)
			{
				var kept    = 0;
				var named   = false;
				var starved = false;

				for (var i = 0; i < count; i++)
					if (records[i].Made > mark && !records[i].Quiet)
					{
						named    = true;
						starved |= records[i].Starved;
					}
					else
						records[kept++] = records[i];

				if (!named)
					return;

				count = kept;

				var record = new Record_DotGram { Place = place, Scope = _scope, Made = ++_made, Starved = starved };
				// <quiet>
				record.Quiet = Quiet > 0;
				// </quiet>

				Add(ref records, ref count, record);
			}
			// </unread>

			/// <summary>
			/// What is said at the furthest place, each item once and in order, with a publication's numbers for the places
			/// (<paramref name="numbers"/>, by place) and what each place names and is (<paramref name="items"/>,
			/// <paramref name="kinds"/>): a rule's own words alone; the guards alone, where nothing else stands; otherwise
			/// every item but the guards, by the smallest number that named it, spacing after the rest, the end last.
			/// </summary>
			/// <param name="whole">Whether the one item is the whole answer: a rule's own words.</param>
			/// <param name="guards">Whether every item is a guard that said no.</param>
			public string[] Expected(string[][] items, byte[] kinds, int[] numbers, out bool whole, out bool guards)
			{
				whole  = false;
				guards = false;

				var words  = -1;
				var others = false;

				for (var i = 0; i < _count; i++)
				{
					var place = _records[i].Place;

					if (_records[i].Quiet || items[place].Length == 0)
						continue;

					if ((kinds[place] & Words) != 0)
					{
						if (words < 0 || numbers[place] < numbers[words])
							words = place;
					}
					else if ((kinds[place] & Guard) == 0)
						others = true;
				}

				if (words >= 0)
				{
					whole = true;

					return new[] { items[words][0] };
				}

				guards = !others;

				var said  = new global::System.Collections.Generic.List<string>();
				var keys  = new global::System.Collections.Generic.List<long>();
				var space = new global::System.Collections.Generic.List<bool>();

				for (var i = 0; i < _count; i++)
				{
					var place = _records[i].Place;

					if (_records[i].Quiet || ((kinds[place] & Guard) != 0) == others)
						continue;

					foreach (var item in items[place])
					{
						var at = said.IndexOf(item);

						if (at < 0)
						{
							said.Add(item);
							keys.Add(numbers[place]);
							space.Add((kinds[place] & Spacing) != 0);
						}
						else
						{
							keys[at]   = global::System.Math.Min(keys[at], numbers[place]);
							space[at] &= (kinds[place] & Spacing) != 0;
						}

						if ((kinds[place] & End) != 0)
							keys[said.IndexOf(item)] = long.MaxValue;
					}
				}

				// Guards are said in the order they said no; anything else by its place, spacing after, the end last.
				if (guards)
					return said.ToArray();

				var order = new int[said.Count];

				for (var i = 0; i < order.Length; i++)
				{
					order[i] = i;

					if (space[i] && keys[i] != long.MaxValue)
						keys[i] += 1L << 40;
				}

				global::System.Array.Sort(order, (one, two) => keys[one] != keys[two] ? keys[one].CompareTo(keys[two]) : one.CompareTo(two));

				var ordered = new string[order.Length];

				for (var i = 0; i < order.Length; i++)
					ordered[i] = said[order[i]];

				return ordered;
			}

			/// <summary>
			/// What a refusal of <paramref name="rule"/> says, built from <c>Expected</c>: a rule's own words; the guards that
			/// said no; the items expected; and where nothing is named, more input or no match.
			/// </summary>
			public string Message(string rule, string[][] items, byte[] kinds, int[] numbers)
			{
				bool whole, guards;

				var said = Expected(items, kinds, numbers, out whole, out guards);

				if (whole)
					return said[0];

				if (said.Length == 0)
					return Starved ? "Expected more input." : "Input does not match '" + rule + "'.";

				if (guards)
					return string.Join(" or ", said) + " said no.";

				if (said.Length == 1)
					return "Expected " + said[0] + ".";

				return "Expected " + string.Join(", ", said, 0, said.Length - 1) + " or " + said[said.Length - 1] + ".";
			}
		}
		""";

	static string ProbeRecorder(List<Compiled> machines)
	{
		var readers = machines.FindAll(static one => one.Direct && one.Plan.Sites is not null);

		if (readers.Count == 0)
			return "";

		var facts = readers[0].Machine.RefusalPlaces();
		var sites = readers.SelectMany(static one => one.Plan.Sites!.All()).ToList();

		var look     = sites.Any(static one => one.Node is Node.Lookahead { IsPositive: true });
		var negative = facts.Places.Any(static one => one.Kind == RefusalPlaceKind.Silent) || sites.Any(static one => one.Node is Node.Lookahead { IsPositive: false });
		var trivia   = readers.Any(static one => one.Machine.ProbeHasTrivia);
		var quiet    = facts.BeginNothing.Count > 0;
		var unread   = facts.Places.Any(static one => one.Kind is RefusalPlaceKind.Lexeme or RefusalPlaceKind.Words);

		var text = Region(Region(Region(Region(Region(Region(ProbeRecorderSupport, "look", look), "negative", negative), "trivia", trivia), "quiet", quiet), "noquiet", !quiet), "unread", unread);

		// The tables: items and kinds of the places, the place set of every site, and each publication's walk as the
		// differences of the identities in the order it numbers them.
		var items = new StringBuilder();
		var kinds = new StringBuilder();

		foreach (var place in facts.Places)
		{
			items.Append(string.Join("\u0001", place.Items)).Append('\u0002');
			kinds.Append((char)('A' + (int)place.Kind + (place.Spacing ? 16 : 0)));
		}

		var sets = new StringBuilder();

		foreach (var (_, _, _, site) in sites)
		{
			var places = site.Places ?? [];

			Number(sets, places.Count);

			var last = 0;

			foreach (var one in places)
			{
				Number(sets, Math.Abs(one - last) * 2 + (one < last ? 1 : 0));
				last = one;
			}
		}

		var walks = new StringBuilder();

		foreach (var numbers in facts.Numbers.OrderBy(static one => one.Key.MethodName, StringComparer.Ordinal).Select(static one => one.Value))
		{
			var order = numbers.Select(static (number, id) => (Number: number, ID: id)).Where(static one => one.Number >= 0).OrderBy(static one => one.Number).Select(static one => one.ID).ToList();
			var last  = 0;

			Number(walks, order.Count);

			foreach (var id in order)
			{
				Number(walks, Math.Abs(id - last) * 2 + (id < last ? 1 : 0));
				last = id;
			}
		}

		return text + Lines.Ending +
			"\t\tprivate const string RefusalItems_DotGram = " + Quoted(items.ToString()) + ";" + Lines.Ending + Lines.Ending +
			"\t\tprivate const string RefusalKinds_DotGram = " + Quoted(kinds.ToString()) + ";" + Lines.Ending + Lines.Ending +
			"\t\tprivate const string RefusalSets_DotGram = " + Quoted(sets.ToString()) + ";" + Lines.Ending + Lines.Ending +
			"\t\tprivate const string RefusalWalks_DotGram = " + Quoted(walks.ToString()) + ";" + Lines.Ending;

		// A number as printable characters, five bits a character, the last of a number marked.
		static void Number(StringBuilder into, int value)
		{
			while (value >= 32)
			{
				into.Append((char)('0' + (value & 31)));
				value >>= 5;
			}

			into.Append((char)('P' + value));
		}
	}
}
