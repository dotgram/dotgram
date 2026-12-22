using System;
using System.Collections.Generic;

using DotGram.Grammar.Model;

namespace DotGram.Grammar.Ir;

/// <summary>
/// One step of a function. A step either goes on or fails; a failure is taken by the nearest
/// step around it that says what a failure inside it means, and by the function otherwise.
/// </summary>
/// <remarks>
/// A set of items a refusal names is told by its number, where a step records one: the place of
/// the set in the list whoever holds the functions keeps beside them. Two places that name the same
/// number name one set, and a reading tells two sets apart by that and not by what they list.
/// A number below zero names no set (<see cref="Unrecorded"/>, <see cref="Nothing"/>).
/// </remarks>
abstract record IrStmt
{
	/// <summary>In place of a set's number: the step records no refusal where it fails.</summary>
	public const int Unrecorded = -1;

	/// <summary>In place of a set's number: the step records a refusal where it stands, and names nothing there.</summary>
	public const int Nothing = -2;

	public virtual IEnumerable<IrStmt> Children => [];

	/// <summary>Steps in order; the first that fails fails the block.</summary>
	public sealed record Block(IReadOnlyList<IrStmt> Items) : IrStmt
	{
		public override IEnumerable<IrStmt> Children => Items;
	}

	/// <summary>A lifetime: the slots hold nothing each time the body is entered.</summary>
	public sealed record Scope(IReadOnlyList<IrSlot> Slots, IrStmt Body) : IrStmt
	{
		public override IEnumerable<IrStmt> Children => [Body];
	}

	/// <summary>One input item in (or, negated, outside) a set of ranges.</summary>
	public sealed record MatchSet(IReadOnlyList<CharRange> Ranges, bool IsNegated, int Expected) : IrStmt;

	/// <summary>
	/// A fixed run of input items. A refusal is recorded where the input first disagrees. Where it ignores
	/// case, each item of the text reads the characters the generator says it reads (<see cref="CaseFold"/>):
	/// itself and its partners in case, and never what the casing of the runtime a parser is printed for
	/// would make of the input.
	/// </summary>
	public sealed record MatchText(string Text, bool IgnoreCase, int Expected) : IrStmt
	{
		/// <summary>
		/// Where the text is the last of a run of literals a choice ends with, which records nothing of its own:
		/// the run, refused as one where this fails (<see cref="IrRun"/>). Null for any other text.
		/// </summary>
		public IrRun? Run { get; init; }
	}

	/// <summary>The input between two positions, read again here.</summary>
	public sealed record MatchSame(IrSlot From, IrSlot To, int Expected) : IrStmt;

	/// <summary>The end of the input.</summary>
	public sealed record MatchEnd(int Expected) : IrStmt;

	/// <summary>
	/// Another function, read from here. Its value goes into <paramref name="Into"/>, or is added
	/// to it where <paramref name="Appends"/>.
	/// </summary>
	public sealed record Call(IrFunction Target, IrSlot? Into, bool Appends) : IrStmt
	{
		/// <summary>
		/// The set recorded where the call was made, where the call fails: what the choice it begins the
		/// widest part of wanted there (<see cref="IrDispatch.Called"/>); -1 for none.
		/// </summary>
		public int RefusesWith { get; init; } = -1;

		/// <summary>
		/// The set the call says where it refuses at the place it was made, which <see cref="RefusesWith"/> is
		/// said over: dropped for it there; -1 for none.
		/// </summary>
		public int Over { get; init; } = -1;

		/// <summary>
		/// The rule's own words, recorded where the call was made where it fails and the furthest refusal
		/// has not passed that place: the rule refused there, having read nothing; -1 for none.
		/// </summary>
		public int Says { get; init; } = -1;

		/// <summary>
		/// The name of a rule that reads one lexeme, said where the call refused having read nothing over what
		/// the call recorded there; -1 for none.
		/// </summary>
		public int Names { get; init; } = -1;

		/// <summary>
		/// Whether what the call recorded is given back where it matched and the furthest refusal stands no further
		/// than where it ended: a rule that is scanned first, which records nothing where it matches.
		/// </summary>
		public bool GivesBack { get; init; }

		/// <summary>The guard asked before <see cref="RefusesWith"/> is recorded, where the choice has one group led by a guard (<see cref="IrUnless"/>).</summary>
		public IrUnless? Unless { get; init; }

		/// <summary>
		/// The strength a function written with binding powers is read at (<see cref="IrFunction.Strength"/>): what the
		/// operator before the call asked of its operand, 0 — everything — where nothing asked; -1 for a function of no strength.
		/// </summary>
		public int Strength { get; init; } = -1;
	}

