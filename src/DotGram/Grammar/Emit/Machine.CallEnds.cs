using System;
using System.Collections.Generic;
using System.Globalization;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The endings of the calls of a recursive rule, remembered for the rest of one reading of a lexical engine
/// (<see cref="GramCompilerOptions.RememberCallEnds"/>).
/// </summary>
/// <remarks>
/// <para>
/// Two alternatives that read the same nested text each call the rule that reads it, at the same place in
/// the same text: the first alternative fails after the rule, and the second calls it again. Where the rule
/// reaches itself, the nested text holds the same shape again, and every level doubles the work: a hole of
/// an interpolated string holding a raw string that never closes was read once by every way of reading the
/// holes around it. A rule that builds no context and reads no state ends where the text says, so the
/// second call can be told what the first found.
/// </para>
/// <para>
/// What the first call found is complete only once the reading has gone back past it: every ending it came
/// to has been handed on, and the next way back would have asked it for another. The engine writes each
/// ending down as the call returns it, and the list is closed when the call's entry is taken back, or when
/// the call returns with nothing left above it. A call cut short — its ways back put out by a commit around
/// it — leaves a list that is not all of them, and it is dropped.
/// </para>
/// <para>
/// A later call of the rule at the same place, outside any look, takes the endings from the list one at a
/// time, as a way back of its own hands them out, and reads nothing. What the rule's own reading would have
/// recorded of its failures it recorded the first time, in the same reading: a call answered so is one whose
/// failures are said by nothing at its door, and recording one again where it was recorded changes nothing.
/// Where a value is built, a call answered from the list leaves no entries to build it from; such a call is
/// read once more where the reading is accepted, alone, to the ending that was taken, and what it built
/// takes the place of the answer.
/// </para>
/// <para>
/// An ending a call comes to a second time is refused at once. Everything after it was read from there
/// already and refused, the reading having come back into the call, and it reads the same the second time:
/// nothing a continuation of the call reads depends on more than the state it goes on in, the place, and the
/// arena below the call. Without that, a call whose rule reads its nest two ways hands each ending on once
/// per way, and the reading after it multiplies again.
/// </para>
/// <para>
/// A text read once pays for a count alone: nothing is written down until the reading has taken back a good
/// many calls, more than <c>After</c> and <c>AfterEach</c> for every character of its text. A nest that closes
/// takes back a few calls a level, fewer than two a character whatever its depth, and so never reaches it; a
/// nest read again at every level takes back twice as many with each, and reaches it a few levels on. A count
/// alone, without the length, was reached by a nest that closes, a few hundred levels deep, and every reading of
/// it then began again and filled a store it had no use for. Past the count the reading begins again from its
/// start, writing everything down. What it
/// had read is read again, which costs at most what it cost; every call is written down from where it begins,
/// so no call is under way that the store does not know of. What it had recorded of its failures is put back
/// as it stood when the reading began, and recorded again: not all of it only grows, since a look taken back
/// puts back how far the input was found to run out before it, and a look the first reading was inside when
/// it began again is taken back by nothing.
/// </para>
/// </remarks>
sealed partial class Machine
{
	List<RuleSymbol>? _endsRules;

	/// <summary>
	/// The rules whose calls' endings are remembered: those that reach themselves, which is where reading a
	/// text again doubles with every level of it, and are entered on the arena under nothing that makes their
	/// ending depend on more than the place: no binding power, no mark of their own, no lift into another
	/// rule's frame, no refusal of their own said at their call, and somewhere a call that hands them nothing. Not
	/// a rule the trivia reaches: the engine reads one without recording what it refuses, and where it has a
	/// scanner, scans every call of it, so that none is entered on the arena to be asked.
	/// </summary>
	IReadOnlyList<RuleSymbol> EndsRules
	{
		get
		{
			if (_endsRules is null)
			{
				var bare = new HashSet<RuleSymbol>();

				foreach (var body in _graph.Bodies.Values)
					foreach (var node in NodeWalk.Descendants(body))
						if (node is Node.Call(var called, { Count: 0 }))
							bare.Add(called);

				_endsRules = [];

				foreach (var rule in _rules)
					if (bare.Contains(rule) && _graph.Bodies.ContainsKey(rule) && !_graph.Climbing.ContainsKey(rule) &&
						!Reentrant.ContainsKey(rule) && !_graph.Lifted.ContainsKey(rule) && !SeamReached.Contains(rule) &&
						SaysOf(rule) is null && !ReadsOneLexeme(rule) && ReachesItself(rule))
					{
						_endsRules.Add(rule);
					}
			}

			return _endsRules;
		}
	}

