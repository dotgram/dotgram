using System;
using System.Globalization;

namespace DotGram.Grammar.Ir;

/// <summary>
/// What a slot holds, which is also what may be done to it.
/// </summary>
enum IrSlotKind
{
	/// <summary>A position in the input. Assigned once in its lifetime.</summary>
	Position,

	/// <summary>A text read from the input or what a construction built. Assigned once in its lifetime.</summary>
	Value,

	/// <summary>The values a repetition gathered, in order: added to, and cut back where a turn is undone.</summary>
	List,

	/// <summary>
	/// A position a repetition's turns each write again: the ends of a text bound inside a
	/// repetition. Not assigned once; nor is the strength a turn of a rule with binding powers leaves the
	/// next as its ceiling, a number it writes again the same way.
	/// </summary>
	Rebound,

	/// <summary>
	/// The value so far of a rule that comes back to itself on its left: written by its base, and again by
	/// each turn of the loop over its tails, which takes it first. Not assigned once; put back where a turn
	/// is undone, as any slot a turn writes is.
	/// </summary>
	Folded,
}

/// <summary>
/// A named place a function keeps something in. Its lifetime is the <see cref="IrStmt.Scope"/>
/// that declares it: it holds nothing each time that scope is entered.
/// </summary>
/// <remarks>
/// A slot is assigned once in a lifetime, and the lifetimes are short: a scope stands inside the
/// region a reading is run again in and inside a repetition's turn, and an alternative or a turn
/// that fails puts back the slots it is told to (<see cref="IrStmt.Choice.Resets"/>). So a printer
/// needs no record of what was written to undo it. Three kinds are written more than once and say so
/// (<see cref="IrSlotKind.List"/>, <see cref="IrSlotKind.Rebound"/>, <see cref="IrSlotKind.Folded"/>).
/// </remarks>
sealed class IrSlot(int index, string name, IrSlotKind kind, string? type)
{
	public int        Index { get; } = index;
	public string     Name  { get; } = name;
	public IrSlotKind Kind  { get; } = kind;

	/// <summary>The host's spelling of what it holds, where the grammar gave one; otherwise null.</summary>
	public string? Type { get; } = type;

	public override string ToString()
	{
		return "s" + Index.ToString(CultureInfo.InvariantCulture) + "_" + Name;
	}
}

/// <summary>What an assignment or an argument reads.</summary>
abstract record IrExpr
{
	/// <summary>The position the reading stands at.</summary>
	public sealed record Position : IrExpr
	{
		public static readonly Position Instance = new();
	}

	/// <summary>What a slot holds; nothing where it was never assigned.</summary>
	public sealed record Slot(IrSlot Of) : IrExpr;

	/// <summary>
	/// The input from the position a slot holds to where the reading stands: a borrow of the input,
	/// which lives as long as the input does and no longer.
	/// </summary>
	public sealed record Text(IrSlot From) : IrExpr;

	/// <summary>The values a list slot gathered, as a sequence; an empty one where nothing was ever added, never nothing.</summary>
	public sealed record Items(IrSlot Of) : IrExpr;

	public sealed record Number(int Value) : IrExpr;

	/// <summary>How many input items stand between the positions two slots hold; none where they hold nothing.</summary>
	public sealed record Length(IrSlot From, IrSlot To) : IrExpr;
}
