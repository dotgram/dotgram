using System;
using System.Linq;

namespace DotGram.Grammar.Emit;

static partial class CSharpEmitter
{
	/// <summary>What the refusals of one reading are kept in, by one rule for every machine and every form (<see cref="RefusalsSupport"/>).</summary>
	internal const string RefusalsType = "Refusals_DotGram";

	/// <summary>
	/// The recorder and the renderer of one rule for what a refusal names, as every machine and every form will keep and
	/// say it: written once, here, for a parser to carry beside the rest of its support.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A record holds the identity of the place that made it (<see cref="Plan.RefusalPlace.ID"/>), a constant of the
	/// grammar, or of a set of such places recorded as one (numbered after the places), and the scope of the lexeme it was made in. One
	/// generated body of a rule serves every publication of its grammar, so no record holds a publication's number for its
	/// place: the renderer is handed the publication's numbers (<see cref="Plan.RefusalPlaces.Numbers"/>) and asks them.
	/// The furthest place a refusal counted at and whether the input ran out there are kept apart from what is said, and
	/// nothing that drops a record moves them.
	/// </para>
	/// <para>
	/// Only the records at the furthest place are kept: a record behind it can never be said, since the place a refusal
	/// is said at only moves forward. The records of an open positive look are kept aside, at the place the look began,
	/// until it is known whether the look held: a look that held wants nothing of the input, and what it recorded neither
	/// places the refusal nor is said. At most <c>Cap</c> records are kept at one place; past it a record is dropped and
	/// the message says there were others. A record equal to the one made just before it, with no call or look begun
	/// between them, is not kept again: nothing could tell the two apart.
	/// </para>
	/// <para>
	/// The rule, in the recorder's terms: a lexeme's outermost call opens a scope (<c>Open</c>); where the lexeme matched
	/// and ended, the scope's records at its end or before it are dropped (<c>Matched</c>), and where a reading goes back
	/// into it the scope is open again (<c>Reopen</c>); a lexeme, or a rule with its own words, that read nothing and whose
	/// insides recorded nothing past where it began is named instead of them (<c>Unread</c>), except that a rule's words
	/// leave the words its insides said at that place standing. Inside a rule that can begin nothing a record places the
	/// refusal and names nothing (<c>Quiet</c>); inside a negative look nothing is recorded (<c>Negative</c>). An item is said once, placed by the smallest number among the
	/// places that named it; spacing after all others, the end of the input last.
	/// </para>
	/// <para>Written to C# 8, the floor every generated parser compiles at.</para>
	/// </remarks>
	internal const string RefusalsSupport = """
		/// <summary>
		/// The refusals of one reading: where the furthest stands, whether the input ran out there, and what was recorded
		/// there, each record by its place, or set of places, and the scope of the lexeme it was made in.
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

			/// <summary>The trivia's: said only where the input ran out.</summary>
			internal const byte Trivia = 16;

			/// <summary>
			/// How many records are kept at one place. A grammar that reaches one place by as many ways as it has of
			/// splitting its input records there once for each, and a record kept for each was gigabytes on forty
			/// characters; past this many the message names what the first ones named and says there were others.
			/// </summary>
			internal const int Cap = 16384;

			/// <summary>Whether a record equal to the one before it, with nothing begun between, is kept once.</summary>
			private const bool Collapsing = true;

			/// <summary>
			/// One record, in 16 bytes: the place, with whether it was quiet and whether the input ran out in its two high bits;
			/// the scope; and when it was made, which stays 64-bit, as a long input would wrap a smaller count.
			/// </summary>
			private struct Record_DotGram
			{
				private const int QuietBit   = 1 << 30;
				private const int StarvedBit = 1 << 31;

				private int _place;

				public int  Scope;
				public long Made;

				public Record_DotGram(int place, int scope, long made, bool quiet, bool starved)
				{
					_place = place | (quiet ? QuietBit : 0) | (starved ? StarvedBit : 0);
					Scope  = scope;
					Made   = made;
				}

				public int Place
				{
					get { return _place & ~(QuietBit | StarvedBit); }
				}

				public bool Quiet
				{
					get { return (_place & QuietBit) != 0; }
				}

				public bool Starved
				{
					get { return (_place & StarvedBit) != 0; }
				}

				/// <summary>The input ran out where the record was said again, too.</summary>
				public void Starve(bool starved)
				{
					if (starved)
						_place |= StarvedBit;
				}
			}

			/// <summary>The furthest place a refusal counted at, or -1 where none did.</summary>
			public long Furthest = -1;

			/// <summary>Whether a refusal counted at the furthest place was where the input ran out.</summary>
			public bool Starved;

			// A grammar with no call of a rule that can begin nothing, or no negative look, writes neither count; the
			// publication is written by the tables, which a test of the recorder alone does not compile.
			#pragma warning disable 0649

			/// <summary>Inside a rule that can begin nothing, how deep: a record places the refusal and names nothing.</summary>
			public int Quiet;

			/// <summary>Inside a negative look, how deep: nothing is recorded.</summary>
			public int Negative;

			/// <summary>The number the tables know the publication read by, whose walk numbers its places.</summary>
			public int Publication;

			#pragma warning restore 0649

			/// <summary>Whether a record at the furthest place was dropped past the cap.</summary>
			public bool Cut;

			/// <summary>What each place is (<c>Words</c> above all), by place; null where the reading's places are not told.</summary>
			private readonly byte[]? _kinds;

			/// <summary>The places of each set a record may stand for, by set; null where none is.</summary>
			private readonly int[][]? _sets;

			private Record_DotGram[]? _records;
			private int _count;

			// <looked>
			private Record_DotGram[]? _looked;
			private int _lookedCount;
			private int _looks;
			private long _lookAt;
			// </looked>

			/// <summary>
			/// Where a record outside a look is kept from: the furthest place, or where the reading is known to get at least,
			/// whichever is further. A record behind it is never said.
			/// </summary>
			private long _kept = -1;
			// <counted>

			#if DOTGRAM_COUNTS

			/// <summary>Where the reading is known to get at least, for a test that checks it gets there.</summary>
			internal long Floor = -1;

			#endif
			// </counted>

			private long _made;
			private long _marked;
			private int _scope;
			// <used Open>
			private int _opened;
			// </used>

			/// <summary>A recorder told what each place is and the places of each set (<c>Unread</c> asks which name words).</summary>
			public Refusals_DotGram(byte[] kinds, int[][]? sets)
			{
				_kinds = kinds;
				_sets  = sets;
			}

			/// <summary>Whether the recorder was told what each place is by <paramref name="kinds"/>: one of these tables'.</summary>
			internal bool Uses(byte[] kinds)
			{
				return ReferenceEquals(_kinds, kinds);
			}

			/// <summary>
			/// The recorder as a new one is, for a reading of the publication numbered <paramref name="publication"/>: every
			/// count and mark back to its start, and what an earlier reading kept inside a look let go. The arrays stay.
			/// </summary>
			/// <param name="floor">
			/// Where the reading is known to get at least: how far the quiet reading before it got, which a reading that records
			/// gets to too. Nothing behind it is recorded, since only the furthest place is said; -1 where nothing is known.
			/// </param>
			internal Refusals_DotGram Reset(int publication, long floor = -1)
			{
				Furthest    = -1;
				_kept       = floor;
				// <counted>
				#if DOTGRAM_COUNTS
				Floor       = floor;
				#endif
				// </counted>
				Starved     = false;
				Cut         = false;
				Quiet       = 0;
				Negative    = 0;
				Publication = publication;
				_count      = 0;
				_made       = 0;
				_marked     = 0;
				_scope      = 0;
				// <used Open>
				_opened     = 0;
				// </used>
				// <looked>
				_lookedCount = 0;
				_looks       = 0;
				_lookAt      = 0;
				// <used KeepLooked(>
				_lookedKept  = null;
				// </used>
				// </looked>

				return this;
			}

			/// <summary>Ready to be kept for a later reading: an array grown past 256 records is let go, so what is kept stays small.</summary>
			internal void Release()
			{
				if (_records != null && _records.Length > 256)
					_records = null;
				// <looked>

				if (_looked != null && _looked.Length > 256)
					_looked = null;
				// </looked>
			}

			/// <summary>A refusal of the place <paramref name="place"/>, or of a set numbered after the places, at <paramref name="at"/>.</summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			public void Record(long at, int place, bool starved = false)
			{
				// A record behind the furthest place, or behind where the reading gets at least, is never said: outside a look
				// it costs a compare and no call. Inside one the look's end places what was recorded.
				if (at >= _kept
					// <looked>
					|| _looks > 0
					// </looked>
					)
					Recorded(at, place, starved);
			}

			private void Recorded(long at, int place, bool starved)
			{
				if (Negative > 0)
					return;

				var quiet = Quiet > 0;
				// <looked>

				if (_looks > 0)
				{
					if (Again(_looked, _lookedCount, place, quiet))
						_looked![_lookedCount - 1].Starve(starved);
					else
						Add(ref _looked, ref _lookedCount, new Record_DotGram(place, _scope, ++_made, quiet, starved));

					return;
				}
				// </looked>

				if (at > Furthest)
				{
					Furthest = at;
					_kept    = at;
					Starved  = starved;
					Cut      = false;
					_count   = 0;
				}
				else if (at < Furthest)
					return;
				else
				{
					Starved |= starved;

					// The record said again keeps that the input ran out, for a call that names what it recorded.
					if (Again(_records, _count, place, quiet))
					{
						_records![_count - 1].Starve(starved);

						return;
					}
				}

				Stand(new Record_DotGram(place, _scope, ++_made, quiet, starved));
			}

			/// <summary>
			/// Whether the last record says what one of <paramref name="place"/> would, with nothing begun since it: the one
			/// said again is not kept twice, and whether the input ran out is kept on the one that stands.
			/// </summary>
			private bool Again(Record_DotGram[]? records, int count, int place, bool quiet)
			{
				if (!Collapsing || count == 0)
					return false;

				var last = records![count - 1];

				return last.Made > _marked && last.Place == place && last.Scope == _scope && last.Quiet == quiet;
			}

			/// <summary>A record at the furthest place, kept while there is room; past it one not a guard takes a guard's.</summary>
			private void Stand(Record_DotGram record)
			{
				if (_count >= Cap)
				{
					if (Guards(record.Place))
						return;

					if (Guards(_records![_count - 1].Place))
						_records[_count - 1] = record;
					else
						Cut = true;

					return;
				}

				Add(ref _records, ref _count, record);
			}

			private bool Guards(int place)
			{
				return _kinds != null && place < _kinds.Length && (_kinds[place] & Guard) != 0;
			}

			private static void Add(ref Record_DotGram[]? records, ref int count, Record_DotGram record)
			{
				if (records == null)
					records = new Record_DotGram[8];
				else if (count == records.Length)
					global::System.Array.Resize(ref records, count * 2);

				records[count++] = record;
			}
			// <looked>

			// <used Look>
			/// <summary>A positive look begun at <paramref name="at"/>: what is recorded inside it until it ends is said where the outermost began.</summary>
			/// <returns>What <c>Looked</c> is handed where the look ends.</returns>
			public long Look(long at)
			{
				if (_looks++ == 0)
					_lookAt = at;

				return _marked = _made;
			}
			// </used>

			// <used Looked>
			/// <summary>A positive look ended: where it held, what it recorded is gone; where the outermost ended, what stands is recorded.</summary>
			public void Looked(long mark, bool held)
			{
				if (held)
				{
					var kept = 0;

					for (var i = 0; i < _lookedCount; i++)
						if (_looked![i].Made <= mark)
							_looked[kept++] = _looked[i];

					_lookedCount = kept;
				}

				if (--_looks > 0)
					return;

				// Placed where the look began, behind where the reading gets at least, nothing would be said.
				for (var i = 0; i < _lookedCount && _lookAt >= _kept; i++)
				{
					var record = _looked![i];

					if (_lookAt > Furthest)
					{
						Furthest = _lookAt;
						_kept    = _lookAt;
						Starved  = record.Starved;
						Cut      = false;
						_count   = 0;
					}
					else if (_lookAt < Furthest)
						continue;
					else
						Starved |= record.Starved;

					Stand(record);
				}

				_lookedCount = 0;
				_marked      = _made;
			}
			// <traced>

			/// <summary>
			/// For a sink: the places of what the outermost look, ending now, recorded and keeps as <c>Looked</c> keeps it, and
			/// where it began; null where a look stays open around it.
			/// </summary>
			public int[]? Standing(long mark, bool held, out long at)
			{
				at = _lookAt;

				if (_looks != 1)
					return null;

				var places = new global::System.Collections.Generic.List<int>();

				for (var i = 0; i < _lookedCount; i++)
					if (!held || _looked![i].Made <= mark)
						places.Add(_looked![i].Place);

				return places.ToArray();
			}
			// </traced>
			// </used>

			// <used MadeSoFar>
			/// <summary>How many records were made so far: a reading that begins notes it, to tell what it recorded since.</summary>
			public long MadeSoFar => _made;
			// </used>

			// <used KeepLooked(>
			/// <summary>
			/// Readings of a rule inside a look the memo answers inside a look, by the memo cell (a success) or the complement
			/// of the look's number (a failure) and the place they began at: what each recorded there, for an answer of the
			/// memo inside a look to record again. Made only by a reading that records.
			/// </summary>
			private global::System.Collections.Generic.Dictionary<long, Record_DotGram[]>? _lookedKept;

			/// <summary>A reading inside a look stored in the memo: what it recorded since <paramref name="made"/> is kept with it.</summary>
			public void KeepLooked(int cell, int at, long made)
			{
				var count = 0;

				for (var i = 0; i < _lookedCount; i++)
					if (_looked![i].Made > made)
						count++;

				var kept = new Record_DotGram[count];

				count = 0;

				for (var i = 0; i < _lookedCount; i++)
					if (_looked![i].Made > made)
						kept[count++] = _looked[i];

				(_lookedKept ??= new global::System.Collections.Generic.Dictionary<long, Record_DotGram[]>())[((long)cell << 32) | (uint)at] = kept;
			}
			// </used>

			// <used HoldsLooked(>
			/// <summary>Whether a reading inside a look stored at the place kept what it recorded (<see cref="KeepLooked"/>).</summary>
			public bool HoldsLooked(int cell, int at)
			{
				return _lookedKept != null && _lookedKept.ContainsKey(((long)cell << 32) | (uint)at);
			}
			// </used>

			// <used ReplayLooked(>
			/// <summary>An answer of the memo inside a look: what the reading it answers with recorded is recorded again, as a reading would.</summary>
			public void ReplayLooked(int cell, int at)
			{
				if (Negative > 0 || _lookedKept == null || !_lookedKept.TryGetValue(((long)cell << 32) | (uint)at, out var kept))
					return;

				foreach (var record in kept)
				{
					var quiet = record.Quiet || Quiet > 0;

					if (Again(_looked, _lookedCount, record.Place, quiet))
						_looked![_lookedCount - 1].Starve(record.Starved);
					else
						Add(ref _looked, ref _lookedCount, new Record_DotGram(record.Place, _scope, ++_made, quiet, record.Starved));
				}
			}
			// </used>
			// </looked>

			// <used Open>
			/// <summary>A call of a lexeme: the outermost opens its scope.</summary>
			/// <returns>The scope it opened, or 0 where it is inside another and opened none.</returns>
			public int Open()
			{
				if (_scope != 0)
					return 0;

				_scope = ++_opened;

				return _scope;
			}
			// </used>

			// <used Matched>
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
				// <looked>

				if (_looks > 0 && _lookAt <= end)
					Drop(_looked, ref _lookedCount, scope);
				// </looked>

				_scope  = 0;
				_marked = _made;
			}
			// </used>

			// <used Reopen>
			/// <summary>A reading gone back into the lexeme of <paramref name="scope"/>, which records in its scope again.</summary>
			public void Reopen(int scope)
			{
				if (scope != 0)
				{
					_scope  = scope;
					_marked = _made;
				}
			}
			// </used>

			// <used Refused>
			/// <summary>The lexeme of <paramref name="scope"/> refused: its scope is closed.</summary>
			public void Refused(int scope)
			{
				if (scope != 0)
				{
					_scope  = 0;
					_marked = _made;
				}
			}
			// </used>

			// <used Drop>
			private static void Drop(Record_DotGram[]? records, ref int count, int scope)
			{
				var kept = 0;

				for (var i = 0; i < count; i++)
					if (records![i].Scope != scope || records[i].Quiet)
						records[kept++] = records[i];

				count = kept;
			}
			// </used>

			// <used Mark>
			/// <summary>Where a call begins: what <c>Unread</c> tells its own records by.</summary>
			public long Mark()
			{
				return _marked = _made;
			}
			// </used>

			// <used Unread>
			/// <summary>
			/// A call of a lexeme, or of a rule with its own words, that read nothing, at <paramref name="at"/>: where its records
			/// since <paramref name="mark"/> stand where it began and none further, they are replaced by its place,
			/// <paramref name="place"/>, which names it. A rule's words name nothing where the call's records name words of
			/// their own: the innermost words said at a place are said.
			/// </summary>
			[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
			public void Unread(long mark, long at, int place)
			{
				// Nothing recorded since the call began: nothing to name.
				if (_made == mark)
					return;
				// <looked>

				if (_looks > 0)
					Name(ref _looked, ref _lookedCount, mark, place);
				else
				// </looked>
				if (Furthest == at)
					Name(ref _records, ref _count, mark, place);
			}
			// </used>

			// <used Name>
			private void Name(ref Record_DotGram[]? records, ref int count, long mark, int place)
			{
				// Records stand in the order they were made, so the call's own are the last.
				var first = count;

				while (first > 0 && records![first - 1].Made > mark)
					first--;

				if (first == count)
					return;

				var words = _kinds != null && (_kinds[place] & Words) != 0;

				if (words)
					for (var i = first; i < count; i++)
						if (!records![i].Quiet && Speaks(records[i].Place))
							return;

				// The call's one record, named where it stands: what the loop below makes of it, without moving anything.
				if (first == count - 1 && !records![first].Quiet)
				{
					records[first] = new Record_DotGram(place, _scope, ++_made, Quiet > 0, records[first].Starved);
					_marked        = _made;

					return;
				}

				var kept    = first;
				var named   = false;
				var starved = false;

				for (var i = first; i < count; i++)
					if (!records![i].Quiet)
					{
						named    = true;
						starved |= records[i].Starved;
					}
					else
						records[kept++] = records[i];

				if (!named)
					return;

				count = kept;

				Add(ref records, ref count, new Record_DotGram(place, _scope, ++_made, Quiet > 0, starved));

				_marked = _made;
			}
			// </used>

			// <used Speaks>
			/// <summary>Whether a record's place, or one of its set, says a rule's own words.</summary>
			private bool Speaks(int place)
			{
				if (place < _kinds!.Length)
					return (_kinds[place] & Words) != 0;

				foreach (var one in _sets![place - _kinds.Length])
					if ((_kinds[one] & Words) != 0)
						return true;

				return false;
			}
			// </used>

			/// <summary>
			/// The places said at the furthest place, each once, sets as they were recorded: what a refusal keeps to be said
			/// later (<c>Said</c>); null where nothing was recorded there.
			/// </summary>
			public int[]? Places()
			{
				if (_count == 0)
					return null;

				var places = new int[_count];
				var kept   = 0;

				for (var i = 0; i < _count; i++)
				{
					if (_records![i].Quiet)
						continue;

					var place = _records[i].Place;
					var seen  = false;

					// Records repeat places only where the reading came back to one by another way: short lists are searched.
					for (var j = 0; j < kept && kept <= 16 && !seen; j++)
						seen = places[j] == place;

					if (!seen)
						places[kept++] = place;
				}

				if (kept == 0)
					return null;

				if (kept < places.Length)
					global::System.Array.Resize(ref places, kept);

				return places;
			}

			// <used Expected(>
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
				return Ordered(Places() ?? new int[0], items, kinds, numbers, _sets, true, out whole, out guards);
			}
			// </used>

			// <counted>

			#if DOTGRAM_COUNTS

			/// <summary>
			/// The items the renderer looked at, summed over every refusal said, for a test that gates its work by counting.
			/// <b>Compiled only under <c>DOTGRAM_COUNTS</c>, which no project defines; it is not a supported setting.</b>
			/// </summary>
			internal static long Rendered_DotGram = 0;

			#endif
			// </counted>

			/// <summary>
			/// What the places <paramref name="places"/> say, in the order a message says it (<c>Expected</c>): each item once,
			/// in one pass over the items however many there are.
			/// </summary>
			internal static string[] Ordered(
				int[] places, string[][] items, byte[] kinds, int[] numbers, int[][]? sets, bool starved, out bool whole, out bool guards)
			{
				whole  = false;
				guards = false;

				var words  = -1;
				var others = false;

				for (var i = 0; i < places.Length; i++)
				{
					var place = places[i];

					if (place < kinds.Length)
						Weigh(place, items, kinds, numbers, starved, ref words, ref others);
					else
						foreach (var one in sets![place - kinds.Length])
							Weigh(one, items, kinds, numbers, starved, ref words, ref others);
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
				var at    = (global::System.Collections.Generic.Dictionary<string, int>?)null;

				for (var i = 0; i < places.Length; i++)
				{
					var place = places[i];

					if (place < kinds.Length)
						Gather(place, items, kinds, numbers, starved, others, said, keys, space, ref at);
					else
						foreach (var one in sets![place - kinds.Length])
							Gather(one, items, kinds, numbers, starved, others, said, keys, space, ref at);
				}

				var ordered = said.ToArray();

				// Guards are said in the order they said no; anything else by its place, spacing after, the end last.
				if (guards)
					return ordered;

				var order = new long[ordered.Length];

				for (var i = 0; i < order.Length; i++)
					order[i] = ((keys[i] == long.MaxValue ? 1L << 41 : space[i] ? keys[i] + (1L << 40) : keys[i]) << 20) + i;

				global::System.Array.Sort(order, ordered);

				return ordered;
			}

			/// <summary>Notes a place's words, kept where they stand first, or that it names something other than a guard.</summary>
			private static void Weigh(int place, string[][] items, byte[] kinds, int[] numbers, bool starved, ref int words, ref bool others)
			{
				if (items[place].Length == 0 || !starved && (kinds[place] & Trivia) != 0)
					return;

				if ((kinds[place] & Words) != 0)
				{
					if (words < 0 || (uint)numbers[place] < (uint)numbers[words])
						words = place;
				}
				else if ((kinds[place] & Guard) == 0)
					others = true;
			}

			/// <summary>Adds what a place names, each item once, keyed by the smallest number that named it.</summary>
			private static void Gather(
				int place, string[][] items, byte[] kinds, int[] numbers, bool starved, bool others,
				global::System.Collections.Generic.List<string> said, global::System.Collections.Generic.List<long> keys,
				global::System.Collections.Generic.List<bool> space, ref global::System.Collections.Generic.Dictionary<string, int>? at)
			{
				if (((kinds[place] & Guard) != 0) == others || !starved && (kinds[place] & Trivia) != 0)
					return;

				var number = (kinds[place] & End) != 0 ? long.MaxValue : (uint)numbers[place];

				foreach (var item in items[place])
				{
					// <counted>
					#if DOTGRAM_COUNTS
					Rendered_DotGram++;

					// A place said with no number of the publication's would be ordered by when it was recorded.
					if (number == (long)uint.MaxValue)
						throw new global::System.InvalidOperationException("A place said by the rule has no number in its publication's walk.");
					#endif
					// </counted>

					var found = -1;

					if (at != null)
					{
						if (!at.TryGetValue(item, out found))
							found = -1;
					}
					else
					{
						for (var i = 0; i < said.Count && found < 0; i++)
							if (string.Equals(said[i], item, global::System.StringComparison.Ordinal))
								found = i;
					}

					if (found < 0)
					{
						if (at != null)
							at[item] = said.Count;

						said.Add(item);
						keys.Add(number);
						space.Add((kinds[place] & Spacing) != 0);

						// Past a few items a search of them costs more than a set of them.
						if (at == null && said.Count > 16)
						{
							at = new global::System.Collections.Generic.Dictionary<string, int>(global::System.StringComparer.Ordinal);

							for (var i = 0; i < said.Count; i++)
								at[said[i]] = i;
						}
					}
					else
					{
						keys[found]   = global::System.Math.Min(keys[found], number);
						space[found] &= (kinds[place] & Spacing) != 0;
					}
				}
			}

			// <used Message>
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
			// </used>
		}
		""";
	/// <summary>
	/// The places of one grammar as a parser keeps them for its refusals (<see cref="RefusalTables"/>): what each names,
	/// what it is, the sets recorded as one, and the walk of every rule's body that numbers them for each publication,
	/// written as literals and read the first time a refusal is recorded or said.
	/// </summary>
	internal const string RefusalTablesSupport = """
		/// <summary>
		/// The places of the grammar a refusal is recorded at, by identity: what each names, what it is, the sets of places
		/// recorded as one, and each publication's number for each place, worked out of a walk of the rules' bodies the
		/// first time a refusal of the publication is said, and kept.
		/// </summary>
		/// <remarks>
		/// Written as literals, each number in a few characters of its own alphabet: the tables are read only where some
		/// reading is refused, and decoded then, once.
		/// </remarks>
		internal sealed class RefusalTables_DotGram
		{
			private readonly global::System.Func<string[]> _pool;
			private readonly string _items;
			private readonly string _kinds;
			private readonly string _sets;
			private readonly string _walks;
			private readonly string _publications;

			private string[][]? _decodedItems;
			private byte[]? _decodedKinds;
			private int[][]? _decodedSets;
			private bool _setsDecoded;
			// A slot for each publication and more: each is three numbers of a character or more in its table.
			private readonly int[]?[] _numbers;

			internal RefusalTables_DotGram(global::System.Func<string[]> pool, string items, string kinds, string sets, string walks, string publications)
			{
				_pool         = pool;
				_items        = items;
				_kinds        = kinds;
				_sets         = sets;
				_walks        = walks;
				_publications = publications;
				_numbers      = new int[publications.Length / 3][];
			}

			/// <summary>One number of a table, read where <paramref name="at"/> stands, which it moves past.</summary>
			private static int Read(string table, ref int at)
			{
				var value = 0;
				var shift = 0;

				while (true)
				{
					var c = table[at++];
					var digit = c <= '-' ? 62 : c <= '9' ? c - '0' : c <= 'Z' ? c - 'A' + 10 : c == '_' ? 63 : c - 'a' + 36;

					value |= (digit & 31) << shift;

					if ((digit & 32) == 0)
						return value;

					shift += 5;
				}
			}

			/// <summary>A difference read back from a number that keeps its sign in its lowest bit.</summary>
			private static int Signed(int value)
			{
				return (value >> 1) ^ -(value & 1);
			}

			/// <summary>What each place names, by place.</summary>
			internal string[][] Items
			{
				get
				{
					var items = global::System.Threading.Volatile.Read(ref _decodedItems);

					if (items != null)
						return items;

					var pool = _pool();
					var at   = 0;
					var made = new string[_kinds.Length][];

					for (var place = 0; place < made.Length; place++)
					{
						var count = Read(_items, ref at);
						var named = count == 0 ? Empty : new string[count];

						for (var i = 0; i < count; i++)
							named[i] = pool[Read(_items, ref at)];

						made[place] = named;
					}

					return global::System.Threading.Interlocked.CompareExchange(ref _decodedItems, made, null) ?? made;
				}
			}

			private static readonly string[] Empty = new string[0];

			/// <summary>What each place is (<c>Refusals_DotGram.Words</c> and the rest), by place.</summary>
			internal byte[] Kinds
			{
				get
				{
					var kinds = global::System.Threading.Volatile.Read(ref _decodedKinds);

					if (kinds != null)
						return kinds;

					var made = new byte[_kinds.Length];

					for (var place = 0; place < made.Length; place++)
					{
						var at = place;

						made[place] = (byte)Read(_kinds, ref at);
					}

					return global::System.Threading.Interlocked.CompareExchange(ref _decodedKinds, made, null) ?? made;
				}
			}

			/// <summary>The places of each set recorded as one, by set; null where the grammar records none.</summary>
			internal int[][]? Sets
			{
				get
				{
					if (global::System.Threading.Volatile.Read(ref _setsDecoded))
						return _decodedSets;

					var made = (int[][]?)null;

					if (_sets.Length > 0)
					{
						var list = new global::System.Collections.Generic.List<int[]>();
						var at   = 0;

						while (at < _sets.Length)
						{
							var count  = Read(_sets, ref at);
							var places = new int[count];
							var last   = 0;

							for (var i = 0; i < count; i++)
								places[i] = last += Signed(Read(_sets, ref at));

							list.Add(places);
						}

						made = list.ToArray();
					}

					global::System.Threading.Interlocked.CompareExchange(ref _decodedSets, made, null);
					global::System.Threading.Volatile.Write(ref _setsDecoded, true);

					return _decodedSets;
				}
			}

			/// <summary>
			/// A recorder of these tables a reading gave back on this thread (<see cref="Return"/>), taken and nulled, so that no
			/// two readings ever hold one: one handed to another thread, or kept by an iterator across a pause, is not here.
			/// </summary>
			[global::System.ThreadStatic]
			private static Refusals_DotGram? _spare;

			/// <summary>
			/// A recorder for one reading of the publication numbered <paramref name="publication"/>, told what each place is:
			/// the one given back on this thread where there is one, as a new one is.
			/// </summary>
			/// <param name="floor">Where the reading is known to get at least (<c>Reset</c>); -1 where nothing is known.</param>
			internal Refusals_DotGram Recorder(int publication, long floor = -1)
			{
				var spare = _spare;

				if (spare == null || !spare.Uses(Kinds))
					return new Refusals_DotGram(Kinds, Sets).Reset(publication, floor);

				_spare = null;

				return spare.Reset(publication, floor);
			}

			/// <summary>
			/// A reading's recorder given back once everything said of it is copied out (<c>Said_DotGram</c>): the next reading on
			/// this thread takes it. A reading that throws gives back nothing, and its recorder is let go.
			/// </summary>
			internal void Return(Refusals_DotGram? refusals)
			{
				if (refusals == null)
					return;

				refusals.Release();
				_spare = refusals;
			}

			// <used Told>
			private string[]?[]? _told;

			/// <summary>
			/// What a trace's sink is told a place, or a set of places, refused (<paramref name="code"/>): the place's own
			/// items, one array a place, or one array a set, and null for a guard, which the sink is told by its own event.
			/// The same arrays the reading's end tells it again where they are said.
			/// </summary>
			internal string[]? Told(int code)
			{
				var kinds = Kinds;

				if (code < kinds.Length)
					return (kinds[code] & Refusals_DotGram.Guard) != 0 ? null : Items[code];

				var told = global::System.Threading.Volatile.Read(ref _told);

				if (told == null)
				{
					var made = new string[]?[Sets!.Length];

					told = global::System.Threading.Interlocked.CompareExchange(ref _told, made, null) ?? made;
				}

				var known = global::System.Threading.Volatile.Read(ref told[code - kinds.Length]);

				if (known != null)
					return known;

				var items = new global::System.Collections.Generic.List<string>();

				foreach (var one in Sets![code - kinds.Length])
					if ((kinds[one] & Refusals_DotGram.Guard) == 0)
						items.AddRange(Items[one]);

				var array = items.ToArray();

				return global::System.Threading.Interlocked.CompareExchange(ref told[code - kinds.Length], array, null) ?? array;
			}

			/// <summary>
			/// What a trace's sink is told a reading's refusal is worded from: the arrays of the places recorded at the furthest
			/// place, as <c>Told</c> gave them, in the order the message says them (words alone where words are said); null where
			/// nothing was recorded there.
			/// </summary>
			internal string[][]? Told(Refusals_DotGram? refusals, long furthest)
			{
				var places = refusals == null || refusals.Furthest != furthest ? null : refusals.Places();

				if (places == null)
					return null;

				var numbers = Numbers(refusals!.Publication);
				var kinds   = Kinds;
				var keys    = new global::System.Collections.Generic.List<long>();
				var arrays  = new global::System.Collections.Generic.List<string[]>();
				var words   = -1L;
				var spoken  = (string[]?)null;

				foreach (var code in places)
				{
					var told = Told(code);

					if (told == null || told.Length == 0)
						continue;

					var key = long.MaxValue;
					var say = false;

					foreach (var one in code < kinds.Length ? new[] { code } : Sets![code - kinds.Length])
					{
						var number = (kinds[one] & Refusals_DotGram.End) != 0 ? long.MaxValue
							: numbers[one] < 0 ? long.MaxValue - 1
							: (kinds[one] & Refusals_DotGram.Spacing) != 0 ? numbers[one] + (1L << 40)
							: numbers[one];

						say |= (kinds[one] & Refusals_DotGram.Words) != 0;

						if (number < key)
							key = number;
					}

					if (say && (spoken == null || key < words))
					{
						words  = key;
						spoken = told;
					}

					keys.Add(key);
					arrays.Add(told);
				}

				if (spoken != null)
					return new[] { spoken };

				if (arrays.Count == 0)
					return null;

				var order = new int[arrays.Count];

				for (var i = 0; i < order.Length; i++)
					order[i] = i;

				global::System.Array.Sort(order, (one, two) => keys[one] != keys[two] ? keys[one].CompareTo(keys[two]) : one.CompareTo(two));

				var ordered = new string[order.Length][];

				for (var i = 0; i < order.Length; i++)
					ordered[i] = arrays[order[i]];

				return ordered;
			}
			// </used>

			/// <summary>
			/// The number of each place in the walk of the publication <paramref name="publication"/>, by place, -1 for a
			/// place it does not reach: its trivia, then its rule's body as written, a called rule's body where the walk first
			/// reaches it; the end of the input wanted after the rule next, and the place of the entry's call of the rule
			/// after every other.
			/// </summary>
			internal int[] Numbers(int publication)
			{
				var known = global::System.Threading.Volatile.Read(ref _numbers[publication]);

				if (known != null)
					return known;

				var made = Walk(publication);

				return global::System.Threading.Interlocked.CompareExchange(ref _numbers[publication], made, null) ?? made;
			}

			/// <summary>The walk that numbers one publication's places, kept on a stack of its own: a walk as deep as the grammar nests.</summary>
			private int[] Walk(int publication)
			{
				var at = 0;

				for (var i = 0; i < publication; i++)
				{
					Read(_publications, ref at);
					Read(_publications, ref at);
					Read(_publications, ref at);
				}

				var trivia = Read(_publications, ref at) - 1;
				var rule   = Read(_publications, ref at);
				var top    = Read(_publications, ref at) - 1;

				// Where each body's walk begins in the table.
				var starts = new global::System.Collections.Generic.List<int>();

				for (var begins = 0; begins < _walks.Length;)
				{
					starts.Add(begins);

					var tokens = Read(_walks, ref begins);

					for (var i = 0; i < tokens; i++)
						if ((Read(_walks, ref begins) & 1) != 0)
							Read(_walks, ref begins);
				}

				var numbers = new int[_kinds.Length];

				for (var i = 0; i < numbers.Length; i++)
					numbers[i] = -1;

				var visited = new bool[starts.Count];
				var stack   = new global::System.Collections.Generic.Stack<int>();
				var number  = 0;

				visited[rule] = true;

				// The rule's body is walked once the trivia's is, with all it reaches: it waits on the stack below it, as the
				// rest of a body waits while the body of a rule it calls is walked. Three numbers a body that waits: where
				// it goes on in the table, how many of its tokens are left, and the place its last token named.
				var from = starts[rule];
				var left = Read(_walks, ref from);
				var last = 0;

				if (trivia >= 0)
				{
					stack.Push(from);
					stack.Push(left);
					stack.Push(0);

					from = starts[trivia];
					left = Read(_walks, ref from);
				}

				while (true)
				{
					if (left == 0)
					{
						if (stack.Count == 0)
							break;

						last = stack.Pop();
						left = stack.Pop();
						from = stack.Pop();

						continue;
					}

					left--;

					var token = Read(_walks, ref from);
					var place = last += Signed(token >> 1);

					if (numbers[place] < 0)
						numbers[place] = number++;

					if ((token & 1) == 0)
						continue;

					var called = Read(_walks, ref from) - 1;

					if (called < 0 || visited[called])
						continue;

					visited[called] = true;
					stack.Push(from);
					stack.Push(left);
					stack.Push(last);

					from = starts[called];
					left = Read(_walks, ref from);
					last = 0;
				}

				numbers[0] = number;

				if (top >= 0)
					numbers[top] = number + 1;

				return numbers;
			}
		}

		/// <summary>
		/// What a refusal keeps to be said later: the places recorded at the furthest place, each once, and the publication
		/// whose numbers order them. What it says is built where it is asked for (<c>Items</c>).
		/// </summary>
		internal sealed class RefusalSaid_DotGram
		{
			private readonly int[] _places;
			private readonly bool _cut;
			private readonly RefusalTables_DotGram _tables;
			private readonly int _publication;
			private readonly bool _starved;

			internal RefusalSaid_DotGram(int[] places, bool cut, RefusalTables_DotGram tables, int publication, bool starved)
			{
				_places      = places;
				_cut         = cut;
				_tables      = tables;
				_publication = publication;
				_starved     = starved;
			}

			/// <summary>
			/// What was wanted, in the order a message says it, marked as the match's sets are: a rule's own words alone,
			/// guards marked, and the mark of a cut list last where records were dropped past the cap.
			/// </summary>
			internal string[] Items()
			{
				bool whole, guards;

				var said = Refusals_DotGram.Ordered(_places, _tables.Items, _tables.Kinds, _tables.Numbers(_publication), _tables.Sets, _starved, out whole, out guards);

				if (!_cut || whole)
					return said;

				var cut = new string[said.Length + 1];

				said.CopyTo(cut, 0);
				cut[said.Length] = "\u0001";

				return cut;
			}

			/// <summary>What a reading's recorder keeps to be said, or null where nothing stands at the furthest place it reached.</summary>
			internal static RefusalSaid_DotGram? Of(Refusals_DotGram? refusals, long furthest, RefusalTables_DotGram tables, int publication, bool starved)
			{
				// <counted>
				#if DOTGRAM_COUNTS
				// What is recorded behind the floor is dropped: a reading that got less far than it would say too little.
				if (refusals != null && refusals.Floor > furthest)
					throw new global::System.InvalidOperationException("A reading that records got less far than the quiet reading before it.");
				#endif
				// </counted>

				if (refusals == null || refusals.Furthest != furthest)
					return null;

				var places = refusals.Places();

				return places == null ? null : new RefusalSaid_DotGram(places, refusals.Cut, tables, publication, starved);
			}
		}
		""";
	/// <summary>
	/// What a reader that says refusals by the rule calls (<see cref="Machine.SaysByRule"/>): a refusal of a place told the
	/// recorder the reading carries and how far it got told the failure, as a set's refusal is; what a call of a lexeme,
	/// of a rule with words or of a rule that begins nothing tells it around the call; and what a look tells it.
	/// </summary>
	internal const string RefusalCallsSupport = """
		/// <summary>
		/// A refusal at <paramref name="at"/> of the place, or set of places, <paramref name="said"/> (-1 for none): the
		/// furthest the reading got moves as a set's refusal moves it, and the recorder of a reading that records is told
		/// the place. Inside a look the recorder is told it, and the failure only how far the look got.
		/// </summary>
		static void RefuseAt_DotGram(ref Failure failure, int at, int said)
		{
			if (failure.Looking > 0)
			{
				// <looked>
				if (at >= failure.Looked)
					failure.Looked = at + 1;
				// </looked>
			}
			else
			{
				if (at > failure.Position)
					failure.Position = at;
				// <traced>

				// The sink is told what the place says, the array the reading's end tells it again where it is said; a place
				// that names nothing, as a refusal that named nothing.
				if (said >= 0 && failure.Trace != null)
				{
					var told = RefusalPlaces_DotGram.Tables.Told(said);

					failure.Trace.Refused(at, told != null && told.Length > 0 ? told : null);
				}
				// </traced>
			}

			if (said >= 0 && failure.Refusals != null)
				failure.Refusals.Record(at, said);
		}
		// <furthest>

		// <used RefusedAt_DotGram>
		/// <summary>
		/// <c>RefuseAt_DotGram</c> as the reading sees it: where it is quiet, only how far it got, for the reading that
		/// records after it to try the turns behind shut doors from (<c>Failure.Doors</c>).
		/// </summary>
		[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
		static void RefusedAt_DotGram(ref Failure failure, int at, int said)
		{
			if (!failure.Quiet)
				RefuseAt_DotGram(ref failure, at, said);
			else if (failure.Looking == 0 && at > failure.Position)
				failure.Position = at;
		}
		// </used>
		// </furthest>

		// <used Stop_DotGram>
		/// <summary>
		/// Where a repetition stopped below its most turns without trying the next, because what stands at
		/// <paramref name="at"/> cannot begin one: the recorder is told what the turn would have recorded there,
		/// <paramref name="said"/>. How far the reading got is not moved: what follows the repetition is tried there.
		/// </summary>
		static void Stop_DotGram(ref Failure failure, int at, int said)
		{
			if (said >= 0 && failure.Refusals != null)
				failure.Refusals.Record(at, said);
			// <traced>

			if (said >= 0 && failure.Looking == 0)
				failure.Trace?.Refused(at, RefusalPlaces_DotGram.Tables.Told(said));
			// </traced>
		}
		// </used>

		// <used Enter_DotGram>
		/// <summary>
		/// Where a call is made that the recorder is told of: a lexeme's outermost call opens its scope
		/// (<paramref name="opens"/>), and a call of a rule that can begin nothing makes what it records name nothing
		/// (<paramref name="quiet"/>). Answers where the call began among the records, for <c>Left_DotGram</c>.
		/// </summary>
		static long Enter_DotGram(ref Failure failure, bool opens, bool quiet, out int scope)
		{
			var refusals = failure.Refusals;

			if (refusals == null)
			{
				scope = 0;

				return 0;
			}

			scope = opens ? refusals.Open() : 0;

			if (quiet)
				refusals.Quiet++;

			return refusals.Mark();
		}
		// </used>

		// <used Left_DotGram>
		/// <summary>
		/// Where the call <c>Enter_DotGram</c> was told of answered <paramref name="end"/>: a lexeme that matched drops
		/// what it recorded at its end and before it; one that refused closes its scope; and a call that read nothing, its
		/// insides having recorded nothing further than <paramref name="at"/>, is named by <paramref name="place"/>
		/// instead of them (-1 where it is not named).
		/// </summary>
		static void Left_DotGram(ref Failure failure, int scope, long mark, int at, int end, int place, bool quiet)
		{
			var refusals = failure.Refusals;

			if (refusals == null)
				return;

			if (quiet)
				refusals.Quiet--;

			// A call that opened no scope has none to close: where the call site says so, nothing is called.
			if (end >= 0)
			{
				if (scope != 0)
					refusals.Matched(scope, end);

				return;
			}

			if (scope != 0)
				refusals.Refused(scope);

			if (place >= 0)
			{
				refusals.Unread(mark, at, place);
				// <traced>

				// The sink is told the call named where it stood, as the refusal of a place: what the reading's end says.
				if (failure.Trace != null && refusals.Furthest == at)
					failure.Trace.Refused(at, RefusalPlaces_DotGram.Tables.Told(place));
				// </traced>
			}
		}
		// </used>

		// <used Called_DotGram>
		/// <summary>
		/// <c>Enter_DotGram</c> and <c>Left_DotGram</c> around a call written as one expression: <paramref name="mark"/> and
		/// <paramref name="scope"/> are what the first answered, read before the call, whose answer <paramref name="end"/> is.
		/// </summary>
		static int Called_DotGram(ref Failure failure, long mark, int scope, int at, int end, int place, bool quiet)
		{
			Left_DotGram(ref failure, scope, mark, at, end, place, quiet);

			return end;
		}
		// </used>

		// <used Look_DotGram>
		/// <summary>A look begun at <paramref name="at"/>: what a positive one records is said where it began, and a negative one records nothing.</summary>
		static long Look_DotGram(ref Failure failure, int at, bool positive)
		{
			var refusals = failure.Refusals;

			if (refusals == null)
				return 0;
			// <looked>

			if (positive)
				return refusals.Look(at);
			// </looked>

			refusals.Negative++;

			return 0;
		}
		// </used>

		// <used Looked_DotGram>
		/// <summary>The look <c>Look_DotGram</c> was told of ended, and saw what it looked for where <paramref name="seen"/> is set.</summary>
		static void Looked_DotGram(ref Failure failure, long mark, bool positive, bool seen)
		{
			var refusals = failure.Refusals;

			if (refusals == null)
				return;

			// <looked>
			if (positive)
			{
				// <traced>
				// What stands where the look began is told the sink, as a refusal outside a look is.
				if (failure.Trace != null && refusals.Standing(mark, seen, out var at) is { } standing)
					foreach (var place in standing)
						failure.Trace.Refused((int)at, RefusalPlaces_DotGram.Tables.Told(place));

				// </traced>
				refusals.Looked(mark, seen);
			}
			else
			// </looked>
				refusals.Negative--;
		}
		// </used>

		/// <summary>
		/// What a refusal of the publication numbered <paramref name="publication"/> keeps to be said: what the recorder
		/// holds at the furthest place, said where the message is asked for; null where it holds nothing there.
		/// </summary>
		static global::System.Func<string[]>? Said_DotGram(Refusals_DotGram? refusals, int furthest, int publication, bool starved)
		{
			var said = RefusalSaid_DotGram.Of(refusals, furthest, RefusalPlaces_DotGram.Tables, publication, starved);

			// What the recorder holds is copied out, and the reading is over: the next one on the thread takes the recorder.
			RefusalPlaces_DotGram.Tables.Return(refusals);

			return said == null ? null : new global::System.Func<string[]>(said.Items);
		}
		""";

