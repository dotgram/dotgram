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
	/// A set of keys rather than a bit a unit and a token: a grammar has hundreds of units, a reading
	/// that never passes its budget writes none of them, and one that does writes those that failed.
	/// The framework's set and not a table of its own, since it is asked only once a reading is armed
	/// and its text is written into every parser that has a unit. Past its limit it stops remembering
	/// and the reading goes on.
	/// </remarks>
	internal const string MemoUnitsSupport = """
			/// <summary>The units that failed in the reading under way, once it is armed: the unit, its token, and the second half of its key (Machine.MemoUnits.cs). Three fields, so that the set hashes them apart, where a unit packed above its token into one long folds the two together.</summary>
			global::System.Collections.Generic.HashSet<(int, int, long)>? _units;

			/// <summary>The entries of rules that probe the stack the reading under way began with before it is armed.</summary>
			long _unitCredit;

			/// <summary>A reading of <paramref name="tokens"/> tokens begun: nothing remembered, and the entries it may make before it is armed, past <paramref name="scale"/> a token; at once where that is 0, never where it is below.</summary>
			internal long UnitsBegin(int tokens, int scale)
			{
				UnitsForget();

				_unitCredit = scale < 0 ? long.MaxValue : scale == 0 ? -1 : (long)scale * tokens;

				return _unitCredit;
			}

			/// <summary>What the reading remembered is let go: a large set with it, a small one emptied.</summary>
			void UnitsForget()
			{
				if (_units != null && _units.Count > 32768)
					_units = null;
				else
					_units?.Clear();
			}

			/// <summary>Whether a unit entered at <paramref name="at"/> under <paramref name="extra"/> has failed there in this reading.</summary>
			internal bool UnitFailed(int unit, int at, long extra)
			{
				return _units != null && _units.Contains((unit, at, extra));
			}

			/// <summary>Remembers that a unit entered at <paramref name="at"/> under <paramref name="extra"/> failed there; past two million of them nothing more is remembered, and the reading goes on.</summary>
			internal void UnitFail(int unit, int at, long extra)
			{
				if (_units == null)
					_units = new global::System.Collections.Generic.HashSet<(int, int, long)>();

				if (_units.Count < 2097152)
					_units.Add((unit, at, extra));
			}

		""";

	/// <summary>
	/// The store where a reader remembers under its context's version (Machine.Memo.cs, "Under a version"): what a
	/// unit was entered under is a fourth part of its key, so that what failed under one version answers nothing
	/// under another.
	/// </summary>
	internal static string MemoUnitsStamped => MemoUnitsSupport
		.Replace("(int, int, long)", "(int, int, long, int)")
		.Replace("long extra)", "long extra, int stamp)")
		.Replace("(unit, at, extra)", "(unit, at, extra, stamp)")
		.Replace("the unit, its token, and the second half of its key", "the unit, its token, the second half of its key, and what it was entered under");

	/// <summary>The end of a reading that tells nobody how much work it made.</summary>
	internal const string MemoUnitsEnd = """
			/// <summary>The reading ended: what it remembered is let go, so that a pooled tape holds no table of its size.</summary>
			internal void UnitsEnd(int tokens, long credit)
			{
				UnitsForget();
			}
		""";

	/// <summary>The end of a reading in a parser a test measures: the hook is told the entries the reading made and its tokens.</summary>
	internal const string MemoUnitsMeasuredEnd = """
			/// <summary>What a test hangs here is told, at the end of every reading, how many entries it made and of how many tokens.</summary>
			internal static global::System.Action<int, int>? UnitsMeasured;

			/// <summary>The reading ended: what it remembered is let go, and its work told where something asks.</summary>
			internal void UnitsEnd(int tokens, long credit)
			{
				UnitsForget();

				UnitsMeasured?.Invoke((int)global::System.Math.Min(int.MaxValue, _unitCredit - credit), tokens);
			}
		""";
}
