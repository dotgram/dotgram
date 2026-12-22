using System;
using System.Globalization;

using DotGram.Grammar.Ir;

namespace DotGram.Ir.Prototype;

/// <summary>
/// What a tree is held to whoever lowered it: the promises an evaluator and a printer read it by
/// that are a matter of its shape, and so can be told without running it.
/// </summary>
/// <remarks>
/// <para>
/// The evaluator holds what a tree means, by running it against the generated parser. That says
/// nothing of a tree no input of a test reaches, and nothing of a field a reading happens not to
/// depend on — and a printer that writes one language's text from a tree can print the right text
/// from a tree that is wrong for every other printer. These are the promises every reader of a
/// tree relies on, checked of the whole tree:
/// </para>
/// <list type="bullet">
/// <item>
/// A slot is read and written only inside the scope that declares it, and by what its kind allows.
/// No scope declares a slot that a scope around it declares already: a slot has one lifetime at a
/// time. (Two parts that are never read together may declare the same one, as a part a choice told
/// apart by the next item reads under two of its groups does.)
/// </item>
/// <item>
/// An alternative, a turn, a look and braces put back every slot written inside them: the list
/// each carries names all of them, less those whose lifetime is inside it.
/// </item>
/// <item>A set is named by a number of the program's list, or by one of the two that name none.</item>
/// <item>A call is of a function of the program, and hands its value to a slot that can take it.</item>
/// <item>
/// A choice has a list of slots to put back for each alternative; one told apart by the next
/// item says what each alternative begins with and is not open; only an open one reads its
/// alternatives again.
/// </item>
/// <item>A run of literals is said by its last, and narrowed only by what its literals begin with.</item>
/// <item>
/// A function says that it leaves a decision on the tape exactly where its body can, and then
/// its body is the region it is read again in.
/// </item>
/// <item>A function that holds what the tree does not lower says it is not whole.</item>
/// </list>
/// </remarks>
static class IrVerifier
{
	/// <summary>What is wrong with a program's trees, each fault a sentence that names its function; empty where nothing is.</summary>
	public static List<string> Faults(IrProgram program)
	{
		var faults  = new List<string>();
		var known   = new HashSet<IrFunction>(program.Functions, ReferenceEqualityComparer.Instance);
		var entries = new HashSet<IrFunction>(program.Entries.Values, ReferenceEqualityComparer.Instance);

		for (var i = 0; i < program.Functions.Count; i++)
			if (program.Functions[i].Index != i)
				faults.Add($"{program.Functions[i].Name}: stands at {Number(i)} and says {Number(program.Functions[i].Index)}.");

		foreach (var entry in entries)
			if (!known.Contains(entry))
				faults.Add($"{entry.Name}: an entry that is no function of the program.");

		var ids = new HashSet<int>();

		foreach (var fragment in program.Fragments)
			if (!ids.Add(fragment.Id))
				faults.Add($"{fragment.Name}: two fragments of one number.");

		foreach (var function in program.Functions)
			new Walk(program, function, known, faults).Run(entries.Contains(function));

		return faults;
	}

	static string Number(int value)
	{
		return value.ToString(CultureInfo.InvariantCulture);
	}

	/// <summary>One function's tree, walked once with the scopes that stand open.</summary>
	sealed class Walk(IrProgram program, IrFunction function, HashSet<IrFunction> known, List<string> faults)
	{
		/// <summary>The slots of the scopes the walk stands inside.</summary>
		readonly HashSet<IrSlot> _open = new(ReferenceEqualityComparer.Instance);

		/// <summary>Every slot a scope of the function declares, by its number.</summary>
		readonly Dictionary<int, IrSlot> _declared = [];

		bool _opaque;

