using System;
using System.Collections.Generic;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// What `recover` compiles to, and what it leaves for the report afterwards.
/// </summary>
/// <remarks>
/// A repetition marked <c>recover</c> is a repetition with a second way of finishing a
/// turn: the continuation failed, the element failed, and the parse walks to the next place the grammar says
/// one can start rather than ending the run there (docs/syntax.md §8.2). That is a
/// different machine from an ordinary repetition and reads as one, which is why it is here
/// rather than beside it — along with the entries it leaves behind and the hook they are
/// reported through once the parse has been accepted.
/// </remarks>
sealed partial class Machine
{
	/// <summary>
	/// Where a step of a <c>yield</c> recovers, the end of the input said before what its element wanted:
	/// the collection's parse tries what follows the repetition first, and a yield's collection is the
	/// whole input, so where the element was refused where its turn began, the end of the input would have
	/// fit there too (§8.2) — once the repetition holds as many elements as it must. Null for any other.
	/// </summary>
	/// <param name="began">The C# of where the element's turn began.</param>
	string? YieldEnded(RecoveryPlan recovery, string began, string expecting)
	{
		if (!recovery.Recovery.YieldStep)
			return null;

		// The step reads one element and must; the collection's own fewest is the publication's.
		var least = _graph.Publications.FirstOrDefault(one => one.Kind == Parsing.PublishKind.Yield && one.Rule.Equals(recovery.Rule))?.YieldMinimum ?? 0;

		return $"if (failure.Position == {began}{(least > 0 ? $" && failure.RecoveryOrdinal >= {least}" : "")}) " +
			$"{expecting} = Continued_DotGram(new string[] {{ \"{EndOfInputSaid}\" }}, null, {expecting});";
	}

