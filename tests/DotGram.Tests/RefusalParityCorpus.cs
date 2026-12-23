using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The corpus matrix: a package of the repository compiled for each machine, every publication asked through every form
/// over the review harness's inputs, the outcome, the place and the value held equal everywhere, and how the messages stand
/// against the diagnostic model counted into a ratchet.
/// </summary>
/// <remarks>
/// <para>
/// A cell counts for the machine the compilation's plan says read it, and only where that is the machine the build asked
/// for: a buffer is never flat, and a publication the flat machine cannot lower is read by methods there. The outcome
/// (<c>Starved</c>/<c>NoMatch</c>), the place and, on success, the value of every counted cell of every machine must be
/// one; a form that throws is held to the place alone, and a form over bytes only to inputs of ASCII, whose places in
/// bytes are places in characters.
/// </para>
/// <para>
/// What the messages say is not asserted: it is counted. For each publication and machine, how many inputs its string
/// form words otherwise than the model, by the shape of the difference; how many its forms word otherwise among
/// themselves; how many the machines word otherwise among themselves; and how many all machines word alike and the model
/// otherwise. The counts are a ratchet: <c>RefusalParity.ratchet.tsv</c> holds them as they stood, and a count may fall but
/// never rise. Where <c>CENSUS_REPORT</c> is set the counts as they stand now are written there, to replace the file
/// with once they have fallen.
/// </para>
/// </remarks>
static class RefusalParityCorpus
{
	/// <summary>A publication read in the matrix: its host's full name, its method, and the texts its inputs are made from.</summary>
	public sealed record Entry(string Host, string Method, string[] Seeds)
	{
		/// <summary>What a report calls the entry, where it is not its host and method.</summary>
		public string? Label { get; init; }

		public string Name => Label ?? $"{Host[(Host.LastIndexOf('.') + 1)..]}.{Method}";
	}

	/// <summary>What the matrix found: the counts by key, and every reading the machines told apart on what is asserted.</summary>
	public sealed record Result(SortedDictionary<string, int> Counts, List<string> Broken, List<string> Rows, int Cells);

	/// <summary>
	/// The entries read in every machine's build of a package, each input asked of every form: what is asserted is
	/// gathered into <see cref="Result.Broken"/>, what is counted into <see cref="Result.Counts"/> under <paramref name="scope"/>.
	/// The inputs are a spread of the review harness's, at most <paramref name="most"/> an entry.
	/// </summary>
	public static Result Read(
		string scope, IReadOnlyList<RefusalParityMatrix.Build> builds, IReadOnlyList<Entry> entries, int most, IReadOnlyList<int?> bufferSizes)
	{
		return Read(scope, builds, entries, entry => Spread(RefusalParity.Inputs(entry.Seeds, 5000), most), bufferSizes, holdToModel: false, Empty());
	}