		public void Run(bool entry)
		{
			// The strength a function with binding powers is read at stands open throughout: its call hands it in.
			if (function.Strength is { } strength)
			{
				Declare(strength);

				if (strength.Kind != IrSlotKind.Position)
					Fault($"is read at a strength held in {strength}, which holds no number");
			}

			Visit(function.Body);

			if (function.Result is { } result && !(_declared.TryGetValue(result.Index, out var held) && ReferenceEquals(held, result)))
				Fault($"its value is in {result}, which no scope of it declares");

			if (_opaque && function.Complete)
				Fault("holds what the tree does not lower and says it is whole");

			var decides = IrLowering.Decides(function.Body);

			// Nothing calls an entry, so what it leaves on the tape is nobody's to move: it says it leaves nothing.
			if (!entry && decides != function.Decides)
				Fault(decides ? "can leave a decision on the tape and says it cannot" : "says it leaves a decision on the tape, and nothing in it can");

			if (decides && function.Body is not IrStmt.Replay)
				Fault("can leave a decision on the tape, and its body is not the region it is read again in");
		}

		void Fault(string what)
		{
			faults.Add($"{function.Name}: {what}.");
		}

		void Visit(IrStmt stmt)
		{
			switch (stmt)
			{
				case IrStmt.Scope scope:
				{
					var opened = scope.Slots.Where(Declare).ToList();

					Visit(scope.Body);

					foreach (var slot in opened)
						_open.Remove(slot);

					return;
				}

				case IrStmt.MatchSet set:
					Set(set.Expected, "a set of characters");
					break;

				case IrStmt.MatchText text:
					Set(text.Expected, "a text");

					if (text.Run is { } run)
						Ran(text, run);

					break;

				case IrStmt.MatchSame same:
					Set(same.Expected, "a text read again");
					Position(same.From, "a text read again");
					Position(same.To, "a text read again");
					break;

				case IrStmt.MatchEnd end:
					Set(end.Expected, "the end of the input");
					break;

				case IrStmt.Call call:
					Called(call);
					break;

				case IrStmt.Choice choice:
					Chosen(choice);
					break;

				case IrStmt.Repeat repeat:
					Repeated(repeat);
					break;

				case IrStmt.Look look:
					Set(look.Expected, "a look", nothing: true);
					PutBack(look.Body, look.Resets, "a look");
					break;

				case IrStmt.Commit commit:
					PutBack(commit.Body, commit.Resets, "braces");
					break;

				case IrStmt.Assign assign:
					Used(assign.Slot, "an assignment");
					Read(assign.Value);

					if (assign.Slot.Kind == IrSlotKind.List)
						Fault($"assigns {assign.Slot}, which is added to");

					break;

				case IrStmt.Append append:
					Used(append.List, "an addition");
					Read(append.Value);

					if (append.List.Kind != IrSlotKind.List)
						Fault($"adds to {append.List}, which is no list");

					break;

				case IrStmt.Guard guard:
					Set(guard.Expected, "a guard");
					Asked(guard.Fragment, guard.Arguments, isGuard: true);
					break;

				case IrStmt.Construct build:
					Used(build.Into, "a construction");
					Asked(build.Fragment, build.Arguments, isGuard: false);

					if (build.Into.Kind is not (IrSlotKind.Value or IrSlotKind.Folded))
						Fault($"builds into {build.Into}, which holds no value");

					break;

				case IrStmt.Climb climb:
					if (!ReferenceEquals(climb.Strength, function.Strength))
						Fault($"tries an operator at the strength of {climb.Strength}, which is not the one it is read at");

					if (climb.Ceiling is { } ceiling)
						Position(ceiling, "an operator's ceiling");

					break;

				case IrStmt.Opaque:
					_opaque = true;
					break;
			}

			foreach (var child in stmt.Children)
				Visit(child);
		}

		/// <summary>A slot a scope declares, held to what a declaration promises; whether the scope is the one that opens it.</summary>
		bool Declare(IrSlot slot)
		{
			if (_declared.TryGetValue(slot.Index, out var other) && !ReferenceEquals(other, slot))
				Fault($"declares {slot} and {other} under one number");

			if (slot.Index < 0 || slot.Index >= function.SlotCount)
				Fault($"declares {slot} outside the {Number(function.SlotCount)} slots it says it has");

			_declared[slot.Index] = slot;

			if (_open.Add(slot))
				return true;

			Fault($"declares {slot} inside a scope that declares it already");

			return false;
		}

