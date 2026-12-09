using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace DotGram.Grammar;

/// <summary>
/// What each stage of the generator's work cost, as a tree of named phases: how often each was entered,
/// how long it took, and whatever else the host of a measurement reads beside the clock.
/// </summary>
/// <remarks>
/// <para>
/// Compiled in only where <c>DOTGRAM_PHASES</c> is defined (<c>-p:DotGramPhases=true</c>). Without it
/// every call below is removed where it is written, arguments included, and the generator is the one it
/// was. With it, nothing is measured until a host turns it on (<see cref="On"/>), and a boundary then
/// costs two readings of the clock and of each probe: a phase is a stage or a pass, entered a handful
/// of times a grammar, never a step of a walk. What a walk does a million times is counted
/// (<see cref="Count"/>), not timed.
/// </para>
/// <para>
/// A profiler samples stacks, and the generator's are deep: the walks recurse through every rule a rule
/// reaches, a sampler keeps the hundred frames nearest the leaf, and the frame that says which stage
/// the sample belongs to is the one it drops. So a profile says which function is hot and cannot say
/// which stage asked for it. This says the stage; the two are read together.
/// </para>
/// <para>
/// The tree is kept in <see cref="Ambient"/>, so a walk that moves to another thread
/// (<see cref="DeepStack"/>) goes on in the phase it was in. A probe is read on the thread a boundary is
/// on: one that counts for a thread only (instructions, bytes allocated) says nothing of a phase begun
/// on one thread whose work was done on another, and is right for every phase inside the work.
/// </para>
/// </remarks>
static class PhaseMetrics
{
	/// <summary>Whether boundaries are recorded. Off, a boundary is one test of this.</summary>
	internal static volatile bool On;

	/// <summary>
	/// What is read at every boundary beside the clock, each on the thread the boundary is on: the
	/// thread's processor time, its instructions, the bytes it has allocated. Set by the measuring host
	/// before it turns the measurement on.
	/// </summary>
	internal static Func<long>[] Probes = [];

	/// <summary>
	/// Told of every boundary as it is passed, on the thread it is passed on — the phase's name, and whether it
	/// is entered or left — for a host that holds a profiler's samples against the phases by their times.
	/// </summary>
	internal static Action<string, bool>? Boundary;

	/// <summary>
	/// Switches of a measurement's experiments, a bit each: what a step costs is asked by leaving it out.
	/// Never set by a build; what is compiled with a bit set is not a parser anyone is given.
	/// </summary>
	internal static int Experiment;

	/// <summary>Every tree a thread has begun, for the report.</summary>
	static readonly List<Tree> Trees = [];

	/// <summary>One thread's phases, and those of every thread its walks moved to.</summary>
	internal sealed class Tree
	{
		public readonly Phase Root = new("", null);

		public Phase Inside;

		public long[] Started = new long[16];

		public long[][] Read = new long[16][];

		public int Depth;

		public Tree()
		{
			Inside = Root;
		}
	}

	/// <summary>One phase under the phase it was entered in.</summary>
	internal sealed class Phase(string name, Phase? parent)
	{
		public readonly string Name = name;

		public readonly Phase? Parent = parent;

		public readonly List<Phase> Children = [];

		/// <summary>A count rather than a stage: <see cref="Entered"/> is the amount, and nothing else is read.</summary>
		public bool Counted;

		/// <summary>A size rather than a count: <see cref="Entered"/> is the largest value said.</summary>
		public bool Sized;

		public long Entered;

		public long Ticks;

		public long[] Totals = [];

		public Phase Child(string name)
		{
			foreach (var child in Children)
				if (ReferenceEquals(child.Name, name) || child.Name == name)
					return child;

			var made = new Phase(name, this);

			Children.Add(made);

			return made;
		}
	}

	static Tree? Current()
	{
		if (!On)
			return null;

		var ambient = Ambient.Current;

		if (ambient.Phases is { } tree)
			return tree;

		tree = new Tree();

		lock (Trees)
			Trees.Add(tree);

		return ambient.Phases = tree;
	}

	/// <summary>Enters a phase under the one this thread is in.</summary>
	[Conditional("DOTGRAM_PHASES")]
	public static void Begin(string name)
	{
		if (Current() is not { } tree)
			return;

		var depth = tree.Depth++;

		if (depth == tree.Started.Length)
		{
			Array.Resize(ref tree.Started, depth * 2);
			Array.Resize(ref tree.Read, depth * 2);
		}

		var probes = Probes;
		var read   = tree.Read[depth];

		if (read is null || read.Length != probes.Length)
			read = tree.Read[depth] = new long[probes.Length];

		tree.Inside = tree.Inside.Child(name);

		Boundary?.Invoke(name, true);

		// The probes first and the clock last, so that what reading them costs is outside the phase.
		for (var probe = 0; probe < probes.Length; probe++)
			read[probe] = probes[probe]();

		tree.Started[depth] = Stopwatch.GetTimestamp();
	}