	/// <summary>Whether a rule's body calls, through any number of calls, the rule itself.</summary>
	bool ReachesItself(RuleSymbol rule)
	{
		var entered = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		pending.Push(rule);

		while (pending.Count > 0)
		{
			if (!_graph.Bodies.TryGetValue(pending.Pop(), out var body))
				continue;

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (node is not Node.Call(var called, _))
					continue;

				if (called.Equals(rule))
					return true;

				if (entered.Add(called))
					pending.Push(called);
			}
		}

		return false;
	}

	/// <summary>
	/// Whether this machine's engine remembers the endings of its recursive calls: asked for, over characters,
	/// where a rule's ending depends on the rule, the place and the text alone, and where no value is read before
	/// the reading is accepted.
	/// </summary>
	/// <remarks>
	/// <para>A store key holds a rule's number in sixteen bits, which no grammar comes near.</para>
	/// <para>
	/// A call answered from the store leaves nothing on the arena to build its value from: it is read again for
	/// its value where the reading is accepted, before anything is built. A guard that reads a value
	/// (<see cref="Caches"/>) builds it while the text is read, and would be handed nothing for such a call, or a
	/// value built without it; so a machine with one remembers nothing, and reads as it did.
	/// </para>
	/// </remarks>
	internal bool RemembersCallEnds => _settings.RemembersCallEnds && !OverKinds && Tracing is null && !BufferedInput &&
		!UsesContext && !UsesReading && !ReadsState && !_guardValues && EndsRules.Count is > 0 and < 65536;

	/// <summary>The store's class.</summary>
	string EndsStore => Tag.Named("CallEnds");

	/// <summary>The rule's number in the store's keys.</summary>
	int EndsNumber(RuleSymbol rule)
	{
		return ((List<RuleSymbol>)EndsRules).IndexOf(rule);
	}

	/// <summary>The engine's states that read a remembered call again for its value: begin, done, not found.</summary>
	int _endsExpand = -1, _endsDone = -1, _endsLost = -1;

	/// <summary>Whether a call of <paramref name="rule"/> at this site may be answered from what is remembered.</summary>
	bool EndsSite(Node node, RuleSymbol rule, int saying, bool seams)
	{
		return RemembersCallEnds && !_lowering && saying < 0 && !seams && _doorLooking == 0 &&
			node is Node.Call(_, { Count: 0 }) && EndsRules.Contains(rule) && !NamesAtItsDoor(node, rule);
	}

	/// <summary>
	/// The question at a call, before its entry is put on the arena: are the endings of the rule here known.
	/// Where they are, a way back that hands them out is put on the arena instead and the reading goes back
	/// into it at once, which takes the first; where nothing is known, the call is written down as it is read.
	/// </summary>
	void EndsAsked(Writer writer, RuleSymbol rule, int next)
	{
		// An answer stands on the arena as the call that returned, for what captures the call's value.
		_usesCompleted = true;

		var power = _graph.Climbing.Count > 0 ? ", power" : "";

		// One condition, which is one branch where the states are divided between methods (Machine.Parts.cs):
		// the question costs the parts it is written in as little as it can.
		writer.Line(
			$"if (ends?.Answered(entries, {EndsNumber(rule).ToString(CultureInfo.InvariantCulture)}, " +
			$"{Resuming(writer, next)}, p, call, atomic, repeat, lookahead, {EngineRuleIndex(rule)}{power}) == true)");

		using (writer.Block(""))
		{
			CountStep(writer);

			// Nothing is recorded on the way: the call's failures were recorded when it was read.
			writer.Line("p = -1;");
			writer.Line("expected = null;");
			writer.Line($"goto {Label(writer, Fail)};");
		}

		writer.Line();
	}

	/// <summary>
	/// Written at the head of the engine's body, before anything a reading begins with: the store, and before
	/// there is one, the count of calls taken back, and the state the reading began in, where it begins again.
	/// </summary>
	void EndsRestart(Writer file)
	{
		if (!RemembersCallEnds)
			return;

		file.Line($"{EndsStore}? ends = null;");
		file.Line("var endsUnwound = 0;");
		file.Line($"var endsAfter = {EndsStore}.After + (long){EndsStore}.AfterEach * text.Length;");
		file.Line("var endsState = state;");
		file.Line("var endsFailure = failure;");
		file.Line("var endsTies = failure.ExpectedMore?.Count ?? 0;");
		file.Line();
		file.Line("Remembering:");
	}

	/// <summary>What a reading again for a value is reading, where a call that may need one was written.</summary>
	void EndsLocals(Writer file)
	{
		if (!RemembersCallEnds || _endsExpand < 0)
			return;

		file.Line("var endsMark = -1;");
		file.Line("var endsSub = -1;");
		file.Line("var endsEnd = -1;");
		file.Line("var endsAccepted = -1;");
	}

	/// <summary>
	/// Written where a call returns, its entry put right: what it ended at is written down for it, and an ending
	/// it came to before is refused.
	/// </summary>
	void EndsReturned(Writer file)
	{
		if (!RemembersCallEnds)
			return;

		file.Line("if (ends?.Returned(call, p, entries.Count) == false)");

		using (file.Block(""))
		{
			file.Line("call = previousCall;");
			file.Line("p = -1;");
			file.Line("expected = null;");
			file.Line("goto Fail;");
		}

		file.Line();
		file.Line("#if DOTGRAM_CHECKS");
		file.Line("ends?.Check(entries);");
		file.Line("#endif");
	}

	/// <summary>
	/// Written in the unwinding, among the kinds of entry it takes back: the way back a remembered call left
	/// hands out its next ending, and none past the last.
	/// </summary>
	void EndsUnwound(Writer file)
	{
		if (!RemembersCallEnds)
			return;

		var power = _graph.Climbing.Count > 0;

		using (file.Block($"else if (entry.Kind == {EndsStore}.Kind)"))
		{
			CountStep(file);
			file.Line("var endsNext = ends!.End(entry.Value);");
			file.Line();
			file.Line("if (endsNext < 0)");
			file.Then("continue;");
			file.Line();
			file.Line("state  = entry.State;");
			file.Line("call   = entry.CallIndex;");
			file.Line("atomic = entry.AtomicIndex;");
			file.Line("repeat = entry.RepeatIndex;");
			file.Line("lookahead = entry.LookaheadIndex;");

			if (power)
				file.Line("power  = entry.Power;");

			// A rule that builds a value stands on the arena as a call that returned, which is what a capture of it names.
			file.Line("completedCall = ends.Again(entries, entry, endsNext, materialize, completedCall);");
			file.Line("p = endsNext;");
			file.Line("goto Dispatch;");
		}
	}

	/// <summary>
	/// Written where unwinding takes back a call's entry: the store is told; before there is one, the call is
	/// counted, and past the count the reading begins again with one.
	/// </summary>
	void EndsPopped(Writer file)
	{
		if (!RemembersCallEnds)
			return;

		file.Line("if (ends != null)");

		using (file.Block(""))
			file.Line("ends.Popped(last);");

		file.Line("else if (++endsUnwound > endsAfter)");

		using (file.Block(""))
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line($"{EndsStore}.EndsMade++;");
			file.Line("#endif");
			file.Line($"ends = new {EndsStore}();");
			file.Line("entries.Clear();");
			file.Line("state = endsState;");
			file.Line();

			// The failure as it stood when the reading began, the sets that tied at it among them; a list made since is
			// let go, and one emptied since holds the ties of a place the reading comes to again, which empties it again.
			file.Line("var endsMore = failure.ExpectedMore;");
			file.Line("failure = endsFailure;");
			file.Line();
			file.Line("if (endsMore != null && global::System.Object.ReferenceEquals(endsMore, failure.ExpectedMore) && endsMore.Count > endsTies)");
			file.Then("Untied_DotGram(endsMore, endsTies);");
			file.Line();
			file.Line("goto Remembering;");
		}
	}

	/// <summary>
	/// Written where a commit puts out the ways back above <paramref name="floor"/>: a call above it was cut short,
	/// and what was written down for it is not all of its endings. Where the entries go too, so do the answers
	/// standing among them.
	/// </summary>
	void EndsCut(Writer writer, string floor, bool removed)
	{
		if (RemembersCallEnds && !_lowering)
			writer.Line($"ends?.Cut({floor}, {(removed ? "true" : "false")});");
	}

	/// <summary>
	/// Written at <c>Accept:</c> where a value is built: a call answered from the store stands in the accepted
	/// reading, and is read again, alone, to the ending it was given, before anything is built.
	/// </summary>
	void EndsAccepted(Writer file)
	{
		if (!RemembersCallEnds || _endsExpand < 0)
			return;

		using (file.Block("if (materialize && ends != null && ends.Marked)"))
		{
			file.Line("if (endsAccepted < 0)");
			file.Then("endsAccepted = p;");
			file.Line();
			file.Line($"state = {Numbered(_endsExpand)};");
			file.Line("goto Dispatch;");
		}
	}

	/// <summary>The three states of a reading again for a value, written once, at the first call that may need it.</summary>
	void EndsExpansion()
	{
		if (_endsExpand >= 0)
			return;

		var power = _graph.Climbing.Count > 0;

		_endsExpand = Reserve(out var atExpand);
		_endsDone   = Reserve(out var atDone);
		_endsLost   = Reserve(out var atLost);

		_roots.Add(_endsExpand);
		_namedOutside.Add(_endsExpand);

		// The latest answer standing in the accepted reading, read again on top of the arena, under a way
		// back that says it was not found.
		atExpand.Line("#if DOTGRAM_COUNTS");
		atExpand.Line($"{EndsStore}.EndsExpanded++;");
		atExpand.Line("#endif");
		atExpand.Line("endsMark = ends!.TakeMark();");
		atExpand.Line("var endsMarked = entries[endsMark];");
		atExpand.Line();
		atExpand.Line("endsEnd = endsMarked.Value;");
		atExpand.Line($"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(atExpand, _endsLost)}, endsMarked.Position, -1, -1, -1, -1, 0));");
		atExpand.Line("endsSub = entries.Count;");
		atExpand.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Call, {Resuming(atExpand, _endsDone)}, endsMarked.Position, -1, -1, -1, -1, 0, " +
			$"endsMarked.RuleIndex{(power ? ", 0" : "")}));");
		atExpand.Line("call = endsSub;");
		atExpand.Line("atomic = -1;");
		atExpand.Line("repeat = -1;");
		atExpand.Line("lookahead = -1;");

		if (power)
			atExpand.Line("power = 0;");

		atExpand.Line("p = endsMarked.Position;");
		atExpand.Line();

		using (atExpand.Block("switch (endsMarked.RuleIndex)"))
		{
			foreach (var rule in EndsRules)
				if (ValueRule(rule) >= 0)
					atExpand.Line($"case {ValueRule(rule).ToString(CultureInfo.InvariantCulture)}: goto {Label(atExpand, _entries[rule])};");
		}

		atExpand.Line();
		atExpand.Line($"goto {Label(atExpand, _endsLost)};");

		// Read to an ending other than the one taken: the next one.
		atDone.Line("if (p != endsEnd)");

		using (atDone.Block(""))
		{
			atDone.Line("p = -1;");
			atDone.Line("expected = null;");
			atDone.Line($"goto {Label(atDone, Fail)};");
		}

		atDone.Line();

		// What the reading again built belongs to the answer it stands for: its entries are the answer's.
		using (atDone.Block("for (var endsAt = endsSub + 1; endsAt < entries.Count; endsAt++)"))
		{
			atDone.Line("var endsOne = entries[endsAt];");
			atDone.Line();
			atDone.Line("if (endsOne.CallIndex == endsSub)");
			atDone.Then(
				"entries[endsAt] = new ParserEntry(endsOne.Kind, endsOne.State, endsOne.Position, endsMark, endsOne.AtomicIndex, " +
				$"endsOne.RepeatIndex, endsOne.LookaheadIndex, endsOne.Value, endsOne.RuleIndex{(power ? ", endsOne.Power" : "")});");
		}

		_usesDead = true;

		atDone.Line();
		atDone.Line("var endsRead = entries[endsSub];");
		atDone.Line("var endsGuard = entries[endsSub - 1];");
		atDone.Line();
		atDone.Line("entries[endsSub] = new ParserEntry(ParserEntry.Dead, endsRead.State, endsRead.Position, -1, -1, -1, -1, endsRead.Value);");
		atDone.Line("entries[endsSub - 1] = new ParserEntry(ParserEntry.Dead, endsGuard.State, endsGuard.Position, -1, -1, -1, -1, 0);");
		atDone.Line("p = endsAccepted;");
		atDone.Line($"goto {Label(atDone, Accept)};");

		atLost.Line(
			"throw new global::System.InvalidOperationException(\"A call answered from its remembered endings did not end there " +
			"when read again for its value. This is a generator defect; please report the grammar.\");");
	}

	/// <summary>What keeps a method of the store out of the engine's methods.</summary>
	const string NoInlining =
		"[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]";

	/// <summary>The store, written beside the engine that fills it.</summary>
	internal string RenderCallEnds()
	{
		if (!RemembersCallEnds)
			return "";

		var file = new Writer(1);

		file.Line("/// <summary>The endings of the recursive calls one reading of the engine has read to the end, and of those it is reading.</summary>");

		using (file.Block($"sealed class {EndsStore}"))
		{
			RenderEndsFields(file);
			RenderEndsAsking(file);
			RenderEndsReading(file);
			RenderEndsClosing(file);
		}

		return file.ToString();
	}

	/// <summary>What the store holds: the records found by rule and place, the endings of those being read, the closed lists, the marks.</summary>
	static void RenderEndsFields(Writer file)
	{
		// A kind of its own, past every kind of ParserEntry: 19 is a recovering repetition's turn where a syntactic
		// machine of the same file recovers, and the two must never be read for each other.
		file.Line("/// <summary>The arena entry that hands out a remembered call's endings, one each time the reading goes back into it.</summary>");
		file.Line("internal const int Kind = 20;");
		file.Line();
		file.Line("#if DOTGRAM_COUNTS");
		file.Line("internal static long EndsMade, EndsAsked, EndsFound, EndsKept, EndsDropped, EndsRead, EndsExpanded;");
		file.Line();
		file.Line("/// <summary>How many calls a reading takes back before it begins again writing down, and how many more for each character of its text; a measurement may set them.</summary>");
		file.Line("internal static int After = 4096, AfterEach = 4;");
		file.Line("#else");
		file.Line("/// <summary>How many calls a reading takes back before it begins again writing down, and how many more for each character of its text.</summary>");
		file.Line("internal const int After = 4096, AfterEach = 4;");
		file.Line("#endif");
		file.Line();
		file.Line("// The records asked of by rule and place: an open table of keys, each plus one so that nought is empty, and");
		file.Line("// the record of each.");
		file.Line("long[] _keys = new long[32];");
		file.Line("int[] _slots = new int[32];");
		file.Line("int _filled;");
		file.Line();
		file.Line("// Per record: 0 nothing known, 1 being read, 2 known; while it is read, the index of its call, and once known,");
		file.Line("// where its endings begin in the pool; the first and the last of the endings written down for it; and which");
		file.Line("// reading of it they belong to.");
		file.Line("int[] _known = new int[16];");
		file.Line("int[] _from = new int[16];");
		file.Line("int[] _first = new int[16];");
		file.Line("int[] _last = new int[16];");
		file.Line("int[] _round = new int[16];");
		file.Line("int _count;");
		file.Line("int _rounds;");
		file.Line();
		file.Line("// The endings written down for the records being read, a list each: the ending, and the next of its list.");
		file.Line("int[] _ending = new int[32];");
		file.Line("int[] _next = new int[32];");
		file.Line("int _endings;");
		file.Line();
		file.Line("// Every (reading, ending) written down, plus one, in an open table: an ending come to again is refused.");
		file.Line("long[] _seen = new long[32];");
		file.Line("int _seenFilled;");
		file.Line();
		file.Line("// The endings of the records known, each list closed by -1.");
		file.Line("int[] _pool = new int[32];");
		file.Line("int _pooled;");
		file.Line();
		file.Line("// The records being read, their calls' indexes rising; and by the index of its call, the record one of them");
		file.Line("// was begun for, plus one, which is it while it is read from there.");
		file.Line("int[] _reading = new int[16];");
		file.Line("int _readingCount;");
		file.Line("int[] _recordAt = new int[32];");
		file.Line();
		file.Line("// Where a value is built: the arena entries that stand for a call answered from the pool, rising.");
		file.Line("int[] _marks = new int[16];");
		file.Line("int _markCount;");
		file.Line();
	}

	/// <summary>The store's question at a call, and the calls it begins to write down.</summary>
	void RenderEndsAsking(Writer file)
	{
		var power = _graph.Climbing.Count > 0;

		file.Line("/// <summary>");
		file.Line("/// Whether the endings of <paramref name=\"rule\"/> at <paramref name=\"position\"/> are known, and the way back that hands");
		file.Line("/// them out is on the arena; where they are not, the call about to be entered is written down (Ask). Inside a look");
		file.Line("/// nothing is asked: what a look reads it takes back.");
		file.Line("/// </summary>");
		file.Line("/// <remarks>Never inlined: the engine's methods are large, and what the JIT inlines into them is what it does not inline elsewhere.</remarks>");
		file.Line(NoInlining);

		using (file.Block(
			"internal bool Answered(ParserArena_DotGram entries, int rule, int state, int position, int call, int atomic, int repeat, int lookahead, " +
			$"int ruleIndex{(power ? ", int power" : "")})"))
		{
			file.Line("if (lookahead >= 0)");
			file.Then("return false;");
			file.Line();
			file.Line("var at = Ask(rule, position, entries.Count);");
			file.Line();
			file.Line("if (at < 0)");
			file.Then("return false;");
			file.Line();
			file.Line($"entries.Add(new ParserEntry(Kind, state, position, call, atomic, repeat, lookahead, at, ruleIndex{(power ? ", power" : "")}));");
			file.Line();
			file.Line("return true;");
		}

		file.Line();
		file.Line("/// <summary>");
		file.Line("/// The way back <paramref name=\"entry\"/> handed out <paramref name=\"end\"/>: it stands again for the endings after it, and");
		file.Line("/// a rule that builds a value stands above it as its call returned, whose index is the one returned.");
		file.Line("/// </summary>");
		file.Line(NoInlining);

		using (file.Block("internal int Again(ParserArena_DotGram entries, ParserEntry entry, int end, bool materialize, int completed)"))
		{
			file.Line(
				"entries.Add(new ParserEntry(Kind, entry.State, entry.Position, entry.CallIndex, entry.AtomicIndex, entry.RepeatIndex, " +
				$"entry.LookaheadIndex, entry.Value + 1, entry.RuleIndex{(power ? ", entry.Power" : "")}));");
			file.Line();
			file.Line("if (entry.RuleIndex < 0)");
			file.Then("return completed;");
			file.Line();
			file.Line("completed = entries.Count;");
			file.Line(
				"entries.Add(new ParserEntry(ParserEntry.Completed, entry.State, entry.Position, entry.CallIndex, entry.AtomicIndex, " +
				$"entry.RepeatIndex, entry.LookaheadIndex, end, entry.RuleIndex{(power ? ", entry.Power" : "")}));");
			file.Line();
			file.Line("if (materialize)");
			file.Then("Mark(completed);");
			file.Line();
			file.Line("return completed;");
		}

		file.Line();
		file.Line("/// <summary>");
		file.Line("/// Where the endings of <paramref name=\"rule\"/> at <paramref name=\"at\"/> begin in the pool, or -1 where they are not");
		file.Line("/// known; where no call of it there is being read either, the call about to be entered at <paramref name=\"callIndex\"/>");
		file.Line("/// is written down from here on.");
		file.Line("/// </summary>");

		using (file.Block("int Ask(int rule, int at, int callIndex)"))
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line("EndsAsked++;");
			file.Line("#endif");
			file.Line("var key  = ((long)at << 16 | (long)rule) + 1;");
			file.Line("var mask = _keys.Length - 1;");
			file.Line("var slot = Slot(key, mask);");
			file.Line();
			file.Line("while (_keys[slot] != 0 && _keys[slot] != key)");
			file.Then("slot = (slot + 1) & mask;");
			file.Line();

			using (file.Block("if (_keys[slot] == 0)"))
			{
				file.Line("var made = Record();");
				file.Line();
				file.Line("_keys[slot] = key;");
				file.Line("_slots[slot] = made;");
				file.Line();
				file.Line("if (++_filled * 2 > _keys.Length)");
				file.Then("Grow();");
				file.Line();
				file.Line("Begin(made, callIndex);");
				file.Line();
				file.Line("return -1;");
			}

			file.Line();
			file.Line("var record = _slots[slot];");
			file.Line();

			using (file.Block("if (_known[record] == 2)"))
			{
				file.Line("#if DOTGRAM_COUNTS");
				file.Line("EndsFound++;");
				file.Line("#endif");
				file.Line("return _from[record];");
			}

			file.Line();

			// Read again from its start where what was read of it before was not all of it; a call of it at the
			// same place inside the one being read is read, and not written down.
			file.Line("if (_known[record] == 0)");
			file.Then("Begin(record, callIndex);");
			file.Line();
			file.Line("return -1;");
		}

		file.Line();

		// The product's high half: a table has fewer than 2^31 slots, so every slot is some key's first. A narrower
		// slice leaves the upper slots of a large table no key's first, and every key goes on through the runs below.
		using (file.Block("static int Slot(long key, int mask)"))
			file.Line("return (int)((ulong)key * 0x9E3779B97F4A7C15UL >> 32) & mask;");

		file.Line();
		file.Line("/// <summary>A new record, nothing known of it.</summary>");

		using (file.Block("int Record()"))
		{
			using (file.Block("if (_count == _known.Length)"))
			{
				file.Line("global::System.Array.Resize(ref _known, _count * 2);");
				file.Line("global::System.Array.Resize(ref _from, _count * 2);");
				file.Line("global::System.Array.Resize(ref _first, _count * 2);");
				file.Line("global::System.Array.Resize(ref _last, _count * 2);");
				file.Line("global::System.Array.Resize(ref _round, _count * 2);");
			}

			file.Line();
			file.Line("return _count++;");
		}

		file.Line();
		file.Line("/// <summary>The record is read from here, its call's entry at <paramref name=\"callIndex\"/>.</summary>");

		using (file.Block("void Begin(int record, int callIndex)"))
		{
			file.Line("_known[record] = 1;");
			file.Line("_from[record] = callIndex;");
			file.Line("_first[record] = -1;");
			file.Line("_last[record] = -1;");
			file.Line("_round[record] = ++_rounds;");
			file.Line();
			file.Line("if (_readingCount == _reading.Length)");
			file.Then("global::System.Array.Resize(ref _reading, _readingCount * 2);");
			file.Line();
			file.Line("if (callIndex >= _recordAt.Length)");
			file.Then("global::System.Array.Resize(ref _recordAt, callIndex * 2);");
			file.Line();
			file.Line("_reading[_readingCount++] = record;");
			file.Line("_recordAt[callIndex] = record + 1;");
		}

		file.Line();
		file.Line("/// <summary>The table of records twice as large, every key placed again.</summary>");

		using (file.Block("void Grow()"))
		{
			file.Line("var keys  = _keys;");
			file.Line("var slots = _slots;");
			file.Line();
			file.Line("_keys = new long[keys.Length * 2];");
			file.Line("_slots = new int[keys.Length * 2];");
			file.Line();
			file.Line("var mask = _keys.Length - 1;");
			file.Line();

			using (file.Block("for (var at = 0; at < keys.Length; at++)"))
			{
				file.Line("if (keys[at] == 0)");
				file.Then("continue;");
				file.Line();
				file.Line("var slot = Slot(keys[at], mask);");
				file.Line();
				file.Line("while (_keys[slot] != 0)");
				file.Then("slot = (slot + 1) & mask;");
				file.Line();
				file.Line("_keys[slot] = keys[at];");
				file.Line("_slots[slot] = slots[at];");
			}
		}

		file.Line();
	}

	/// <summary>What the store is told while a call is read: each ending it returns, and each entry taken back or put out.</summary>
	static void RenderEndsReading(Writer file)
	{
		file.Line("/// <summary>");
		file.Line("/// The call at <paramref name=\"callIndex\"/> returned at <paramref name=\"end\"/>; where its entry is gone, it has no other ending.");
		file.Line("/// False where it returned there before: everything that follows that ending was read and refused already.");
		file.Line("/// </summary>");
		file.Line(NoInlining);

		using (file.Block("internal bool Returned(int callIndex, int end, int entries)"))
		{
			file.Line("var record = callIndex < _recordAt.Length ? _recordAt[callIndex] - 1 : -1;");
			file.Line();
			file.Line("if (record < 0 || _known[record] != 1 || _from[record] != callIndex)");
			file.Then("return true;");
			file.Line();
			file.Line("var fresh = Seen(((long)_round[record] << 32 | (uint)end) + 1);");
			file.Line();

			using (file.Block("if (fresh)"))
			{
				file.Line("if (_endings == _ending.Length)");

				using (file.Block(""))
				{
					file.Line("global::System.Array.Resize(ref _ending, _endings * 2);");
					file.Line("global::System.Array.Resize(ref _next, _endings * 2);");
				}

				file.Line();
				file.Line("_ending[_endings] = end;");
				file.Line("_next[_endings] = -1;");
				file.Line();
				file.Line("if (_last[record] < 0)");
				file.Then("_first[record] = _endings;");
				file.Line("else");
				file.Then("_next[_last[record]] = _endings;");
				file.Line();
				file.Line("_last[record] = _endings++;");
			}

			file.Line();

			using (file.Block("if (entries <= callIndex)"))
			{
				file.Line("while (_from[_reading[_readingCount - 1]] > callIndex)");
				file.Then("Drop();");
				file.Line();
				file.Line("Keep();");
			}

			file.Line();
			file.Line("return fresh;");
		}

		file.Line();
		file.Line("/// <summary>Whether <paramref name=\"key\"/> was not in the table of endings come to, which it is now.</summary>");

		using (file.Block("bool Seen(long key)"))
		{
			file.Line("var mask = _seen.Length - 1;");
			file.Line("var slot = Slot(key, mask);");
			file.Line();

			using (file.Block("while (_seen[slot] != 0)"))
			{
				file.Line("if (_seen[slot] == key)");
				file.Then("return false;");
				file.Line();
				file.Line("slot = (slot + 1) & mask;");
			}

			file.Line();
			file.Line("_seen[slot] = key;");
			file.Line();

			using (file.Block("if (++_seenFilled * 2 > _seen.Length)"))
			{
				file.Line("var seen = _seen;");
				file.Line();
				file.Line("_seen = new long[seen.Length * 2];");
				file.Line("mask = _seen.Length - 1;");
				file.Line();

				using (file.Block("for (var at = 0; at < seen.Length; at++)"))
				{
					file.Line("if (seen[at] == 0)");
					file.Then("continue;");
					file.Line();
					file.Line("slot = Slot(seen[at], mask);");
					file.Line();
					file.Line("while (_seen[slot] != 0)");
					file.Then("slot = (slot + 1) & mask;");
					file.Line();
					file.Line("_seen[slot] = seen[at];");
				}
			}

			file.Line();
			file.Line("return true;");
		}

		file.Line();
		file.Line("/// <summary>The entry at <paramref name=\"index\"/> was taken back.</summary>");
		file.Line(NoInlining);

		using (file.Block("internal void Popped(int index)"))
		{
			file.Line("while (_markCount > 0 && _marks[_markCount - 1] >= index)");
			file.Then("_markCount--;");
			file.Line();
			file.Line("while (_readingCount > 0 && _from[_reading[_readingCount - 1]] > index)");
			file.Then("Drop();");
			file.Line();
			file.Line("if (_readingCount > 0 && _from[_reading[_readingCount - 1]] == index)");
			file.Then("Keep();");
		}

		file.Line();
		file.Line("/// <summary>The ways back above <paramref name=\"floor\"/> were put out, and where <paramref name=\"removed\"/> the entries too.</summary>");
		file.Line(NoInlining);

		using (file.Block("internal void Cut(int floor, bool removed)"))
		{
			file.Line("while (_readingCount > 0 && _from[_reading[_readingCount - 1]] > floor)");
			file.Then("Drop();");
			file.Line();
			file.Line("if (removed)");

			using (file.Block(""))
			{
				file.Line("while (_markCount > 0 && _marks[_markCount - 1] > floor)");
				file.Then("_markCount--;");
			}
		}

		file.Line();
	}

	/// <summary>The lists closed, kept or dropped, and what an answer from them hands on.</summary>
	static void RenderEndsClosing(Writer file)
	{
		file.Line("/// <summary>The ending at <paramref name=\"at\"/> in the pool, or -1 past the last.</summary>");

		using (file.Block("internal int End(int at)"))
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line("EndsRead++;");
			file.Line("#endif");
			file.Line("return _pool[at];");
		}

		file.Line();
		file.Line("/// <summary>Whether an answer stands in the reading that a value has to be built for.</summary>");
		file.Line("internal bool Marked => _markCount > 0;");
		file.Line();
		file.Line("/// <summary>The entry at <paramref name=\"index\"/> stands for a call answered from the pool, whose value is to be built.</summary>");

		using (file.Block("void Mark(int index)"))
		{
			file.Line("if (_markCount == _marks.Length)");
			file.Then("global::System.Array.Resize(ref _marks, _markCount * 2);");
			file.Line();
			file.Line("_marks[_markCount++] = index;");
		}

		file.Line();
		file.Line("/// <summary>The latest answer still to be built for.</summary>");

		using (file.Block("internal int TakeMark()"))
			file.Line("return _marks[--_markCount];");

		file.Line();
		file.Line("/// <summary>The latest call being read ended every way it can: its endings are known.</summary>");

		using (file.Block("void Keep()"))
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line("EndsKept++;");
			file.Line("#endif");
			file.Line("var record = _reading[--_readingCount];");
			file.Line("var start  = _pooled;");
			file.Line();

			using (file.Block("for (var one = _first[record]; one >= 0; one = _next[one])"))
			{
				file.Line("if (_pooled + 1 >= _pool.Length)");
				file.Then("global::System.Array.Resize(ref _pool, _pool.Length * 2);");
				file.Line();
				file.Line("_pool[_pooled++] = _ending[one];");
			}

			file.Line();
			file.Line("if (_pooled == _pool.Length)");
			file.Then("global::System.Array.Resize(ref _pool, _pool.Length * 2);");
			file.Line();
			file.Line("_pool[_pooled++] = -1;");
			file.Line("_known[record] = 2;");
			file.Line("_from[record] = start;");
		}

		file.Line();
		file.Line("/// <summary>The latest call being read was cut short: what it ended at is not all of it.</summary>");

		using (file.Block("void Drop()"))
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line("EndsDropped++;");
			file.Line("#endif");
			file.Line("_known[_reading[--_readingCount]] = 0;");
		}

		file.Line();
		file.Line("#if DOTGRAM_CHECKS");
		file.Line("/// <summary>Every call being read stands on the arena where it was entered, below the next one, and is found from there.</summary>");

		using (file.Block("internal void Check(ParserArena_DotGram entries)"))
		{
			using (file.Block("for (var at = 0; at < _readingCount; at++)"))
			{
				file.Line("var record    = _reading[at];");
				file.Line("var callIndex = _from[record];");
				file.Line();
				file.Line("if (_known[record] != 1 || _recordAt[callIndex] != record + 1 || (at > 0 && _from[_reading[at - 1]] >= callIndex) ||");
				file.Line("\tcallIndex >= entries.Count ||");
				file.Line("\t(entries[callIndex].Kind != ParserEntry.Call && entries[callIndex].Kind != ParserEntry.Completed))");

				using (file.Block(""))
				{
					file.Line(
						"throw new global::System.InvalidOperationException(\"The endings written down for the calls being read do not " +
						"agree with the arena.\");");
				}
			}
		}

		file.Line("#endif");
	}
}