	/// <summary>
	/// The same over the inputs <paramref name="inputs"/> gives each entry, into <paramref name="into"/>; where
	/// <paramref name="holdToModel"/> is set, the outcome and the place of every counted cell are held to the model's too.
	/// </summary>
	public static Result Read(
		string scope, IReadOnlyList<RefusalParityMatrix.Build> builds, IReadOnlyList<Entry> entries,
		Func<Entry, IReadOnlyList<string>> inputsOf, IReadOnlyList<int?> bufferSizes, bool holdToModel, Result into)
	{
		var counts = into.Counts;
		var broken = into.Broken;
		var rows   = into.Rows;
		var cells  = into.Cells;
		var graph  = builds.First(static one => one.Machine == RefusalParityMatrix.Flat && one.PrefixTables && one.WordTables);

		void Count(string key)
		{
			counts[key] = counts.GetValueOrDefault(key) + 1;
		}

		var contexts = new List<System.Runtime.Loader.AssemblyLoadContext>();

		try
		{
			var assemblies = new List<(RefusalParityMatrix.Build Build, Assembly Assembly)>();

			foreach (var build in builds)
			{
				var context = new System.Runtime.Loader.AssemblyLoadContext($"{nameof(RefusalParityCorpus)}.{build.Label}", isCollectible: true);

				contexts.Add(context);

				using var stream = new MemoryStream(build.Image, writable: false);

				assemblies.Add((build, context.LoadFromStream(stream)));
			}

			foreach (var entry in entries)
			{
				if (!graph.Graphs.TryGetValue(entry.Host, out var read))
				{
					broken.Add($"{entry.Name}: no grammar of the host was compiled");

					continue;
				}

				var rule   = RefusalParity.Published(read, entry.Method);
				var inputs = inputsOf(entry);

				foreach (var input in inputs)
				{
					var ascii   = input.All(static c => c < 0x80);
					var said    = new Dictionary<string, RefusalParityMatrix.Cell>(StringComparer.Ordinal);
					var counted = new List<(string Label, RefusalParityMatrix.Cell Cell)>();

					foreach (var (build, assembly) in assemblies)
					{
						var host = assembly.GetType(entry.Host)!;

						foreach (var cell in RefusalParityMatrix.Ask(host, build.Plans[entry.Host], input, bufferSizes, entry.Method))
						{
							if (cell.Ran != build.Machine || !ascii && cell.Form.Contains("Byte", StringComparison.Ordinal) ||
								!ascii && cell.Form.Contains("Stream", StringComparison.Ordinal))
								continue;

							cells++;
							counted.Add((build.Label, cell));

							if (cell.Form == $"Try{entry.Method}(String)")
								said[build.Label] = cell;
						}
					}

					if (counted.Count == 0)
						continue;

					// The outcome, the place and the value: one everywhere.
					var first = counted.FirstOrDefault(static one => one.Cell.Outcome is not ("thrown" or "value"));

					if (first.Cell is not null)
						foreach (var (label, cell) in counted)
						{
							// A form that throws tells the place and not the outcome; one that hands the value back tells neither.
							var same = cell.Success == first.Cell.Success &&
								(cell.Outcome == "value" || first.Cell.Outcome == "value" || cell.Position == first.Cell.Position) &&
								(cell.Outcome is "thrown" or "value" || cell.Outcome == first.Cell.Outcome) &&
								(!cell.Success || cell.Value == first.Cell.Value);

							if (!same && broken.Count < 50)
								broken.Add($"{entry.Name} \"{RefusalParity.Escape(input)}\": {label} {cell.Form} {Told(cell)} | {first.Label} {first.Cell.Form} {Told(first.Cell)}");
						}

					var shipped = said.Values.FirstOrDefault();

					if (holdToModel && first.Cell is not null)
						Held(read, rule, input, first.Cell, $"{entry.Name}: {first.Label} {first.Cell.Form}", broken);

					if (shipped is null || shipped.Success)
						continue;

					Count($"{scope}\t{entry.Name}\trefused\t");

					// The messages: of the forms of one machine among themselves, of the machines among themselves.
					foreach (var group in counted.GroupBy(static one => one.Label))
						if (group.Select(static one => one.Cell.Error).Distinct(StringComparer.Ordinal).Count() > 1)
							Count($"{scope}\t{entry.Name}\t{group.Key}\tforms word otherwise");

					var machinesAlike = said.Values.Select(static one => one.Error).Distinct(StringComparer.Ordinal).Count() == 1;

					if (!machinesAlike)
						Count($"{scope}\t{entry.Name}\tmachines\tword otherwise");

					// Against the model: what each machine's string form says. Where the reading meets a guard the model cannot
					// ask, it is read again taking the guard to hold, and counted only where it then refuses where and as the
					// machines did, with no guard taken at that place: a guard that said no there would have led elsewhere.
					DiagnosticModel.Answer model;

					try
					{
						model = DiagnosticModel.Read(read, rule, input);
					}
					catch (DiagnosticModel.CannotInterpret)
					{
						try
						{
							model = DiagnosticModel.Read(read, rule, input, guardsHold: true);
						}
						catch (DiagnosticModel.CannotInterpret)
						{
							Count($"{scope}\t{entry.Name}\tmodel\tcannot read");

							continue;
						}

						if (model.IsSuccess || model.Position != shipped.Position || model.Outcome.ToString() != shipped.Outcome ||
							model.GuardsAssumedAt.Contains(model.Position))
						{
							Count($"{scope}\t{entry.Name}\tmodel\tcannot read");

							continue;
						}
					}

					var agreeing = new List<string>();

					foreach (var (label, cell) in said.OrderBy(static one => one.Key, StringComparer.Ordinal))
					{
						var shapes = RefusalParity.Differences(model, cell.Success, cell.Outcome, cell.Position, cell.Error, out var spacing);

						if (shapes.Count == 0)
						{
							agreeing.Add(label);

							continue;
						}

						foreach (var shape in shapes)
							Count($"{scope}\t{entry.Name}\t{label}\t{shape}");

						if (spacing)
							Count($"{scope}\t{entry.Name}\t{label}\tstarts naming spacing");

						rows.Add($"{entry.Name}\t{label}\t{RefusalParity.Escape(input)}\t{RefusalParity.Escape(cell.Error ?? "")}\t{RefusalParity.Escape(model.ToString())}\t{string.Join(", ", shapes)}");
					}

					// All machines alike and the model otherwise: the shape a change of one machine alone cannot mend.
					if (machinesAlike && agreeing.Count == 0 && said.Count > 1)
						foreach (var shape in RefusalParity.Differences(model, shipped.Success, shipped.Outcome, shipped.Position, shipped.Error, out _))
							Count($"{scope}\t{entry.Name}\tall machines\t{shape}");
				}
			}
		}
		finally
		{
			foreach (var context in contexts)
				context.Unload();
		}

		return into with { Cells = cells };
	}