	/// <summary>Leaves the phase this thread is in.</summary>
	[Conditional("DOTGRAM_PHASES")]
	public static void End()
	{
		var now = Stopwatch.GetTimestamp();

		if (Current() is not { Depth: > 0 } tree)
			return;

		var depth  = --tree.Depth;
		var phase  = tree.Inside;
		var probes = Probes;
		var read   = tree.Read[depth];

		if (phase.Totals.Length != probes.Length)
			phase.Totals = new long[probes.Length];

		// A probe turned on between the two boundaries has no first reading; the phase says nothing of it.
		if (read.Length == probes.Length)
			for (var probe = 0; probe < probes.Length; probe++)
				phase.Totals[probe] += probes[probe]() - read[probe];

		phase.Entered++;
		phase.Ticks  += now - tree.Started[depth];
		tree.Inside   = phase.Parent ?? tree.Root;

		Boundary?.Invoke(phase.Name, false);
	}

	/// <summary>Leaves the phase this thread is in and enters the next one beside it.</summary>
	[Conditional("DOTGRAM_PHASES")]
	public static void Next(string name)
	{
		End();
		Begin(name);
	}

	/// <summary>Adds to a count kept under the phase this thread is in: the steps of a walk, the entries of a table.</summary>
	[Conditional("DOTGRAM_PHASES")]
	public static void Count(string name, long amount = 1)
	{
		if (Current() is not { } tree)
			return;

		var counted = tree.Inside.Child(name);

		counted.Counted  = true;
		counted.Entered += amount;
	}

	/// <summary>Says a size under the phase this thread is in — rules, nodes, characters written — keeping the largest said.</summary>
	[Conditional("DOTGRAM_PHASES")]
	public static void Size(string name, long value)
	{
		if (Current() is not { } tree)
			return;

		var sized = tree.Inside.Child(name);

		sized.Counted = true;
		sized.Sized   = true;
		sized.Entered = Math.Max(sized.Entered, value);
	}

	/// <summary>Forgets everything measured so far.</summary>
	internal static void Reset()
	{
		lock (Trees)
		{
			foreach (var tree in Trees)
			{
				tree.Root.Children.Clear();

				tree.Inside = tree.Root;
				tree.Depth  = 0;
			}
		}
	}

	/// <summary>
	/// Everything measured since the last <see cref="Reset"/>, a line a phase: its kind (<c>phase</c>,
	/// <c>count</c> or <c>size</c>), its path from the root with <c>/</c> between the names, how often it
	/// was entered (or the amount counted), its milliseconds, and each probe's total, tab-separated.
	/// Inclusive: a phase holds what the phases inside it hold. The trees of several threads are added together.
	/// </summary>
	internal static string Report()
	{
		var merged = new Phase("", null);

		lock (Trees)
			foreach (var tree in Trees)
				Merge(merged, tree.Root);

		var text = new StringBuilder();

		foreach (var child in merged.Children)
			Write(text, child, "");

		return text.ToString();

		static void Merge(Phase into, Phase from)
		{
			foreach (var child in from.Children)
			{
				var target = into.Child(child.Name);

				target.Counted |= child.Counted;
				target.Sized   |= child.Sized;
				target.Entered  = child.Sized ? Math.Max(target.Entered, child.Entered) : target.Entered + child.Entered;
				target.Ticks   += child.Ticks;

				if (target.Totals.Length < child.Totals.Length)
					Array.Resize(ref target.Totals, child.Totals.Length);

				for (var probe = 0; probe < child.Totals.Length; probe++)
					target.Totals[probe] += child.Totals[probe];

				Merge(target, child);
			}
		}

		static void Write(StringBuilder text, Phase phase, string under)
		{
			var path = under.Length == 0 ? phase.Name : under + "/" + phase.Name;

			text.Append(phase.Sized ? "size" : phase.Counted ? "count" : "phase").Append('\t')
				.Append(path).Append('\t')
				.Append(phase.Entered.ToString(CultureInfo.InvariantCulture)).Append('\t')
				.Append((phase.Ticks * 1000.0 / Stopwatch.Frequency).ToString("F3", CultureInfo.InvariantCulture));

			foreach (var total in phase.Totals)
				text.Append('\t').Append(total.ToString(CultureInfo.InvariantCulture));

			text.Append('\n');

			foreach (var child in phase.Children)
				Write(text, child, path);
		}
	}
}
