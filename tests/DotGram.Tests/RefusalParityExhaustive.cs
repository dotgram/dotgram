using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DotGram.Tests;

/// <summary>
/// The bounded sweep: grammars nobody wrote, from <see cref="ReferenceDifferentialTests"/>'s generator, each compiled for
/// every machine with the tables on and off, and read through every form over every input of at most five characters of
/// a small alphabet, each held to the diagnostic model.
/// </summary>
/// <remarks>
/// <para>
/// The outcome and the place of every counted cell are the model's (<see cref="RefusalParityCorpus"/>, held to the model),
/// and the value is one everywhere; how the messages stand is counted into the ratchet under the scope
/// of the sweep, by seed and grammar.
/// </para>
/// <para>
/// A grammar the compiler refuses for a machine is skipped and another one drawn, as the generator's own test does; the
/// draws are seeded, so a seed is the same grammars tomorrow.
/// </para>
/// </remarks>
static class RefusalParityExhaustive
{
	/// <summary>The letters of the inputs: the generator's three and the space its trivia reads.</summary>
	const string Alphabet = "abc ";

	/// <summary>Every input over the alphabet of at most <paramref name="longest"/> characters, shortest first.</summary>
	public static IReadOnlyList<string> Inputs(int longest)
	{
		var all  = new List<string> { "" };
		var last = new List<string> { "" };

		for (var length = 1; length <= longest; length++)
		{
			var next = new List<string>(last.Count * Alphabet.Length);

			foreach (var stem in last)
				foreach (var letter in Alphabet)
					next.Add(stem + letter);

			all.AddRange(next);
			last = next;
		}

		return all;
	}

	/// <summary>
	/// <paramref name="grammars"/> grammars of a seed swept, with the table switches of <paramref name="tables"/> and the
	/// buffer sizes of <paramref name="bufferSizes"/>, into <paramref name="into"/> under <paramref name="scope"/>.
	/// </summary>
	public static RefusalParityCorpus.Result Sweep(
		string scope, int seed, int grammars, IReadOnlyList<(bool Prefix, bool Words)> tables, IReadOnlyList<int?> bufferSizes, int longest,
		RefusalParityCorpus.Result into)
	{
		var random = new Random(seed * 7919 + 1);
		var inputs = Inputs(longest);
		var swept  = 0;
		var drawn  = 0;

		while (swept < grammars && drawn < grammars * 20)
		{
			drawn++;

			var grammar = ReferenceDifferentialTests.Generate(random);
			var builds  = new List<RefusalParityMatrix.Build>();

			foreach (var machine in RefusalParityMatrix.Machines)
				foreach (var (prefix, words) in tables)
					if (RefusalParityMatrix.Compile(grammar, machine, prefix, words) is { } build)
						builds.Add(build);

			if (builds.Count != RefusalParityMatrix.Machines.Length * tables.Count)
				continue;

			swept++;

			var entry = new RefusalParityCorpus.Entry("Grammar", "ParseStart", []) { Label = $"seed {seed} grammar {swept}" };
			var count = into.Broken.Count;

			into = RefusalParityCorpus.Read(scope, builds, [entry], _ => inputs, bufferSizes, holdToModel: true, into);

			// The grammar a broken reading came from, once, after what it broke; and before the rows it words otherwise.
			if (into.Broken.Count > count)
				into.Broken.Add($"{entry.Name}:\n{grammar}");

			into.Rows.Add($"{entry.Name}\tgrammar\t{RefusalParity.Escape(grammar)}");
		}

		return into;
	}
}