	/// <summary>A cell's outcome and place held to the model's: a reading the model has no answer for is not held.</summary>
	static void Held(RecognitionGraph graph, RuleSymbol rule, string input, RefusalParityMatrix.Cell cell, string where, List<string> broken)
	{
		DiagnosticModel.Answer model;

		try
		{
			model = DiagnosticModel.Read(graph, rule, input);
		}
		catch (DiagnosticModel.CannotInterpret)
		{
			return;
		}

		var same = model.IsSuccess
			? cell.Success
			: !cell.Success && cell.Position == model.Position && cell.Outcome == model.Outcome.ToString();

		if (!same && broken.Count < 50)
			broken.Add($"{where} \"{RefusalParity.Escape(input)}\": {Told(cell)}, the model {model}");
	}

	/// <summary>A result with nothing in it yet, to read into.</summary>
	public static Result Empty()
	{
		return new Result(new SortedDictionary<string, int>(StringComparer.Ordinal), [], [], 0);
	}

	/// <summary>Where the counts stand against the ratchet: every count that rose, or that the ratchet has no row for.</summary>
	public static List<string> Risen(SortedDictionary<string, int> counts)
	{
		var held  = Ratchet();
		var risen = new List<string>();

		foreach (var (key, count) in counts)
		{
			if (key.EndsWith("\trefused\t", StringComparison.Ordinal))
				continue;

			if (!held.TryGetValue(key, out var was))
				risen.Add($"{key.Replace('\t', ' ')}: {count}, and the ratchet has no row");
			else if (count > was)
				risen.Add($"{key.Replace('\t', ' ')}: {count}, was {was}");
		}

		return risen;
	}

	/// <summary>The counts as they stand, in the ratchet's form: a header, then one row a count, sorted.</summary>
	public static IEnumerable<string> Lines(SortedDictionary<string, int> counts)
	{
		yield return "scope\tentry\tmachine\tshape\tcount";

		foreach (var (key, count) in counts)
			yield return $"{key}\t{count.ToString(CultureInfo.InvariantCulture)}";
	}

	/// <summary>The ratchet as it was committed, by scope, entry, machine and shape.</summary>
	static Dictionary<string, int> Ratchet()
	{
		var file = Path.Combine(SourceRoot.Directory, "tests", "DotGram.Tests", "RefusalParity.ratchet.tsv");
		var held = new Dictionary<string, int>(StringComparer.Ordinal);

		if (!File.Exists(file))
			return held;

		foreach (var line in File.ReadLines(file).Skip(1))
		{
			var cut = line.LastIndexOf('\t');

			if (cut > 0)
				held[line[..cut]] = int.Parse(line[(cut + 1)..], CultureInfo.InvariantCulture);
		}

		return held;
	}

	/// <summary>At most <paramref name="most"/> of the inputs, spread evenly over all of them, the first kept.</summary>
	static IReadOnlyList<string> Spread(IReadOnlyList<string> inputs, int most)
	{
		if (inputs.Count <= most)
			return inputs;

		return [.. Enumerable.Range(0, most).Select(i => inputs[(int)((long)i * inputs.Count / most)])];
	}

	static string Told(RefusalParityMatrix.Cell cell)
	{
		return cell.Success ? $"ok {cell.Value}" : $"{cell.Outcome}@{cell.Position}";
	}
}
