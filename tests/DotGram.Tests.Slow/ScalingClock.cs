using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace DotGram.Tests;

/// <summary>
/// How the scaling classes read a ratio of two timings so that one scheduler hiccup cannot decide it.
/// </summary>
/// <remarks>
/// A row used to be the best of seven runs of a few milliseconds each at either size, the small size
/// timed completely before the large one: a pause of a millisecond or two on a loaded machine moved
/// the exponent by a quarter, and a pause that outlasted all seven runs of one size decided the row.
/// Here every timing covers at least <see cref="FloorMilliseconds"/> of work (a short read is
/// repeated inside the clock), the two sizes are timed in alternating rounds so that a slow stretch
/// of the machine falls on both, the least of the rounds is kept for each, and a ratio over its bound
/// is measured again, up to <see cref="Attempts"/> times, the least ratio counting: a defect that
/// makes a read quadratic shows in every attempt, a pause in one at most. Every timing is on
/// <see cref="OwnClock"/>, without the collections and the wait for a processor that fell in it: in a
/// full run beside other test classes those took seconds out of single readings, longer than all the
/// rounds of an attempt.
/// </remarks>
static class ScalingClock
{
	/// <summary>How many times a ratio over its bound is measured before it is believed.</summary>
	public const int Attempts = 3;

	/// <summary>The least work, in milliseconds, one timing covers.</summary>
	const double FloorMilliseconds = 25;

	const int Rounds = 11;

	/// <summary>Rounds always taken, however slow the reads: three are enough to tell a square from a pause.</summary>
	const int LeastRounds = 3;

	/// <summary>
	/// Past this many seconds of rounds in one attempt no more are started once <see cref="LeastRounds"/>
	/// are in, so that a read that has gone quadratic fails in minutes and not in hours.
	/// </summary>
	const double BudgetSeconds = 5;

	/// <summary>What <see cref="Settle"/> found.</summary>
	public sealed class Reading
	{
		public Reading(double ratio, double shorter, double longer, bool within, List<double> attempts)
		{
			Ratio    = ratio;
			Shorter  = shorter;
			Longer   = longer;
			Within   = within;
			Readings = string.Join(", ", attempts.Select(static one => one.ToString("F1")));
		}

		/// <summary>The least ratio of the large size's time to the small one's over the attempts.</summary>
		public double Ratio { get; }

		/// <summary>The small size's time, in microseconds, in the attempt that gave <see cref="Ratio"/>.</summary>
		public double Shorter { get; }

		/// <summary>The large size's time, in microseconds, in the attempt that gave <see cref="Ratio"/>.</summary>
		public double Longer { get; }

		/// <summary>Whether <see cref="Ratio"/> is within the bound.</summary>
		public bool Within { get; }

		/// <summary>Every attempt's ratio, for a message.</summary>
		public string Readings { get; }

		/// <summary>
		/// For a paired reading, the control's own ratio in the attempt that gave <see cref="Ratio"/>,
		/// which <see cref="Ratio"/> is already divided by; 1 where there was no control.
		/// </summary>
		public double ControlRatio { get; init; } = 1;

		/// <summary>The exponent of <see cref="Ratio"/> for an input <paramref name="factor"/> times as large.</summary>
		public double Exponent(double factor)
		{
			return Math.Log(Ratio) / Math.Log(factor);
		}
	}

	/// <summary>
	/// Times <paramref name="small"/> and <paramref name="large"/> until their ratio is no more than
	/// <paramref name="bound"/> or <see cref="Attempts"/> attempts have been spent.
	/// </summary>
	public static Reading Settle(Action small, Action large, double bound)
	{
		small();
		large();

		var attempts = new List<double>();
		var best     = (Ratio: double.MaxValue, Shorter: 0.0, Longer: 0.0);

		for (var attempt = 1; attempt <= Attempts; attempt++)
		{
			var (shorter, longer) = Pair(small, large);
			var ratio             = longer / shorter;

			attempts.Add(ratio);

			if (ratio < best.Ratio)
				best = (ratio, shorter, longer);

			if (ratio <= bound)
				break;
		}

		return new Reading(best.Ratio, best.Shorter, best.Longer, best.Ratio <= bound, attempts);
	}