		void Used(IrSlot slot, string by)
		{
			if (!_open.Contains(slot))
				Fault($"{by} names {slot} outside the scope that declares it");
		}

		void Position(IrSlot slot, string by)
		{
			Used(slot, by);

			if (slot.Kind is not (IrSlotKind.Position or IrSlotKind.Rebound))
				Fault($"{by} takes a position from {slot}, which holds none");
		}

		void Read(IrExpr expr)
		{
			switch (expr)
			{
				case IrExpr.Slot slot:
					Used(slot.Of, "a reading");
					break;

				case IrExpr.Text text:
					Position(text.From, "a text");
					break;

				case IrExpr.Items items:
					Used(items.Of, "a reading");

					if (items.Of.Kind != IrSlotKind.List)
						Fault($"reads the items of {items.Of}, which is no list");

					break;

				case IrExpr.Length length:
					Position(length.From, "a length");
					Position(length.To, "a length");
					break;
			}
		}

		/// <summary>A set's number: one of the program's, or one of the two that name none where the place may record nothing.</summary>
		void Set(int expected, string by, bool nothing = false, bool unrecorded = true)
		{
			if (expected >= 0 && expected < program.Expected.Count)
				return;

			if (expected == IrStmt.Unrecorded && unrecorded || expected == IrStmt.Nothing && nothing)
				return;

			Fault($"{by} names the set {Number(expected)}, which the program's {Number(program.Expected.Count)} do not hold");
		}

		void Asked(IrFragment fragment, IReadOnlyList<IrExpr> arguments, bool isGuard)
		{
			if (fragment.IsGuard != isGuard)
				Fault(isGuard ? $"asks {fragment.Name}, which builds" : $"builds with {fragment.Name}, which answers");

			if (!program.Fragments.Contains(fragment))
				Fault($"calls {fragment.Name}, which is no fragment of the program");

			if (arguments.Count != fragment.Parameters.Count)
				Fault($"hands {fragment.Name} {Number(arguments.Count)} values for its {Number(fragment.Parameters.Count)} names");

			foreach (var argument in arguments)
				Read(argument);
		}

		void Called(IrStmt.Call call)
		{
			if (!known.Contains(call.Target))
				Fault($"calls {call.Target.Name}, which is no function of the program");

			Set(call.RefusesWith, "a call's choice");
			Set(call.Over, "what a call's choice is said over");
			Set(call.Says, "a call's own words");
			Set(call.Names, "a call's name");

			if (call.Over >= 0 && call.RefusesWith < 0)
				Fault($"a call of {call.Target.Name} says a set over another it does not say");

			if (call.Unless is { } unless)
				Unless(unless);

			// A function with binding powers is handed a strength; any other, none.
			if ((call.Strength >= 0) != (call.Target.Strength is not null))
				Fault(call.Strength >= 0 ? $"hands {call.Target.Name} a strength it is not read at" : $"calls {call.Target.Name} at no strength");

			if (call.Into is not { } into)
				return;

			Used(into, "a call");

			if (call.Appends != (into.Kind == IrSlotKind.List))
				Fault(call.Appends ? $"a call adds to {into}, which is no list" : $"a call assigns {into}, which is added to");
		}

		void Unless(IrUnless unless)
		{
			Set(unless.Without, "a guarded group", unrecorded: false);
			Asked(unless.Fragment, unless.Arguments, isGuard: true);
		}

