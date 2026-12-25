namespace DotGram.Grammar.Emit;

/// <summary>
/// The count of a pass's steps, where the author asked for <c>MaxSteps</c> (<see cref="CountsSteps"/>).
/// </summary>
/// <remarks>
/// <para>
/// A step is what the counted build counts (Machine.Counts.cs) where the work of a reading is: a rule
/// a reader by methods enters, a remembered answer included, and a call an engine makes or a failure
/// it goes back from. One definition, so that the counted build is what measures a limit before it is
/// set: a reading that the counted build says entered <c>n</c> rules takes <c>n</c> steps. The walks
/// up an engine's calls to ask whether a rule stands again are not steps here; the calls bound them.
/// </para>
/// <para>
/// The count is on the failure (<c>Failure.StepsLeft</c>), which goes wherever a reading goes, and
/// counts down from one past the limit, so that each step is one decrement and one compare with
/// nought. A failure nothing has counted on holds nought, and the first reading made on it begins the
/// count from the parse's limits; every reading made on the same failure after that — the rest of a
/// divided engine, a reading carried onto a stack of its own — goes on with it. The tokenizer hands one
/// count from each token it measures to the next, so that the tokenizing of a text is one pass.
/// </para>
/// <para>
/// Nothing of it is written where the author did not ask: the parser of a grammar without
/// <c>MaxSteps</c> is the parser it always was.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>Whether this machine counts its steps against <c>ParserLimits.MaxSteps</c>.</summary>
	internal bool CountsSteps => _settings.CountsSteps;

	/// <summary>Writes one step: the count goes down, and the step that brings it to nought throws.</summary>
	/// <param name="writer">Where the step is being written.</param>
	/// <param name="failure">The failure as the code there names it.</param>
	/// <param name="kind">Which kind of point it is, where the count is held to a budget of work (Machine.Fuel.cs).</param>
	void TakeStep(Writer writer, string failure = "failure", string kind = "step")
	{
		if (!CountsSteps)
			return;

		if (Fuels)
		{
			Spend(writer, kind, "1", failure);

			return;
		}

		writer.Line($"if (--{failure}.StepsLeft == 0)");
		writer.Then($"{failure}.PassedMaxSteps();");
	}

	/// <summary>
	/// Writes the beginning of the count, where a reading begins: from the limits the failure carries, and
	/// otherwise the class's, which the failure then carries too. Nothing where a count is already going.
	/// </summary>
	/// <param name="writer">Where the reading's entry is being written.</param>
	/// <param name="failure">The failure as the code there names it.</param>
	void BeginSteps(Writer writer, string failure = "failure")
	{
		if (!CountsSteps)
			return;

		if (Fuels)
		{
			writer.Line($"{failure}.BeginFuel({FuelLength});");

			return;
		}

		writer.Line($"{failure}.BeginSteps({failure}.Limits ??= Limits);");
	}
}
