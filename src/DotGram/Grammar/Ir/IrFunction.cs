using System;
using System.Collections.Generic;
using System.Globalization;

namespace DotGram.Grammar.Ir;

/// <summary>
/// One rule (or one specialization of one) as a function from a position to the position its
/// reading ends at, or to a failure.
/// </summary>
/// <remarks>
/// <para>
/// The tree a function's body is (<see cref="IrStmt"/>) says what a reader of the rule does, step
/// by step, in no language: which input it tests, what it calls, what it keeps, where a reading can
/// be asked for another answer and what is said where it is refused. A printer writes the steps
/// down in its language and decides none of them; an evaluator runs them as they stand. What only
/// one language's text needs — a number, a name, how a test is spelled — is not in the tree.
/// </para>
/// <para>
/// A reading that is asked for another answer is run again, not resumed: the decisions it took are
/// on a tape (<see cref="IrStmt.Replay"/>), the last one that can still move is moved, and the body
/// reads the tape back up to it. So no step outlives the call it was made in.
/// </para>
/// <para>
/// Nothing in the generator makes the tree or prints from it yet: its readers are still written as
/// text. The types stand here, with the stages that read a grammar and apart from any language's
/// emitter, so that what lowers a plan into the tree and what prints it meet in one set of types.
/// </para>
/// </remarks>
sealed class IrFunction(int index, string name)
{
	public int    Index { get; } = index;
	public string Name  { get; } = name;

	public IrStmt Body { get; set; } = new IrStmt.Block([]);

	/// <summary>The slot whose value is the function's when it has read, or null where its value is the text it read.</summary>
	public IrSlot? Result { get; set; }

	public int SlotCount { get; set; }

	/// <summary>Whether a reading of it can leave a decision on the tape.</summary>
	public bool Decides { get; set; }

	/// <summary>Whether everything in its body was lowered.</summary>
	public bool Complete { get; set; } = true;

	/// <summary>
	/// The slot the strength it is read at is put in when it is called, for a rule written with binding powers
	/// (<see cref="IrStmt.Call.Strength"/>); null for every other.
	/// </summary>
	public IrSlot? Strength { get; set; }

	/// <summary>
	/// For a function that reads a publication, which of the grammar's readings it is read in (the rules a publication
	/// rebinds with <c>with</c>): what an <see cref="IrStmt.Reading"/> under it asks. 0 for every other.
	/// </summary>
	public int Reading { get; set; }
}

/// <summary>
/// A piece of host code the grammar handed over, kept as written and called by number.
/// </summary>
/// <param name="Id">Its number: the rank of where it was written in the grammar.</param>
/// <param name="IsGuard">A <c>when</c>, which answers yes or no; otherwise a construction, which builds a value.</param>
/// <param name="Text">The host's text, opaque here.</param>
/// <param name="At">Where it was written in the grammar.</param>
/// <param name="Parameters">The captures it names, in the order the rule declares them.</param>
/// <param name="Rule">The rule it was written in.</param>
sealed record IrFragment(int Id, bool IsGuard, string Text, int At, IReadOnlyList<string> Parameters, string Rule)
{
	/// <summary>
	/// Whether the text names what the parser supplies — its context or its own state — which no
	/// record of a reading holds: what reads it is read again on every replay, never gone past.
	/// </summary>
	public bool NamesParser { get; init; }

	public string Name => (IsGuard ? "g" : "c") + Id.ToString(CultureInfo.InvariantCulture);
}