	/// <summary>
	/// Whether an operator of a rule written with binding powers may be read here: at <paramref name="Level"/>, not
	/// weaker than the strength the function is read at, and weaker than the operand read last where
	/// <paramref name="Ceiling"/> holds one. Where it may not, the step fails and nothing is said: another reading
	/// of the operator stands further out.
	/// </summary>
	/// <param name="Ceiling">
	/// The strength the operand read last was read at, where a turn after it may not take what that operand would
	/// have taken itself; null where the rule keeps none.
	/// </param>
	public sealed record Climb(int Level, IrSlot Strength, IrSlot? Ceiling) : IrStmt;

	/// <summary>
	/// Whether the publication being read keeps what follows: <paramref name="Readings"/> holds a bit for each
	/// reading (<see cref="IrFunction.Reading"/>) that does. Where it does not, the step fails, naming nothing.
	/// </summary>
	public sealed record Reading(ulong Readings) : IrStmt;

	/// <summary>
	/// The first alternative that reads, each from where the choice began. An alternative that
	/// fails leaves nothing behind: the position and the slots of <paramref name="Resets"/> for it
	/// are put back.
	/// </summary>
	/// <param name="Resumable">
	/// Whether the alternatives after the one that read stay open: the choice writes its decision
	/// on the tape, and a failure after it may ask it for the next one.
	/// </param>
	public sealed record Choice(
		IReadOnlyList<IrStmt> Alternatives, IReadOnlyList<IReadOnlyList<IrSlot>> Resets, bool Resumable) : IrStmt
	{
		/// <summary>
		/// Where the alternatives begin apart: the one the next input item begins is the only one
		/// read, and where it begins none the choice says one set of its own and nothing is tried.
		/// </summary>
		public IrDispatch? Dispatch { get; init; }

		/// <summary>
		/// What the next input item must begin for the alternatives to be tried at all: where it begins
		/// none, the set is recorded and the choice fails (or, an optional's door, the set is noted and the
		/// choice reads nothing).
		/// </summary>
		public IrGate? Gate { get; init; }

		/// <summary>
		/// Whether an alternative that fails is read again in place with each of its own decisions that
		/// can still move before the choice moves on — the last alternative too, before the choice
		/// fails. Only of a choice that is <paramref name="Resumable"/>; a closed one is read once through.
		/// </summary>
		public bool Retries { get; init; }

		/// <summary>Whether that reading again stops building after the second decision it gives back (<see cref="Replay.Defers"/>).</summary>
		public bool Defers { get; init; }

		public override IEnumerable<IrStmt> Children => Alternatives;
	}

	/// <summary>
	/// As many turns of the body as read, between two bounds. A turn that fails is undone as an
	/// alternative is, and a turn that read nothing is the last.
	/// </summary>
	/// <param name="Resumable">
	/// Whether each turn past the least may be given back: every such turn writes a decision on
	/// the tape, taken or not.
	/// </param>
	public sealed record Repeat(
		IrStmt Body, IrExpr Min, IrExpr? Max, IReadOnlyList<IrSlot> Resets, bool Resumable) : IrStmt
	{
		/// <summary>
		/// What a turn past the least must begin with to be tried at all: behind a shut door no
		/// turn is read and nothing of it is said.
		/// </summary>
		public IReadOnlyList<CharRange>? Door { get; init; }

		/// <summary>Whether the door is shut only once the least turns are read (otherwise at every turn).</summary>
		public bool DoorPastLeast { get; init; } = true;

		/// <summary>Whether the door is shut on the reading that records nothing alone: the reading that records tries the turn anyway.</summary>
		public bool DoorQuietOnly { get; init; }

		/// <summary>What is recorded where the door shuts below the least turns; -1 for nothing.</summary>
		public int DoorShort { get; init; } = -1;

		/// <summary>Whether the reading that records nothing writes down how far it got where <see cref="DoorShort"/> is said.</summary>
		public bool DoorShortFurthest { get; init; } = true;

		/// <summary>
		/// What is noted where the door shuts on a fold's loop, the turns of which are the operators of a rule that
		/// comes back to itself on its left: what could have gone on there; -1 for nothing. Noted, not failed on.
		/// </summary>
		public int Tails { get; init; } = -1;

		/// <summary>Whether the reading that records nothing writes down how far it got where <see cref="Tails"/> is noted.</summary>
		public bool TailsFurthest { get; init; } = true;

		/// <summary>
		/// What is recorded where the turns stop at the most short of the fewest, a count whose bounds crossed
		/// as they were read: one more turn was wanted; -1 for nothing.
		/// </summary>
		public int Short { get; init; } = -1;

		/// <summary>
		/// Whether a turn that fails is read again in place with each of its own decisions that can still
		/// move before it is given up — every turn, below the fewest too, and whether or not the
		/// repetition is <paramref name="Resumable"/>.
		/// </summary>
		public bool Retries { get; init; }

		/// <summary>Whether that reading again stops building after the second decision it gives back (<see cref="Replay.Defers"/>).</summary>
		public bool Defers { get; init; }

		public override IEnumerable<IrStmt> Children => [Body];
	}