		void Chosen(IrStmt.Choice choice)
		{
			var count = choice.Alternatives.Count;

			if (count == 0)
				Fault("a choice of nothing");

			if (choice.Resets.Count != count)
			{
				Fault($"a choice of {Number(count)} puts back for {Number(choice.Resets.Count)}");

				return;
			}

			for (var i = 0; i < count; i++)
				PutBack(choice.Alternatives[i], choice.Resets[i], "an alternative");

			if (choice.Retries && !choice.Resumable)
				Fault("a closed choice reads its alternatives again");

			if (choice.Dispatch is { } dispatch)
			{
				if (dispatch.Begins.Count != count)
					Fault($"a choice of {Number(count)} told apart says what {Number(dispatch.Begins.Count)} begin with");

				if (dispatch.Called < -1 || dispatch.Called >= count)
					Fault($"a choice of {Number(count)} is read by the call of its alternative {Number(dispatch.Called)}");

				if (choice.Resumable)
					Fault("a choice told apart by the next item stays open");

				if (choice.Gate is not null)
					Fault("a choice is told apart and behind a door at once");

				Set(dispatch.Otherwise, "a choice told apart", unrecorded: false);

				if (dispatch.Unless is { } unless)
					Unless(unless);

				if (dispatch.Past is { } seam)
					Visit(seam);
			}

			if (choice.Gate is { } gate)
				Set(gate.Expected, "a choice's door", unrecorded: false);
		}

		void Repeated(IrStmt.Repeat repeat)
		{
			PutBack(repeat.Body, repeat.Resets, "a turn");
			Read(repeat.Min);

			if (repeat.Max is { } most)
				Read(most);

			if (repeat.Min is IrExpr.Number { Value: < 0 })
				Fault("a repetition of fewer turns than none");

			if (repeat is { Min: IrExpr.Number fewest, Max: IrExpr.Number greatest } && greatest.Value < fewest.Value)
				Fault($"a repetition of at least {Number(fewest.Value)} turns and at most {Number(greatest.Value)}");

			Set(repeat.DoorShort, "a repetition's door");
			Set(repeat.Short, "a repetition short of its turns");

			if (repeat.Door is null && (repeat.DoorShort >= 0 || repeat.DoorQuietOnly))
				Fault("a repetition says of a door it does not have");
		}

		void Ran(IrStmt.MatchText last, IrRun run)
		{
			Set(run.All, "a run of literals", unrecorded: false);

			if (run.Texts.Count == 0 || !string.Equals(run.Texts[^1], last.Text, StringComparison.Ordinal))
				Fault($"a run of literals is said by '{last.Text}', which is not its last");

			var longest = int.MaxValue;

			foreach (var (prefix, expected) in run.Narrowed)
			{
				Set(expected, "a run of literals", unrecorded: false);

				if (prefix.Length == 0 || !run.Texts.Any(text => text.StartsWith(prefix, StringComparison.Ordinal)))
					Fault($"a run of literals is narrowed by '{prefix}', which none of them begins with");

				if (prefix.Length > longest)
					Fault($"a run of literals is narrowed by '{prefix}' after a shorter one");

				longest = prefix.Length;
			}
		}

		/// <summary>
		/// What a part that fails is to leave as it found it: every slot written inside it is in its list,
		/// but those a scope inside it declares, which hold nothing once it is left.
		/// </summary>
		void PutBack(IrStmt part, IReadOnlyList<IrSlot> resets, string of)
		{
			var written = new HashSet<IrSlot>(ReferenceEqualityComparer.Instance);

			Written(part, written);

			foreach (var slot in resets)
			{
				Used(slot, of);
				written.Remove(slot);
			}

			foreach (var slot in written.OrderBy(static one => one.Index))
				Fault($"{of} writes {slot} and does not put it back where it fails");
		}

		static void Written(IrStmt stmt, HashSet<IrSlot> into)
		{
			switch (stmt)
			{
				case IrStmt.Assign assign:              into.Add(assign.Slot); break;
				case IrStmt.Append append:              into.Add(append.List); break;
				case IrStmt.Construct build:            into.Add(build.Into); break;
				case IrStmt.Call { Into: { } taken }:   into.Add(taken); break;
			}

			foreach (var child in stmt.Children)
				Written(child, into);

			if (stmt is IrStmt.Scope scope)
				foreach (var slot in scope.Slots)
					into.Remove(slot);
		}
	}
}
