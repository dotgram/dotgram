using System;

namespace DotGram.Grammar.Emit;

static partial class CSharpEmitter
{
	/// <summary>
	/// The store of the memo's units on the tape (<c>Machine.MemoUnits.cs</c>): which unit failed at
	/// which token, under which second half of its key, kept only for what failed and only once the
	/// reading is armed.
	/// </summary>
	/// <remarks>
	/// A set of keys in an open table rather than a bit a unit and a token: a grammar has hundreds of
	/// units, a reading that never passes its budget writes none of them, and one that does writes
	/// those that failed. Past <c>UnitsLimit</c> slots it stops remembering and the reading goes on.
	/// </remarks>
	internal const string MemoUnitsSupport = """
			/// <summary>Whether the reading under way remembers where its units fail: it has done the work of its budget (Machine.MemoUnits.cs).</summary>
			internal bool UnitsArmed;

			/// <summary>How many times the reading under way has entered a rule that probes the stack.</summary>
			internal int UnitWork;

			/// <summary>The count of those entries at which the reading is armed, or -1 where it began armed or never is.</summary>
			internal int UnitBudget;

			/// <summary>The units that failed, in an open table: the unit above and the token below, plus one, or zero for an empty slot.</summary>
			long[] _unitKeys = new long[0];

			/// <summary>Beside each, the second half of its key: the token its rule began at, a strength, a ceiling.</summary>
			long[] _unitExtras = new long[0];

			/// <summary>How many slots are written.</summary>
			int _unitCount;

			/// <summary>The most slots the table takes: past half of them nothing more is remembered.</summary>
			const int UnitsLimit = 1 << 22;

			/// <summary>The most slots a tape keeps from one reading to the next.</summary>
			const int UnitsKept = 1 << 16;

			/// <summary>A reading of <paramref name="tokens"/> tokens begun: nothing remembered, nothing counted, armed past <paramref name="scale"/> entries a token, at once where that is 0, never where it is below.</summary>
			internal void UnitsBegin(int tokens, int scale)
			{
				UnitsForget();

				UnitWork   = 0;
				UnitsArmed = scale == 0;
				UnitBudget = scale <= 0 ? -1 : (int)global::System.Math.Min(int.MaxValue, (long)scale * tokens);
			}

			/// <summary>What the reading remembered is let go: a large table with it, a small one cleared.</summary>
			void UnitsForget()
			{
				if (_unitCount == 0)
					return;

				if (_unitKeys.Length > UnitsKept)
				{
					_unitKeys   = new long[0];
					_unitExtras = new long[0];
				}
				else
				{
					global::System.Array.Clear(_unitKeys, 0, _unitKeys.Length);
				}

				_unitCount = 0;
			}

			/// <summary>Whether a unit entered at <paramref name="at"/> under <paramref name="extra"/> has failed there in this reading.</summary>
			internal bool UnitFailed(int unit, int at, long extra)
			{
				if (_unitCount == 0)
					return false;

				var keys = _unitKeys;
				var key  = ((long)unit << 32 | (uint)at) + 1;
				var mask = keys.Length - 1;
				var slot = UnitSlot(key, extra) & mask;

				while (true)
				{
					var found = keys[slot];

					if (found == 0)
						return false;

					if (found == key && _unitExtras[slot] == extra)
						return true;

					slot = (slot + 1) & mask;
				}
			}

			/// <summary>Remembers that a unit entered at <paramref name="at"/> under <paramref name="extra"/> failed there.</summary>
			internal void UnitFail(int unit, int at, long extra)
			{
				if (_unitCount * 2 >= _unitKeys.Length && !UnitsGrow())
					return;

				var keys = _unitKeys;
				var key  = ((long)unit << 32 | (uint)at) + 1;
				var mask = keys.Length - 1;
				var slot = UnitSlot(key, extra) & mask;

				while (true)
				{
					var found = keys[slot];

					if (found == 0)
						break;

					if (found == key && _unitExtras[slot] == extra)
						return;

					slot = (slot + 1) & mask;
				}

				keys[slot]        = key;
				_unitExtras[slot] = extra;
				_unitCount++;
			}

			/// <summary>Where a key begins to be looked for.</summary>
			static int UnitSlot(long key, long extra)
			{
				unchecked
				{
					var mixed = (ulong)(key ^ extra * -7046029254386353131L) * 11400714819323198485UL;

					return (int)(mixed >> 33);
				}
			}

			/// <summary>Twice the room, the keys placed again; false at the limit, where nothing more is remembered.</summary>
			bool UnitsGrow()
			{
				if (_unitKeys.Length >= UnitsLimit)
					return false;

				var keys   = _unitKeys;
				var extras = _unitExtras;
				var size   = keys.Length == 0 ? 256 : keys.Length * 2;

				_unitKeys   = new long[size];
				_unitExtras = new long[size];

				for (var from = 0; from < keys.Length; from++)
				{
					if (keys[from] == 0)
						continue;

					var slot = UnitSlot(keys[from], extras[from]) & (size - 1);

					while (_unitKeys[slot] != 0)
						slot = (slot + 1) & (size - 1);

					_unitKeys[slot]   = keys[from];
					_unitExtras[slot] = extras[from];
				}

				return true;
			}

		""";

	/// <summary>The end of a reading that tells nobody how much work it made.</summary>
	internal const string MemoUnitsEnd = """
			/// <summary>The reading ended: what it remembered is let go, so that a pooled tape holds no table of its size.</summary>
			internal void UnitsEnd(int tokens)
			{
				UnitsForget();
			}
		""";

	/// <summary>The end of a reading in a parser a test measures: the hook is told the entries the reading made and its tokens.</summary>
	internal const string MemoUnitsMeasuredEnd = """
			/// <summary>What a test hangs here is told, at the end of every reading, how many entries it made and of how many tokens.</summary>
			internal static global::System.Action<int, int>? UnitsMeasured;

			/// <summary>The reading ended: what it remembered is let go, and its work told where something asks.</summary>
			internal void UnitsEnd(int tokens)
			{
				UnitsForget();

				UnitsMeasured?.Invoke(UnitWork, tokens);
			}
		""";
}