	/// <summary>
	/// Times a row at two sizes beside a control that is linear by construction and of the same sizes, all
	/// four in the same rounds, until the row's ratio over the control's is no more than
	/// <paramref name="bound"/> or <see cref="Attempts"/> attempts have been spent; <paramref name="factor"/> is how
	/// many times as large the large size is.
	/// </summary>
	/// <remarks>
	/// What the host's speed, its load and a step of the memory hierarchy do to the large size does it to the
	/// control's large size as well, so the quotient is left with what the row costs over the control: a
	/// read that is linear gives about 1 however slow or busy the machine, and one that is quadratic gives
	/// about the factor between the sizes.
	/// </remarks>
	public static Reading SettlePaired(
		Action small, Action large, Action controlSmall, Action controlLarge, double factor, double bound)
	{
		small();
		large();
		controlSmall();
		controlLarge();

		var attempts = new List<double>();
		var best     = (Ratio: double.MaxValue, Shorter: 0.0, Longer: 0.0, Control: 1.0);

		for (var attempt = 1; attempt <= Attempts; attempt++)
		{
			var (shorter, longer, controlShorter, controlLonger) = Quad(small, large, controlSmall, controlLarge);

			// A linear read does not take less than the work it was given: a control that grew by less than the
			// sizes did was timed on a lucky moment of the machine, and dividing by it would blame the row for it.
			var control = Math.Max(controlLonger / controlShorter, factor);
			var ratio   = longer / shorter / control;

			attempts.Add(ratio);

			if (ratio < best.Ratio)
				best = (ratio, shorter, longer, control);

			if (ratio <= bound)
				break;
		}

		return new Reading(best.Ratio, best.Shorter, best.Longer, best.Ratio <= bound, attempts) { ControlRatio = best.Control };
	}

	/// <summary>The least time of one run of each of four, in microseconds, over rounds that alternate between them.</summary>
	static (double Shorter, double Longer, double ControlShorter, double ControlLonger) Quad(
		Action small, Action large, Action controlSmall, Action controlLarge)
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();

		var smallRuns        = Runs(small);
		var largeRuns        = Runs(large);
		var controlSmallRuns = Runs(controlSmall);
		var controlLargeRuns = Runs(controlLarge);
		var least            = new[] { double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue };

		var clock = Stopwatch.StartNew();

		for (var round = 0; round < Rounds && (round < LeastRounds || clock.Elapsed.TotalSeconds < BudgetSeconds); round++)
		{
			least[0] = Math.Min(least[0], Time(small,        smallRuns));
			least[2] = Math.Min(least[2], Time(controlSmall, controlSmallRuns));
			least[1] = Math.Min(least[1], Time(large,        largeRuns));
			least[3] = Math.Min(least[3], Time(controlLarge, controlLargeRuns));
		}

		return (least[0], least[1], least[2], least[3]);
	}

	/// <summary>The least time of one run of each, in microseconds, over rounds that alternate between the two.</summary>
	static (double Shorter, double Longer) Pair(Action small, Action large)
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();

		var smallRuns = Runs(small);
		var largeRuns = Runs(large);
		var shorter   = double.MaxValue;
		var longer    = double.MaxValue;

		var clock = Stopwatch.StartNew();

		for (var round = 0; round < Rounds && (round < LeastRounds || clock.Elapsed.TotalSeconds < BudgetSeconds); round++)
		{
			shorter = Math.Min(shorter, Time(small, smallRuns));
			longer  = Math.Min(longer,  Time(large, largeRuns));
		}

		return (shorter, longer);
	}

	/// <summary>How many runs make a timing cover <see cref="FloorMilliseconds"/>, found by growing a batch until one does.</summary>
	static int Runs(Action run)
	{
		const int Most = 1 << 24;

		var runs = 1;

		while (true)
		{
			var mark = OwnClock.Start();

			for (var one = 0; one < runs; one++)
				run();

			var spent = OwnClock.Since(mark).Own.TotalMilliseconds;

			if (spent >= FloorMilliseconds || runs >= Most)
				return runs;

			// Aim a little past the floor, and at least double, so that a batch too short to read is not repeated.
			var wanted = (long)Math.Ceiling(1.2 * FloorMilliseconds * runs / Math.Max(spent, 0.0005));

			runs = (int)Math.Min(Most, Math.Max(2L * runs, wanted));
		}
	}

	/// <summary>One run's time in microseconds, from <paramref name="runs"/> back to back.</summary>
	static double Time(Action run, int runs)
	{
		var mark = OwnClock.Start();

		for (var one = 0; one < runs; one++)
			run();

		return OwnClock.Since(mark).Own.TotalMilliseconds * 1000 / runs;
	}
}