	/// <summary>The field of the failure a reader that says refusals by the rule carries its recorder in.</summary>
	const string RefusalsField = """
			/// <summary>What the reading that records has recorded, by place; null in a quiet reading.</summary>
			public Refusals_DotGram? Refusals;

		""";

	/// <summary>The failure, with the recorder's field where a reader of the class says refusals by the rule.</summary>
	static string Recorded(bool byRule, string failure)
	{
		if (!byRule)
			return failure;

		var ending = failure.Contains("\r\n") ? "\r\n" : "\n";
		var at     = failure.IndexOf("\tpublic int Position;" + ending, StringComparison.Ordinal);

		if (at < 0)
			throw new InvalidOperationException("The failure has no position to put the recorder beside.");

		at += ("\tpublic int Position;" + ending).Length;

		failure = failure.Substring(0, at) + ending + Lines.Normalize(RefusalsField).Replace("\n", ending).TrimEnd() + ending + failure.Substring(at);

		// The sets of old are still read where a reading is put back as it was, and written only by a machine that
		// does not record: where every reader records, nothing assigns them.
		foreach (var field in new[] { "public string[]? Expected;", "public global::System.Collections.Generic.List<string[]>? ExpectedMore;" })
		{
			var line = failure.IndexOf(field, StringComparison.Ordinal);

			if (line < 0)
				continue;

			var begins = failure.LastIndexOf('\n', line) + 1;
			var indent = failure.Substring(begins, line - begins);
			var ends   = line + field.Length + ending.Length;

			failure = failure.Substring(0, begins) +
				indent + "#pragma warning disable 0649 // assigned only by a machine that does not record" + ending +
				failure.Substring(begins, ends - begins) +
				indent + "#pragma warning restore 0649" + ending +
				failure.Substring(ends);
		}

		return failure;
	}

