using System.Collections.Generic;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The work of a pass counted against a budget, where a measurement asked for it (<see cref="Fuels"/>).
/// </summary>
/// <remarks>
/// <para>
/// A prototype for a measurement, not a setting: what it would cost every reading to be bounded in the
/// work it does, and whether the count bounds it. The count is the one <c>MaxSteps</c> keeps
/// (Machine.Steps.cs), in the same field on the failure and handed on by the same code, counted down by
/// more than one where a point stands for more than one unit of work, and begun from the length of the
/// text: <c>a + b * length</c>, the two read from the environment once where the parser is loaded
/// (<c>DOTGRAM_FUEL_A</c>, <c>DOTGRAM_FUEL_B</c>); no limit where neither is set.
/// </para>
/// <para>
/// <b>What is counted.</b> Every cycle of a reading's control flow passes a counted point, so that the
/// work done is at most the count times the longest stretch of generated code without one:
/// </para>
/// <list type="bullet">
/// <item><description>the entry of a rule read by a method (every rule, or only the rules whose stack
/// is probed, which are the targets of the back edges of the calls and so cut every cycle of
/// them);</description></item>
/// <item><description>every turn of a loop a repetition is written as; a run of characters read by a
/// loop or by a search counts its length once, after it;</description></item>
/// <item><description>every way a retry looks at, and the replay it answers with;</description></item>
/// <item><description>the records a walk reads to hand a guard its values;</description></item>
/// <item><description>in an engine, every pass through its dispatch, every call and failure, every state
/// a jump goes back to, and the entries a walk over the arena reads.</description></item>
/// </list>
/// <para>
/// A build that counts its rules (<c>DOTGRAM_COUNTS</c>) adds every count to <c>Fuel_DotGram</c> as well,
/// and says after it which kind of point it is.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>Whether this machine counts its work against a budget.</summary>
	internal bool Fuels => _settings.Fuel != FuelPoints.None;

	/// <summary>The length the budget is set from, as the entry of a reading names it.</summary>
	string FuelLength => OverKinds ? "parserSource.Length" : BufferedInput ? "int.MaxValue" : "text.Length";

	/// <summary>Writes one counted point.</summary>
	/// <param name="writer">Where the point is being written.</param>
	/// <param name="kind">Which kind of point it is, said in a counted build.</param>
	/// <param name="amount">The work the point stands for, as C#.</param>
	/// <param name="failure">The failure as the code there names it.</param>
	internal void Spend(Writer writer, string kind, string amount = "1", string failure = "failure")
	{
		if (!Fuels)
			return;

		if (_settings.SumsFuel)
		{
			writer.Line("#if DOTGRAM_COUNTS");
			writer.Line($"Fuel_DotGram += {amount}; // {kind}");
			writer.Line("#endif");
		}

		writer.Line(
			string.Equals(amount, "1", System.StringComparison.Ordinal)
				? $"if (--{failure}.StepsLeft <= 0)"
				: $"if (({failure}.StepsLeft -= {amount}) <= 0)");
		writer.Then($"{failure}.OutOfFuel();");
	}

	/// <summary>
	/// The states of one written order that a jump written in a state at or after them names: every cycle of
	/// jumps among the states written together goes through one of them, since a state otherwise goes on only
	/// to one written after it.
	/// </summary>
	/// <param name="order">The states written together, in the order they are written.</param>
	/// <returns>The numbers of those states, as the file writes them.</returns>
	HashSet<int> JumpedBackTo(IReadOnlyList<int> order)
	{
		var places = new Dictionary<int, int>();

		for (var written = 0; written < order.Count; written++)
			places[Number(order[written] + First)] = written;

		var back = new HashSet<int>();

		for (var written = 0; written < order.Count; written++)
		{
			var body = _bodies[order[written]];

			for (var at = body.IndexOf(JumpText, System.StringComparison.Ordinal); at >= 0; at = body.IndexOf(JumpText, at + 1, System.StringComparison.Ordinal))
			{
				var from = at + JumpText.Length;
				var to   = from;

				while (to < body.Length && body[to] >= '0' && body[to] <= '9')
					to++;

				if (to == from)
					continue;

				var target = int.Parse(body.Substring(from, to - from), System.Globalization.CultureInfo.InvariantCulture);

				if (places.TryGetValue(target, out var place) && place <= written)
					back.Add(target);
			}
		}

		return back;
	}

	/// <summary>
	/// Writes the count of what a scanner read, after its call: how far it got, which it answers with whether
	/// it matched or not.
	/// </summary>
	/// <param name="writer">Where the call has just been written.</param>
	/// <param name="answer">What the scanner answered: where it ended, or below nought one past where it refused.</param>
	/// <param name="from">Where it began.</param>
	void SpendScan(Writer writer, string answer, string from)
	{
		if (!Fuels)
			return;

		Spend(writer, "scan", $"({answer} < 0 ? -1 - {answer} : {answer}) - {from} + 1");
	}

	/// <summary>
	/// The text of a state with every loop written in it counting its turns: a walk over the arena, most of
	/// them, whose length is the reading's and not the grammar's.
	/// </summary>
	/// <remarks>
	/// Read back from the finished text, since the loops are written in a hundred places and all alike: a
	/// line that opens a <c>for</c> or a <c>while</c> and the brace under it. A loop written without a brace
	/// is not counted here.
	/// </remarks>
	string LoopsCounted(string body)
	{
		if (body.IndexOf("for (", System.StringComparison.Ordinal) < 0 && body.IndexOf("while (", System.StringComparison.Ordinal) < 0)
			return body;

		var lines  = body.Split('\n');
		var text   = new System.Text.StringBuilder(body.Length + 256);
		var counts = new Writer(0);

		Spend(counts, "loop");

		var counted = counts.ToString().Split('\n');

		for (var i = 0; i < lines.Length; i++)
		{
			text.Append(lines[i]);

			if (i < lines.Length - 1)
				text.Append('\n');

			var opened = lines[i].Trim();

			if (i + 1 >= lines.Length || !string.Equals(lines[i + 1].Trim(), "{", System.StringComparison.Ordinal))
				continue;

			if (!opened.StartsWith("for (", System.StringComparison.Ordinal) && !opened.StartsWith("while (", System.StringComparison.Ordinal))
				continue;

			var brace  = lines[i + 1];
			var indent = brace.Substring(0, brace.IndexOf('{')) + "\t";

			text.Append(brace).Append('\n');
			i++;

			foreach (var line in counted)
			{
				var written = line.TrimEnd('\r');

				if (written.Length > 0)
					text.Append(indent).Append(written).Append(Lines.Ending);
			}
		}

		return text.ToString();
	}

	/// <summary>How a jump to a state begins in a state's finished text.</summary>
	const string JumpText = "goto S";

	/// <summary>Writes the count of one turn of a loop, at the top of the loop.</summary>
	internal void Turn(Writer writer)
	{
		if (!Fuels)
			return;

		Spend(writer, "turn");
		writer.Line();
	}

	/// <summary>
	/// Writes the count of a run of characters a loop or a search read, once, after it: its length, which is
	/// the work it took.
	/// </summary>
	/// <param name="writer">Where the run has just been written.</param>
	/// <param name="length">How far the run got, as C#.</param>
	internal void Run(Writer writer, string length)
	{
		if (!Fuels)
			return;

		writer.Line();
		Spend(writer, "run", length);
	}

	/// <summary>
	/// Writes the count of the records a walk read to hand a guard its values, after the walk: the walk adds
	/// them up on the tape, having no failure to count on, and the reader counts them here.
	/// </summary>
	internal void Walked(Writer writer)
	{
		if (!Fuels)
			return;

		using (writer.Block("if (ways.Walked > 0)"))
		{
			Spend(writer, "walk", "ways.Walked");
			writer.Line("ways.Walked = 0;");
		}
	}

	/// <summary>
	/// The retry of a segment as a reader by methods asks it: handed the failure where the ways it looks at
	/// are counted against the budget.
	/// </summary>
	internal static string Retrying(string segment, bool fuels)
	{
		return fuels ? $"ways.Retry({segment}, ref failure)" : $"ways.Retry({segment})";
	}

	/// <inheritdoc cref="Retrying(string, bool)"/>
	internal string Retrying(string segment)
	{
		return Retrying(segment, Fuels);
	}

	/// <summary>
	/// Writes the count of a rule's entry in a reader by methods: at every rule, or only at the rules that
	/// cut every cycle of the calls (<see cref="FuelPoints.Cut"/>), which are the ones whose stack is probed.
	/// </summary>
	void TakeEntry(Writer writer, RuleSymbol rule)
	{
		if (_settings.Fuel == FuelPoints.Cut && !Deepens(rule))
			return;

		TakeStep(writer, kind: "entry");
	}
}