	int CompileRecoveringRepeat(
		Node.Repeat repeatNode, RecoveryPlan recovery, int next, FollowSets.Continuation following)
	{
		var (body, min, max) = repeatNode;
		if (recovery.Recovery.YieldStep) max = 1;

		if (max == 0)
			return next;

		var exit      = Reserve(out var atExit);
		var loop      = Reserve(out var atLoop);
		var attempt   = Reserve(out var atAttempt);
		var recovered = Reserve(out var atRecovered);
		var synced    = Reserve(out var atSynced);
		var advance   = Reserve(out var atAdvance);
		var scan      = Reserve(out var atScan);
		var asked     = Reserve(out var atAsked);
		var after     = Reserve(out var atAfter);
		var entry     = Reserve(out var atEntry);

		// Its own locals (RecoveryLocals): a recovering repetition inside the element of another,
		// or one in the synchronization it looks for, keeps to its own.
		// Numbered by the place it is compiled at rather than by the plan: a repetition compiled at
		// two places is two sets of them.
		_walksTurns = true;

		var id        = _recoveringStates.Count;
		var again     = Reenters(repeatNode);
		_recoveringStates.Add((recovery, asked, again));
		var inner     = Compile(
			body, after,
			new FollowSets.Continuation(
				FirstSets.Of(body, _graph).Or(following.Plain), FirstSets.First.All));
		var sync      = Compile(recovery.Recovery.Sync, synced, FollowSets.Continuation.All);

		// An element that ends where it began once the fewest are read ends the repetition (EndsWhenStill);
		// one short of them is counted as any other. The count's entry says
		// where the turn being read began. A run an element read may still be given back once it is
		// taken, which comes back into its turn: each turn is then counted as the general loop counts
		// it, so that coming back puts back where it began (StandingTurn).
		var stands = max != 1 && FirstSets.StandsStill(body, _graph);
		var began  = stands ? ", p" : "";

		if (stands)
		{
			_usesTurns         = true;
			_usesStandingTurns = true;
		}

		atEntry.Line("var repeatIndex = entries.Count;");
		atEntry.Line($"entries.Add(new ParserEntry(ParserEntry.Repeat, 0, p, call, atomic, repeat, lookahead, 0{began}));");
		atEntry.Line("repeat = repeatIndex;");
		atEntry.Line($"goto {Label(atEntry, loop)};");

		atLoop.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
		atLoop.Line("var repeating = entries[repeat];");

		// What stood at the place the turn begins, before the continuation and the element are
		// tried there: what is recorded at that place since is theirs. Where the repetition can be
		// read again inside its own element, a record of the turn on the arena instead of in the
		// locals, which a reading inside would run over: what stood here, and how far the reading
		// this one is inside had got, which this turn's count is about to begin afresh over.
		if (again)
			atLoop.Line(
				$"entries.Add(new ParserEntry(ParserEntry.Turn, {id}, failure.Position, {TiedHere}, " +
				$"reach{id}, repeat, lookahead, 0));");
		else if (recovery.Recovery.Explains)
			atLoop.Line($"stood{id} = failure.Position; tied{id} = {TiedHere};");

		if (max is { } limit)
			atLoop.Line($"if (repeating.Value >= {limit}) goto {Label(atLoop, exit)};");

		atLoop.Line($"if (repeating.Value >= {min})");
		atLoop.Then($"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(atLoop, attempt)}, p, call, atomic, repeat, lookahead, 0));");
		atLoop.Line($"if (repeating.Value >= {min}) goto {Label(atLoop, exit)};");
		atLoop.Line($"goto {Label(atLoop, attempt)};");

		atAttempt.Line("reach = p;");

		// The continuation tried since the turn began is the enclosing reading's too: how far it
		// got goes into the record before this turn's count begins. The record is on top: the
		// way to here was pushed over it and has been taken.
		if (again)
		{
			atAttempt.Line("var turnAt = entries[entries.Count - 1];");
			atAttempt.Line("global::System.Diagnostics.Debug.Assert(turnAt.Kind == ParserEntry.Turn);");
			atAttempt.Line($"if (reach{id} > turnAt.AtomicIndex)");
			atAttempt.Then(
				$"entries[entries.Count - 1] = new ParserEntry(ParserEntry.Turn, {id}, turnAt.Position, turnAt.CallIndex, " +
				$"reach{id}, turnAt.RepeatIndex, turnAt.LookaheadIndex, 0);");
		}

		atAttempt.Line($"reach{id} = p;");

		// Where the turn's mark stands, in the repetition's own entry, whose state nothing else reads:
		// the end of the turn goes to it, and to the record below it, without searching (TurnMarked).
		atAttempt.Line("var markedAt = entries.Count;");
		atAttempt.Line($"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(atAttempt, asked)}, p, call, atomic, repeat, lookahead, 0));");
		atAttempt.Line("var marking = entries[repeat];");
		atAttempt.Line(
			"entries[repeat] = new ParserEntry(ParserEntry.Repeat, markedAt, marking.Position, marking.CallIndex, " +
			"marking.AtomicIndex, marking.RepeatIndex, marking.LookaheadIndex, marking.Value, marking.RuleIndex);");
		atAttempt.Line($"goto {Label(atAttempt, inner)};");

		atAsked.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
		// The continuation has already failed. Any remaining input belongs to a bad
		// element, even if its first token did not match. Empty EOF cannot recover:
		// a required element or continuation is missing, and scanning would not advance.
		atAsked.Line($"if ({Short(1)}) {{ expected = null; goto Fail; }}");

		// What would have fit where the element stopped, taken now: the synchronization about to
		// be looked for records refusals of its own, further along.
		if (recovery.Recovery.Explains)
		{
			if (again)
			{
				// The turn's record is on top again: the way back to here was pushed over it.
				atAsked.Line("var turnOf = entries[entries.Count - 1];");
				atAsked.Line("global::System.Diagnostics.Debug.Assert(turnOf.Kind == ParserEntry.Turn);");
				atAsked.Line($"expecting{id} = Expecting_DotGram(ref failure, reach{id}, turnOf.Position, turnOf.CallIndex);");
			}
			else
				atAsked.Line($"expecting{id} = Expecting_DotGram(ref failure, reach{id}, stood{id}, tied{id});");

			// Asked where the turn began: the way back to here put the position back there.
			if (YieldEnded(recovery, "p", $"expecting{id}") is { } ended)
				atAsked.Line(ended);
		}

		atAsked.Line(
			$"entries.Add(new ParserEntry(ParserEntry.PendingRecovery, {Resuming(atAsked, asked)}, p, call, reach{id}, repeat, lookahead, 0));");
		atAsked.Line($"goto {Label(atAsked, scan)};");

		// A skip that reaches the end of the text takes its end for the synchronization, which a window's
		// end is not: Short says so.
		atScan.Line($"if ({Short(1)}) goto {Label(atScan, recovered)};");
		EmitRecoverySearch(atScan, recovery.Recovery.Sync);
		atScan.Line($"{SyncFrom(id)} = p;");
		atScan.Line($"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(atScan, advance)}, p, call, atomic, repeat, lookahead, 0));");
		atScan.Line($"goto {Label(atScan, sync)};");

		atSynced.Line($"if (p <= {SyncFrom(id)}) {{ expected = null; goto Fail; }}");
		atSynced.Line($"goto {Label(atSynced, recovered)};");

		atAdvance.Line("p++;");
		atAdvance.Line($"goto {Label(atAdvance, scan)};");

		atRecovered.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
		atRecovered.Line("var recoveryFrom = p;");
		atRecovered.Line("var recoveryReach = p;");
		atRecovered.Line("var recoveryTo = p;");
		atRecovered.Line("var recoveryBoundary = false;");
		TurnMarked(atRecovered, asked);

		// The pending recovery stands at the mark, put there when the mark's way back was taken, and the
		// way the search for the synchronization keeps right above it while the synchronization is read.
		using (atRecovered.Block("if (turnMarked >= 0 && entries[turnMarked].Kind == ParserEntry.PendingRecovery && " +
			"(turnMarked + 1 == entries.Count || " +
			$"entries[turnMarked + 1].Kind == ParserEntry.Choice && entries[turnMarked + 1].State == {Mark(Lands, advance)}))"))
		{
			CountTurnWalk(atRecovered);
			atRecovered.Line("recoveryFrom = entries[turnMarked].Position;");
			atRecovered.Line("recoveryReach = entries[turnMarked].AtomicIndex;");

			using (atRecovered.Block("if (turnMarked + 1 < entries.Count)"))
			{
				atRecovered.Line("recoveryTo = entries[turnMarked + 1].Position;");
				atRecovered.Line("recoveryBoundary = true;");
			}
		}
		atRecovered.Line("else");
		atRecovered.Line("for (var recoveryAt = entries.Count - 1; recoveryAt > repeat; recoveryAt--)");
		using (atRecovered.Block(""))
		{
			CountTurnWalk(atRecovered);
			atRecovered.Line("var candidate = entries[recoveryAt];");
			// Against the mark and not the number: what the entry holds is what `Resuming`
			// wrote above, and that is the state under the number it is written with.
			atRecovered.Line(
				$"if (candidate.Kind == ParserEntry.PendingRecovery && candidate.State == {Mark(Lands, asked)})");
			using (atRecovered.Block(""))
			{
				atRecovered.Line("recoveryFrom = candidate.Position;");
				atRecovered.Line("recoveryReach = candidate.AtomicIndex;");
				atRecovered.Line("break;");
			}
			atRecovered.Line(
				"if (!recoveryBoundary && candidate.Kind == ParserEntry.Choice && " +
				$"candidate.State == {Mark(Lands, advance)})");
			using (atRecovered.Block(""))
			{
				atRecovered.Line("recoveryTo = candidate.Position;");
				atRecovered.Line("recoveryBoundary = true;");
			}
		}
		DeactivateChoices(atRecovered, asked);

		if (again)
			TurnEnds(atRecovered, id);

		// Kept by the entry the element is recorded as, until it is built after the parse.
		if (recovery.Recovery.Explains)
			atRecovered.Line($"{Keep("parser")}[entries.Count] = expecting{id};");

		atRecovered.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Recovery, {recovery.Id}, recoveryFrom, {_frame}, recoveryReach, " +
			"repeat, lookahead, recoveryTo, entries[repeat].Value" +
			(recovery.Recovery.YieldStep ? " + failure.RecoveryOrdinal" : "") + "));");
		// The element stepped over, told where the build traces: from where it began to where
		// reading goes on, and how far it got.
		if (Tracing is not null)
			atRecovered.Line($"failure.Trace?.Recovered({Tracing.RuleOf(recovery.Rule)}, recoveryFrom, p, recoveryReach);");
		atRecovered.Line("var recoveredRepeat = entries[repeat];");
		atRecovered.Line(
			"entries[repeat] = new ParserEntry(ParserEntry.Repeat, recoveredRepeat.State, recoveredRepeat.Position, " +
			"recoveredRepeat.CallIndex, recoveredRepeat.AtomicIndex, recoveredRepeat.RepeatIndex, " +
			$"recoveredRepeat.LookaheadIndex, recoveredRepeat.Value + 1{began});");
		if (stands)
			atRecovered.Line(
				"entries.Add(new ParserEntry(ParserEntry.TurnDone, 1, p, call, atomic, repeat, lookahead, recoveredRepeat.RuleIndex));");
		atRecovered.Line($"goto {Label(atRecovered, loop)};");