	/// <summary>
	/// The match of a reader that says refusals by the rule: it keeps what said the refusal, built where the message is
	/// asked for, in the field of the sets of old, which a reader of another machine of the class hands it instead.
	/// </summary>
	static string MatchStructSaid(string match)
	{
		// The match is one of a few texts, written for every host: the patched one is kept beside the last asked.
		var last = System.Threading.Volatile.Read(ref MatchSaid);

		if (last is not null && string.Equals(last.Match, match, StringComparison.Ordinal))
			return last.Said;

		var said = MatchStructPatched(match);

		System.Threading.Volatile.Write(ref MatchSaid, new PatchedMatch(match, said));

		return said;
	}

	/// <summary>A match as written and as patched (<see cref="MatchStructSaid"/>).</summary>
	sealed record PatchedMatch(string Match, string Said);

	static PatchedMatch? MatchSaid;

	static string MatchStructPatched(string match)
	{
		var ending = match.Contains("\r\n") ? "\r\n" : "\n";
		var text   = match.Replace("\r\n", "\n");

		// What says the refusal by the rule is kept in the field of the sets of old, which holds one or the other: a match
		// is returned, and boxed where it is kept as an object, so it stays the size it was.
		text = Patched(text,
			"\t/// <summary>What would have fit at the furthest position, or null.</summary>\n\tprivate readonly string[]? _expected;\n",
			"\t/// <summary>\n" +
			"\t/// What would have fit at the furthest position, or null; where the reader said the refusal by the rule, what says it\n" +
			"\t/// (a <c>Func&lt;string[]&gt;</c>), built where <c>Error</c> asks.\n" +
			"\t/// </summary>\n" +
			"\tprivate readonly object? _expected;\n");
		text = Patched(text,
			"\tprivate readonly string? _otherwise;\n",
			"\tprivate readonly string? _otherwise;\n\n" +
			"\tprivate Match(Outcome outcome, long position, string otherwise, global::System.Func<string[]>? said)\n" +
			"\t{\n" +
			"\t\tthis       = default(Match<T>);\n" +
			"\t\tOutcome    = outcome;\n" +
			"\t\tValue      = default!;\n" +
			"\t\tPosition   = position;\n" +
			"\t\t_otherwise = otherwise;\n" +
			"\t\t_expected  = said;\n" +
			"\t}\n");
		text = Patched(text,
			"\t\t\tvar expected = _expected;\n",
			"\t\t\tvar expected = _expected is global::System.Func<string[]> said ? said() : (string[]?)_expected;\n");
		text = Patched(text,
			"\t\treturn Match<TOther>.Failed(Outcome, _otherwise ?? otherwise, position, _expected, _tied);\n",
			"\t\tif (_expected is global::System.Func<string[]> said)\n" +
			"\t\t\treturn Match<TOther>.Failed(Outcome, _otherwise ?? otherwise, position, said);\n\n" +
			"\t\treturn Match<TOther>.Failed(Outcome, _otherwise ?? otherwise, position, (string[]?)_expected, _tied);\n");
		text = Patched(text,
			"\tinternal static Match<T> Failed(\n",
			"\tinternal static Match<T> Failed(Outcome outcome, string otherwise, long position, global::System.Func<string[]>? said)\n" +
			"\t{\n" +
			"\t\treturn new Match<T>(outcome, position, otherwise, said);\n" +
			"\t}\n\n" +
			"\tinternal static Match<T> Failed(\n");
		text = Patched(text,
			"\tprivate readonly string _otherwise;\n\n\tprivate readonly string[]? _expected;\n",
			"\tprivate readonly string _otherwise;\n\n" +
			"\t/// <summary>What would have fit, or what says the refusal by the rule: what the match held in its field of the same name.</summary>\n" +
			"\tprivate readonly object? _expected;\n");
		text = Patched(text,
			"\tinternal Refusal_DotGram(string said, string[]? expected, string[][]? tied)\n",
			"\tinternal Refusal_DotGram(string said, object? expected, string[][]? tied)\n");
		text = Patched(text,
			"\t\t\treturn Match<object?>.Failed(Outcome.NoMatch, _otherwise, 0, _expected, _tied).Error!;\n",
			"\t\t\treturn _expected is global::System.Func<string[]> said\n" +
			"\t\t\t\t? Match<object?>.Failed(Outcome.NoMatch, _otherwise, 0, said).Error!\n" +
			"\t\t\t\t: Match<object?>.Failed(Outcome.NoMatch, _otherwise, 0, (string[]?)_expected, _tied).Error!;\n");

		return text.Replace("\n", ending);

		static string Patched(string text, string from, string to)
		{
			var at = text.IndexOf(from, StringComparison.Ordinal);

			if (at < 0 || text.IndexOf(from, at + 1, StringComparison.Ordinal) >= 0)
				throw new InvalidOperationException($"The match is not written as its refusals by the rule expect: {from.Trim()}");

			return text.Substring(0, at) + to + text.Substring(at + from.Length);
		}
	}