	/// <summary>
	/// Whether the body reads here, or (not positive) whether it does not. Nothing of it is kept:
	/// the position is put back, nothing is built inside, no refusal inside is recorded and no
	/// decision made inside is left on the tape.
	/// </summary>
	public sealed record Look(bool IsPositive, IrStmt Body, IReadOnlyList<IrSlot> Resets, int Expected) : IrStmt
	{
		public override IEnumerable<IrStmt> Children => [Body];
	}

	/// <summary>
	/// The body's first reading, and no other: the decisions made inside are taken off the tape
	/// once it has read. Before that it is its own replay region.
	/// </summary>
	public sealed record Commit(IrStmt Body, IReadOnlyList<IrSlot> Resets) : IrStmt
	{
		/// <summary>Whether its own reading again stops building after the second decision it gives back (<see cref="Replay.Defers"/>).</summary>
		public bool Defers { get; init; }

		public override IEnumerable<IrStmt> Children => [Body];
	}

	/// <summary>
	/// A replay region: where the body fails and a decision written on the tape since it began
	/// can still be moved on, the last such decision is, and the body is run again from where it
	/// began — with the same decisions before that one, read back from the tape.
	/// </summary>
	public sealed record Replay(IrStmt Body) : IrStmt
	{
		/// <summary>
		/// Whether, once it has given a decision back twice, the region reads on without building —
		/// and where a reading then stands, reads it once more to build it, with what that reading
		/// says of a refusal taken back: so a refused list builds its first two attempts and no more.
		/// </summary>
		public bool Defers { get; init; }

		public override IEnumerable<IrStmt> Children => [Body];
	}

	public sealed record Assign(IrSlot Slot, IrExpr Value) : IrStmt;

	public sealed record Append(IrSlot List, IrExpr Value) : IrStmt;

	/// <summary>A question to the host. No: a refusal is recorded and the step fails.</summary>
	public sealed record Guard(IrFragment Fragment, IReadOnlyList<IrExpr> Arguments, int Expected) : IrStmt;

	/// <summary>
	/// The host builds a value. Runs where the reading stands when it is reached, each time it is
	/// reached, and not at all inside a <see cref="Look"/>.
	/// </summary>
	public sealed record Construct(IrFragment Fragment, IReadOnlyList<IrExpr> Arguments, IrSlot Into) : IrStmt;

	/// <summary>
	/// A part of the reading the tree does not hold as steps of its own, said by what it is. Counted,
	/// and read by nothing that has not been told what stands behind it: an evaluator and a printer
	/// refuse a function that holds one.
	/// </summary>
	public sealed record Opaque(string What) : IrStmt;
}

/// <summary>What each alternative of a choice begins with, and the set said where the input begins none of them.</summary>
sealed record IrDispatch(IReadOnlyList<IReadOnlyList<CharRange>> Begins, int Otherwise)
{
	/// <summary>
	/// The alternative read where the next item begins none of the others, by the call it begins with,
	/// which tests the item itself; -1 where every alternative is tested.
	/// </summary>
	public int Called { get; init; } = -1;

	/// <summary>The guard asked before <see cref="Otherwise"/> is recorded, where one group is a single alternative led by a guard.</summary>
	public IrUnless? Unless { get; init; }

	/// <summary>
	/// The seam every alternative begins with, where the item told apart is the one past it: read once to look, the
	/// position put back, and the alternative chosen read whole, seam and all. <see cref="Otherwise"/> is said past
	/// the seam. Null where the item told apart is the next one.
	/// </summary>
	public IrStmt? Past { get; init; }
}

/// <summary>
/// The guard of the one group of a dispatched choice that a guard leads, asked where the choice is refused:
/// where it would not let its group read, what the choice wanted without that group is said instead.
/// Asked only where the refusal is recorded, so the quiet reading never asks it.
/// </summary>
sealed record IrUnless(IrFragment Fragment, IReadOnlyList<IrExpr> Arguments, int Without);

/// <summary>
/// A run of literals a choice ends with, refused as one where its last fails: at the deepest character any of
/// them agrees with, naming those still agreeing there.
/// </summary>
/// <param name="Texts">The literals of the run, in the order of the choice.</param>
/// <param name="All">The set said where none agrees with the first character: every literal of the run.</param>
/// <param name="Narrowed">
/// The set said where the input agrees with a prefix, longest first: for each prefix that some literal of
/// the run begins with, the literals that begin with it. The prefix the input agrees with furthest is the
/// one said; a refusal is recorded past it.
/// </param>
sealed record IrRun(IReadOnlyList<string> Texts, int All, IReadOnlyList<(string Prefix, int Expected)> Narrowed);

/// <summary>A choice's door: what the next item must begin, the set said where it does not, and whether that ends the choice as nothing read.</summary>
sealed record IrGate(IReadOnlyList<CharRange> Begins, int Expected, bool Empty);