		TurnMarked(atAfter, asked);
		DeactivateChoices(atAfter, asked);

		if (again)
			TurnEnds(atAfter, id);

		atAfter.Line("var acceptedRepeat = entries[repeat];");
		// An element that stood still past the fewest is not taken: what it wrote goes, down to and
		// with the mark its attempt left, and the repetition ends where it began (StandingTurn).
		if (stands)
		{
			using (atAfter.Block(min == 0
				? "if (p == acceptedRepeat.RuleIndex)"
				: $"if (p == acceptedRepeat.RuleIndex && acceptedRepeat.Value >= {min})"))
			{
				using (atAfter.Block("while (true)"))
				{
					atAfter.Line("var given = entries[entries.Count - 1];");
					if (Caches)
						atAfter.Line("parser.Truncate(entries.Count - 1, entries);");
					atAfter.Line("entries.RemoveAt(entries.Count - 1);");
					atAfter.Line(
						$"if (given.RepeatIndex == repeat && given.State == {Mark(Lands, asked)} && " +
						"(given.Kind == ParserEntry.Dead || given.Kind == ParserEntry.Choice)) break;");
				}

				EndsCut(atAfter, "entries.Count - 1", removed: true);

				atAfter.Line($"goto {Label(atAfter, exit)};");
			}
		}
		atAfter.Line(
			"entries[repeat] = new ParserEntry(ParserEntry.Repeat, acceptedRepeat.State, acceptedRepeat.Position, " +
			"acceptedRepeat.CallIndex, acceptedRepeat.AtomicIndex, acceptedRepeat.RepeatIndex, " +
			$"acceptedRepeat.LookaheadIndex, acceptedRepeat.Value + 1{began});");
		if (stands)
			atAfter.Line(
				"entries.Add(new ParserEntry(ParserEntry.TurnDone, 1, p, call, atomic, repeat, lookahead, acceptedRepeat.RuleIndex));");
		atAfter.Line($"goto {Label(atAfter, loop)};");