	/// <summary>
	/// The recorder, the tables and what a reader calls, for a class whose readers say refusals by the rule, with the
	/// places of its grammar (<paramref name="said"/>) and how an item is said (<paramref name="item"/>).
	/// </summary>
	/// <param name="looked">Whether some reader reads a positive look, and so keeps how far one got (<c>Failure.Looked</c>).</param>
	/// <param name="furthest">Whether some reader reads quietly first and keeps how far it got (<c>RefusedAt_DotGram</c>).</param>
	/// <param name="traced">Whether the build traces, and so tells its sink what each place refused.</param>
	/// <param name="counted">Whether the build counts the renderer's work for a test (<c>DOTGRAM_COUNTS</c>).</param>
	static string RefusalsOf(SaidTables said, Func<string, string> item, bool looked, bool furthest, bool traced, bool counted)
	{
		var kind    = (looked ? 1 : 0) | (furthest ? 2 : 0) | (traced ? 4 : 0) | (counted ? 8 : 0);
		var support = System.Threading.Volatile.Read(ref RefusalsWritten[kind]);

		// The support is the same text for the same switches, and a build writes it for every host of the class.
		if (support is null)
		{
			support =
				Region(Region(Region(Probed(Lines.Normalize(RefusalsSupport)), "looked", looked), "counted", counted), "traced", traced) + Lines.Ending + Lines.Ending +
				Region(Lines.Normalize(RefusalTablesSupport), "counted", counted) + Lines.Ending + Lines.Ending +
				Region(Region(Region(Lines.Normalize(RefusalCallsSupport), "looked", looked), "furthest", furthest), "traced", traced) + Lines.Ending + Lines.Ending;

			System.Threading.Volatile.Write(ref RefusalsWritten[kind], support);
		}

		return support + said.Render(item);
	}

	/// <summary>The support <see cref="RefusalsOf"/> writes, by its switches, once each.</summary>
	static readonly string?[] RefusalsWritten = new string?[16];

	/// <summary>The recorder's support as the message probe asks for it (<see cref="MessageProbe"/>), line by line.</summary>
	static string Probed(string support)
	{
		var ending = Lines.Ending;
		var lines  = new System.Collections.Generic.List<string>(support.Split(new[] { ending }, StringSplitOptions.None));

		if (MessageProbe.Rule1 != 0)
		{
			var spoke  = lines.FindIndex(static line => line.Contains("if (!records![i].Quiet && Speaks(records[i].Place))", StringComparison.Ordinal));
			var indent = lines[spoke - 2].Substring(0, lines[spoke - 2].Length - lines[spoke - 2].TrimStart().Length);

			if (!lines[spoke - 2].TrimStart().StartsWith("if (words)", StringComparison.Ordinal))
				throw new InvalidOperationException("the probe's text is not in the support.");

			lines.RemoveRange(spoke - 2, 4);

			if (MessageProbe.Rule1 == 2)
				lines.InsertRange(spoke - 2, new[]
				{
					"if (words)", "{", "\tvar counted = 0;", "\tvar spoken  = 0;", "",
					"\tfor (var i = first; i < count; i++)", "\t\tif (!records![i].Quiet && Counts(records[i].Place))", "\t\t{",
					"\t\t\tcounted++;", "", "\t\t\tif (Wholly(records[i].Place))", "\t\t\t\tspoken++;", "\t\t}", "",
					"\tif (counted > 0 && spoken == counted)", "\t\treturn;", "}",
				}.Select(line => line.Length == 0 ? "" : indent + line).ToList());
			else
				lines.RemoveAt(spoke - 2);

			var speaks = lines.FindIndex(static line => line.TrimStart() == "// <used Speaks>");
			var at     = lines[speaks].Substring(0, lines[speaks].Length - lines[speaks].TrimStart().Length);

			lines.InsertRange(speaks, new[]
			{
				"/// <summary>Whether a record counts against a rule's words standing for its insides: not a guard's alone.</summary>",
				"private bool Counts(int place)", "{", "\tif (place < _kinds!.Length)", "\t\treturn (_kinds[place] & Guard) == 0;", "",
				"\tforeach (var one in _sets![place - _kinds.Length])", "\t\tif ((_kinds[one] & Guard) == 0)", "\t\t\treturn true;", "",
				"\treturn false;", "}", "",
				"/// <summary>Whether everything a record's place, or its set, names but its guards is a rule's own words.</summary>",
				"private bool Wholly(int place)", "{", "\tif (place < _kinds!.Length)", "\t\treturn (_kinds[place] & Words) != 0;", "",
				"\tforeach (var one in _sets![place - _kinds.Length])", "\t\tif ((_kinds[one] & (Guard | Words)) == 0)", "\t\t\treturn false;", "",
				"\treturn true;", "}", "",
			}.Select(line => line.Length == 0 ? "" : at + line));
		}

		if (MessageProbe.List)
		{
			var said   = lines.FindIndex(static line => line.TrimStart() == "return new[] { items[words][0] };");
			var indent = lines[said].Substring(0, lines[said].Length - lines[said].TrimStart().Length);

			lines.InsertRange(said, new[]
			{
				"// The probe's mark: words said beside other items, where the list would be said instead.",
				"var plain = false;", "",
				"for (var i = 0; i < places.Length && !plain; i++)", "\tif (places[i] < kinds.Length)", "\t\tplain = Plain(places[i], items, kinds, starved);",
				"\telse", "\t\tforeach (var one in sets![places[i] - kinds.Length])", "\t\t\tplain |= Plain(one, items, kinds, starved);", "",
				"if (plain)", "\treturn new[] { \"\\u0003\" };", "",
			}.Select(line => line.Length == 0 ? "" : indent + line));

			var weigh = lines.FindIndex(static line => line.TrimStart().StartsWith("/// <summary>Notes a place's words", StringComparison.Ordinal));
			var at    = lines[weigh].Substring(0, lines[weigh].Length - lines[weigh].TrimStart().Length);

			lines.InsertRange(weigh, new[]
			{
				"/// <summary>Whether a place names something a list says: not words, a guard, spacing or the trivia's.</summary>",
				"private static bool Plain(int place, string[][] items, byte[] kinds, bool starved)", "{",
				"\treturn items[place].Length > 0 && (kinds[place] & (Words | Guard | Spacing | Trivia)) == 0;", "}", "",
			}.Select(line => line.Length == 0 ? "" : at + line));
		}

		if (MessageProbe.Tie)
		{
			var said   = lines.FindIndex(static line => line.TrimStart() == "return new[] { items[words][0] };");
			var indent = lines[said].Substring(0, lines[said].Length - lines[said].TrimStart().Length);

			lines.InsertRange(said, new[]
			{
				"// The probe's mark: more than one rule's words at the place, the one said by place number.",
				"var spoken = new System.Collections.Generic.List<string>();", "",
				"for (var i = 0; i < places.Length; i++)", "\tif (places[i] < kinds.Length)", "\t{", "\t\tif ((kinds[places[i]] & Words) != 0 && items[places[i]].Length > 0 && !spoken.Contains(items[places[i]][0]))", "\t\t\tspoken.Add(items[places[i]][0]);", "\t}",
				"\telse", "\t\tforeach (var one in sets![places[i] - kinds.Length])", "\t\t\tif ((kinds[one] & Words) != 0 && items[one].Length > 0 && !spoken.Contains(items[one][0]))", "\t\t\t\tspoken.Add(items[one][0]);", "",
				"if (spoken.Count > 1)", "\treturn new[] { \"\\u0004\" + string.Join(\" / \", spoken) + \"\\u0004\" + items[words][0] };", "",
			}.Select(line => line.Length == 0 ? "" : indent + line));
		}

		return string.Join(ending, lines);
	}
}