		LeaveRepeat(atExit, next);

		return entry;
	}

	/// <summary>
	/// Where a turn of a repetition read again inside its own element ends, matched or stepped
	/// over: how far the reading it is inside had got is put back under what this turn got to —
	/// or, where the turn was read inside a look ahead, put back as it was: nothing a look ahead
	/// reads counts as how far an element got, and the turn's own count began where it began.
	/// </summary>
	/// <remarks>
	/// The turn's record stays where it is — what the turn recognized is above it and is kept —
	/// so it is found, the latest of this repetition's own reading (its <c>RepeatIndex</c>); a
	/// reading inside, of the same repetition, has a repetition entry of its own.
	/// </remarks>
	void TurnEnds(Writer writer, int id)
	{
		writer.Line("var turnRecordAt = -1;");

		using (writer.Block(
			"if (turnMarked > repeat + 1 && entries[turnMarked - 1].Kind == ParserEntry.Turn && " +
			$"entries[turnMarked - 1].State == {id} && entries[turnMarked - 1].RepeatIndex == repeat)"))
		{
			CountTurnWalk(writer);
			writer.Line("turnRecordAt = turnMarked - 1;");
		}

		writer.Line("else");

		using (writer.Block("for (var turnAt = entries.Count - 1; turnAt > repeat; turnAt--)"))
		{
			CountTurnWalk(writer);
			writer.Line("var ended = entries[turnAt];");
			writer.Line($"if (ended.Kind != ParserEntry.Turn || ended.State != {id} || ended.RepeatIndex != repeat) continue;");
			writer.Line("turnRecordAt = turnAt;");
			writer.Line("break;");
		}

		using (writer.Block("if (turnRecordAt >= 0)"))
		{
			writer.Line("var ended = entries[turnRecordAt];");
			writer.Line($"if (ended.LookaheadIndex >= 0 || ended.AtomicIndex > reach{id}) reach{id} = ended.AtomicIndex;");
		}
	}

	/// <summary>
	/// Where unwinding takes a turn's record away (<see cref="Reenters"/>): the reading it was
	/// inside gets back how far it had got, under what was reached since — or as it was, where the
	/// turn was read inside a look ahead (<see cref="TurnEnds"/>).
	/// </summary>
	void TurnsUnwound(Writer file)
	{
		if (!KeepsTurns)
			return;

		using (file.Block("if (entry.Kind == ParserEntry.Turn)"))
		{
			using (file.Block("switch (entry.State)"))
				for (var id = 0; id < _recoveringStates.Count; id++)
					if (_recoveringStates[id].Again)
					{
						file.Line($"case {id}:");
						file.Line($"\tif (entry.LookaheadIndex >= 0 || entry.AtomicIndex > reach{id}) reach{id} = entry.AtomicIndex;");
						file.Line("\tbreak;");
					}

			file.Line("continue;");
		}

		file.Line();
	}

	/// <summary>
	/// Whether a repetition marked <c>recover</c> can be read again while one of its turns is open:
	/// inside its element, the continuation tried at its boundaries or its synchronization, which
	/// is a rule that holds it calling itself — through a look ahead into that rule, or by
	/// recursion.
	/// </summary>
	/// <remarks>
	/// Where it cannot, its turn's state is kept in locals, a set for each repetition, as it
	/// always was. Where it can, the reading inside would run over them, so each turn keeps what
	/// it needs on the arena (<c>ParserEntry.Turn</c>), where unwinding finds it.
	/// </remarks>
	bool Reenters(Node.Repeat repeatNode)
	{
		var holders = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		foreach (var pair in _graph.Bodies)
			if (NodeWalk.Reading(pair.Value, _graph).Any(node => ReferenceEquals(node, repeatNode)))
				pending.Push(pair.Key);

		// A rule compiled in place holds what it holds wherever it is called.
		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!holders.Add(rule) || !CanInline(rule))
				continue;

			foreach (var pair in _graph.Bodies)
				if (NodeWalk.Reading(pair.Value, _graph).Any(node => node is Node.Call(var called, _) && called == rule))
					pending.Push(pair.Key);
		}

		var again = holders.Overlaps(_graph.Recursive);

		KeepsTurns |= again;

		return again;
	}

	/// <summary>
	/// The records the end of a recovering turn looked at — for its mark, its record and the ways
	/// back it puts out — counted where a test asks for it (<see cref="CountsRules"/>, under
	/// <c>DOTGRAM_COUNTS</c>).
	/// </summary>
	string TurnWalked => Tag.Named("TurnWalked");

	/// <summary>Whether a recovering repetition was compiled, whose turns' ends <see cref="TurnWalked"/> counts.</summary>
	bool _walksTurns;

	void CountTurnWalk(Writer writer)
	{
		if (!CountsRules)
			return;

		writer.Line("#if DOTGRAM_COUNTS");
		writer.Line($"{TurnWalked}++;");
		writer.Line("#endif");
	}

	/// <summary>Whether a repetition this machine compiled keeps its turns on the arena (<see cref="Reenters"/>).</summary>
	public bool KeepsTurns { get; private set; }

	/// <summary>
	/// Where the turn ending here was marked, as <c>turnMarked</c>: the index its attempt wrote into
	/// the repetition's entry, where that still holds this turn's mark, and -1 where it does not.
	/// </summary>
	/// <remarks>
	/// The index is written in place, and an in-place write outlives a backtrack: a way back left in
	/// an earlier turn (a run, which a turn does not put out) takes the reading back into that turn,
	/// and the index then names a place popped since or filled with something else. Only a mark of
	/// this reading stands under the state it resumes at, so that is what is asked; where it fails
	/// the end searches as it always did.
	/// </remarks>
	void TurnMarked(Writer writer, int attempt)
	{
		writer.Line("var turnMarked = entries[repeat].State;");
		writer.Line(
			"if (turnMarked <= repeat || turnMarked >= entries.Count || entries[turnMarked].RepeatIndex != repeat || " +
			$"entries[turnMarked].State != {Mark(Lands, attempt)} || " +
			"(entries[turnMarked].Kind != ParserEntry.Choice && entries[turnMarked].Kind != ParserEntry.Dead && " +
			"entries[turnMarked].Kind != ParserEntry.PendingRecovery))");
		writer.Then("turnMarked = -1;");
	}

	/// <summary>Puts out the ways back of the turn ending here, down to and with its mark.</summary>
	/// <remarks>
	/// <para>
	/// With the mark known the walk stops there, and it does not look inside a recovering list read
	/// within the turn: from a record of such a list (its <c>RepeatIndex</c>, a repetition entry whose
	/// state holds a mark) it goes straight down to the list's entry. Every turn of that list put out
	/// its own ways when it ended, so the only way it can still hold is the one it left to read
	/// another turn when it ended — pushed last, after everything else of the list, and so the first
	/// of its records the walk comes to, put out before the jump. An ordinary repetition's entry holds
	/// no mark, and its ways are put out one by one, as before. Searching down to the mark through
	/// every list nested in the element instead cost the square of the depth: a list nested in itself
	/// 3,200 deep read in one and a half seconds.
	/// </para>
	/// <para>
	/// Without the mark — a turn read again after a backtrack into it — the walk searches for it.
	/// </para>
	/// </remarks>
	void DeactivateChoices(Writer writer, int attempt)
	{
		const string putOut =
			"entries[choiceAt] = new ParserEntry(ParserEntry.Dead, choice.State, choice.Position, " +
			"choice.CallIndex, choice.AtomicIndex, choice.RepeatIndex, choice.LookaheadIndex, " +
			"choice.Value, choice.RuleIndex);";

		using (writer.Block("if (turnMarked >= 0)"))
		{
			using (writer.Block("for (var choiceAt = entries.Count - 1; choiceAt >= turnMarked; choiceAt--)"))
			{
				CountTurnWalk(writer);
				writer.Line("var choice = entries[choiceAt];");
				writer.Line("if (choice.Kind == ParserEntry.Choice)");
				writer.Then(putOut);
				writer.Line("var nested = choice.RepeatIndex;");
				writer.Line(
					"if (nested > turnMarked && nested < choiceAt && entries[nested].Kind == ParserEntry.Repeat && " +
					"entries[nested].State > nested)");
				writer.Then("choiceAt = nested;");
			}
		}

		writer.Line("else");

		using (writer.Block("for (var choiceAt = entries.Count - 1; choiceAt > repeat; choiceAt--)"))
		{
			CountTurnWalk(writer);
			writer.Line("var choice = entries[choiceAt];");
			writer.Line("if (choice.Kind == ParserEntry.Choice)");
			writer.Then(putOut);
			// Earlier turns already committed their choices. The attempt marker remains
			// as Dead after success, or becomes PendingRecovery when its choice unwinds.
			// Unlike a cached arena offset, the marker follows rollback and nested loops.
			writer.Line(
				$"if (choice.RepeatIndex == repeat && choice.State == {Mark(Lands, attempt)} && " +
				"(choice.Kind == ParserEntry.Choice || choice.Kind == ParserEntry.Dead || " +
				"choice.Kind == ParserEntry.PendingRecovery)) break;");
		}
	}

	void ReportRecoveries(Writer file)
	{
		using (file.Block("for (var recoveryAt = 0; recoveryAt < entries.Count; recoveryAt++)"))
		{
			file.Line("var recovered = entries[recoveryAt];");
			file.Line("if (recovered.Kind != ParserEntry.Recovery) continue;");

			using (file.Block("switch (recovered.State)"))
				foreach (var recovery in _recoveryPlans)
					using (file.Block($"case {recovery.Id}:"))
					{
						if (recovery.Recovery.Factory is null)
							file.Line(
								$"{CSharpEmitter.RecoveredMethod}(\"{Escape(recovery.Element?.Name ?? "an element")}\", " +
								$"{HookText(recovery)}, {RecoverySupplied("parserPosition", recovery)}, " +
								$"{RecoverySupplied("parserLine", recovery)}, {RecoverySupplied("parserColumn", recovery)}, " +
								$"{RecoverySupplied("parserOrdinal", recovery)}, {RecoverySupplied("parserMessage", recovery)});");

						file.Line("break;");
					}
		}
	}

	void MaterializeRecovery(Writer file, RecoveryPlan plan)
	{
		using (file.Block($"case {plan.Id}:"))
		{
			if (plan.Recovery.Factory is null)
			{
				file.Line(
					$"{CSharpEmitter.RecoveredMethod}(\"{Escape(plan.Element?.Name ?? "an element")}\", " +
					$"{HookText(plan)}, {RecoverySupplied("parserPosition", plan)}, " +
					$"{RecoverySupplied("parserLine", plan)}, {RecoverySupplied("parserColumn", plan)}, " +
					$"{RecoverySupplied("parserOrdinal", plan)}, {RecoverySupplied("parserMessage", plan)});");
			}
			else if (plan.Slot >= 0)
			{
				var arguments = new List<string>();

				foreach (var name in plan.Recovery.Asks)
					arguments.Add(RecoverySupplied(name, plan));

				if (WordsOnce(plan.Recovery) is { } once)
					file.Line(once);

				file.Line(
					$"{ValueInto(RecoveredType(plan), "recoveryAt")} = " +
					$"{plan.Method}({string.Join(", ", arguments)});");
			}

			file.Line("break;");
		}
	}

	/// <summary>
	/// What a recovery hands its handler, said in characters however the machine reads.
	/// </summary>
	/// <remarks>
	/// Everything here is about <em>the input the author wrote</em> and not about what the
	/// parser is walking: a handler is given a message to show a person. So over kinds each
	/// of the five is mapped back — the position of a token is the position of its first
	/// character, and a line and a column are counted in the source rather than in the
	/// kinds, where they would all be one.
	/// </remarks>
	/// <param name="located">
	/// What counts lines on from the last place asked about: the parser's own in the engine, whose
	/// walks are one a step where a parse yields, and a walk's own in the reader's. Over buffered
	/// input the buffer counts, since only it knows what it has let go.
	/// </param>
	/// <param name="expected">
	/// What would have fit where the element stopped, as the sets recorded there when it failed:
	/// kept by the record of the element where it is built after the parse (<see cref="Keep"/>),
	/// and taken before the synchronization is looked for where it is built as it is stepped over.
	/// </param>
	/// <summary>
	/// The text the hook is handed, which it declares a <c>string</c>: a capture of the input is a span
	/// where captures are (<c>SpanCaptures</c>), and the hook's text is made a string for it.
	/// </summary>
	string HookText(RecoveryPlan plan)
	{
		var text = RecoverySupplied("parserText", plan);

		return BorrowedCaptures && !OverKinds ? text + ".ToString()" : text;
	}

	/// <param name="engine">
	/// Whether the engine builds it, from its parser, which a streamed reading tells where the text it
	/// was handed begins (<see cref="PlacesRecovery"/>); a reader's walk is never handed a window.
	/// </param>
	string RecoverySupplied(
		string name, RecoveryPlan plan, string located = "parser.Located",
		string expected = "Recalled_DotGram(parser.Expectations, recoveryAt)", bool engine = true)
	{
		var element = Escape(plan.Element?.Name ?? "an element");
		var wanted  = WordsOnce(plan.Recovery) is null ? $"Wanted_DotGram({expected})" : "wanted";
		var placed  = engine && PlacesRecovery(plan.Recovery);

		string Where(string position)
		{
			return placed ? $"{CSharpEmitter.WindowType}.Placed(parser.Origin + {At(position)})" : At(position);
		}

		return name switch
		{
			"parserText" => Cut("recovered.Position", "recovered.Value - recovered.Position"),
			"parserPosition" => Where("recovered.Position"),
			"parserOrdinal" => "recovered.RuleIndex",
			"parserLine" => Line("recovered.Position", located, placed),
			"parserColumn" => Column("recovered.Position", located, placed),
			"parserSpan" => Span(placed ? $"{CSharpEmitter.WindowType}.Placed(parser.Origin + recovered.Position)" : "recovered.Position", "recovered.Value - recovered.Position"),
			"parserFailurePosition" => Where("recovered.AtomicIndex"),
			"parserFailureLine" => Line("recovered.AtomicIndex", located, placed),
			"parserFailureColumn" => Column("recovered.AtomicIndex", located, placed),
			"parserExpected" => $"Expected_DotGram({wanted}, \"{element}\")",
			"parserMessage" => $"Rejected_DotGram({wanted}, \"{element}\", {Place("recovered.AtomicIndex", located, placed)})",
			"parserInput" => "parserInput",
			_ => "default",
		};
	}

	/// <summary>
	/// Whether a recovery the engine builds tells its host places in the whole input rather than in the
	/// text it was handed: one a streamed reading reaches inside a synchronization or a probe, which the
	/// engine reads out of a window (CSharpEmitter.PlacedRecoveries).
	/// </summary>
	bool PlacesRecovery(Recovery recovery)
	{
		foreach (var one in _settings.PlacedRecoveries)
			if (ReferenceEquals(one, recovery))
				return true;

		return false;
	}

	/// <summary>
	/// Where a factory asks both for what would have fit and for the message, the words they share,
	/// made once before the call as <c>wanted</c> — never for the hook, whose arguments go with the
	/// call nobody implements.
	/// </summary>
	internal static string? WordsOnce(Recovery recovery, string expected = "Recalled_DotGram(parser.Expectations, recoveryAt)")
	{
		return recovery.Factory is not null && recovery.Asks.Contains("parserExpected") && recovery.Asks.Contains("parserMessage")
			? $"var wanted = Wanted_DotGram({expected});"
			: null;
	}

	/// <summary>A place the machine names, as a recovered element's message says it (<c>CSharpEmitter.SpokenPlace</c>).</summary>
	string Place(string position, string located, bool placed = false)
	{
		return CSharpEmitter.SpokenPlace(Line(position, located, placed), Column(position, located, placed));
	}

	/// <summary>Which line a place the machine names is on, for a person.</summary>
	/// <param name="placed">
	/// Whether the text is what a window holds: the lines before it are added, and a <c>\n</c> the
	/// text begins with that closes a <c>\r</c> the window let go of is not counted again
	/// (<c>Failure.OriginLine</c>, <c>OriginSkip</c>).
	/// </param>
	string Line(string position, string located, bool placed = false)
	{
		if (BufferedInput && !OverKinds)
			return $"text.LineAt({At(position)})";

		var line = $"{located}.LineAt({Source}, {At(position)})";

		return placed ? $"(parser.OriginLine + {line} - ({At(position)} > 0 ? parser.OriginSkip : 0))" : line;
	}

	/// <summary>How far into its line a place the machine names is, for a person.</summary>
	/// <param name="placed">
	/// Whether the text is what a window holds: on its first line, the line began before the window
	/// did, and the characters of it the window let go of are added (<c>Failure.OriginColumn</c>).
	/// </param>
	string Column(string position, string located, bool placed = false)
	{
		if (BufferedInput && !OverKinds)
			return $"text.ColumnAt({At(position)})";

		var column = $"{located}.ColumnAt({Source}, {At(position)})";

		return placed
			? $"({column} + ({located}.LineAt({Source}, {At(position)}) == 1 ? parser.OriginColumn : 0))"
			: column;
	}

	/// <summary>
	/// Where what each rejected element wanted is kept until the element is built, by the record
	/// of the element — its arena entry, or where its record begins on the tape: two elements may
	/// stop at one place. On the parser or the tape, made the first time a parse rejects anything.
	/// </summary>
	internal static string Keep(string owner)
	{
		return $"({owner}.Expectations ??= new global::System.Collections.Generic.Dictionary<int, string[]?>())";
	}

	/// <summary>
	/// Where the furthest refusal stands as a turn of a repetition marked <c>recover</c> begins, and
	/// how many sets tie there, for <c>Expecting_DotGram</c> to tell the element's own from them,
	/// and for <c>Refuse_DotGram</c> to record a set the turn wants again though it was said there
	/// before. A reader's: it keeps them on the failure, and puts back what an enclosing turn had
	/// there where its repetition is left (<see cref="ReaderWriter"/>'s recovering loop).
	/// </summary>
	/// <remarks>
	/// Nothing said there yet is a count of -1: a turn that begins where no refusal stands — the first, at the
	/// start of the input — has nothing of an element before it to tell its own from.
	/// </remarks>
	internal const string Stand = "failure.Stood = failure.Position; failure.Tied = " + TiedHere + ";";

	/// <summary>
	/// How many sets tie where the furthest refusal stands, or -1 where nothing is named there, as C#. A refusal there
	/// that named nothing — where the reading began, before anything was refused — leaves <c>Expected</c> null and ties
	/// what is named after it: those sets are counted, or a turn beginning there takes them for its own
	/// (<c>Expecting_DotGram</c>). The support's <c>TiedHere_DotGram</c> is written from it, for a reader's calls.
	/// </summary>
	internal const string TiedHere =
		"failure.Expected == null && (failure.ExpectedMore == null || failure.ExpectedMore.Count == 0) ? -1 : failure.ExpectedMore?.Count ?? 0";

	/// <summary>Every recovering repetition the engine compiled, with the state its element's failure lands in.</summary>
	readonly List<(RecoveryPlan Plan, int Asked, bool Again)> _recoveringStates = [];

	/// <summary>
	/// The engine's locals of each recovering repetition: how far its element got, and where it
	/// explains its element, what stood where its turn began and what it took for the element.
	/// </summary>
	/// <remarks>
	/// One set per repetition, not one for the engine: a repetition inside the element of another,
	/// or in the synchronization another looks for, ran over the outer one's when they were shared —
	/// the outer element was told how far the inner one got, and what the inner one wanted. A
	/// repetition reached again inside its own element (a rule that calls itself through it) keeps
	/// what stood where each turn began on the arena instead, and puts back how far the enclosing
	/// turn had got wherever an inner one ends (<see cref="Reenters"/>).
	/// </remarks>
	void RecoveryLocals(Writer file)
	{
		for (var id = 0; id < _recoveringStates.Count; id++)
		{
			var (plan, asked, again) = _recoveringStates[id];

			file.Line($"var reach{id} = 0;");

			if (id > 0 && Written(asked))
				file.Line($"var {SyncFrom(id)} = 0;");

			if (plan.Recovery.Explains && Written(asked))
			{
				// A repetition read again inside its own element keeps these on the arena.
				if (!again)
				{
					file.Line($"var stood{id} = -1;");
					file.Line($"var tied{id} = 0;");
				}

				file.Line($"string[]? expecting{id} = null;");
			}
		}
	}

	/// <summary>
	/// Where a recovering repetition began looking for its synchronization, which the match it finds
	/// has to move past: one per repetition. A repetition read while another is between looking for
	/// its synchronization and finding it — one in that synchronization, or in a rule it calls —
	/// looks for its own in between, and a single local then held the outer one to where the inner
	/// search began. The first keeps the name the one local had.
	/// </summary>
	static string SyncFrom(int id)
	{
		return id == 0 ? "syncFrom" : "syncFrom" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>How far each recovering repetition's element got, raised where the engine fails.</summary>
	void RecoveryReaches(Writer file)
	{
		for (var id = 0; id < _recoveringStates.Count; id++)
		{
			file.Line($"if (lookahead < 0 && p > reach{id})");
			file.Then($"reach{id} = p;");
		}
	}

	/// <summary>Whether the engine keeps what its rejected elements wanted until they are built.</summary>
	public bool KeepsExpectations => _recoveryPlans.Exists(static plan => plan.Recovery.Explains);

	/// <summary>
	/// Whether anything a group recognised outlives the group.
	/// </summary>
	/// <remarks>
	/// A capture records where it began and ended, a construction records what to build, and
	/// a call to a rule with a value records where it completed — all as entries, and all
	/// read after the parse has finished. A group whose body has none of them recognised
	/// nothing that anything later will ask about, and what it leaves in the arena is only
	/// the ways back that committing is there to close.
	/// </remarks>
}
